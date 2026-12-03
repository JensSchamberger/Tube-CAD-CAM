using System.Runtime.InteropServices;
using Occt;
using TubeCadCam.Application.Ports;
using TubeCadCam.Cad;
using TubeCadCam.Domain;
using TubeCadCam.Domain.Common;
using TubeCadCam.Domain.Profiles;
using TubeCadCam.Geometry;
using Vector3 = TubeCadCam.Geometry.Vector3;

namespace TubeCadCam.Step.Windows;

public sealed partial class OpenCascadeStepImporter : IStepImporter, IStepBodyEditor
{
    private static readonly SemaphoreSlim Gate = new(1);
[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string directory);
    private static readonly bool NativeDirectoryReady = SetDllDirectory(Path.Combine(AppContext.BaseDirectory, "occt", "x64"));

    static OpenCascadeStepImporter() { if (!NativeDirectoryReady) throw new InvalidOperationException("OpenCascade-Laufzeitverzeichnis fehlt."); }

    public async Task<Result<TubeModel>> ImportAsync(Stream step, CancellationToken ct = default)
    {
        var result = await ImportFileAsync(step, singlePart: true, ct).ConfigureAwait(false);
        return result.IsSuccess
            ? Result<TubeModel>.Success(result.Value[0], result.Issues)
            : Result<TubeModel>.Failure(result.Issues);
    }

    public Task<Result<IReadOnlyList<TubeModel>>> ImportPartsAsync(Stream step, CancellationToken ct = default) =>
        ImportFileAsync(step, singlePart: false, ct);

    private static async Task<Result<IReadOnlyList<TubeModel>>> ImportFileAsync(
        Stream step, bool singlePart, CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        string path = Path.Combine(Path.GetTempPath(), "tubecad-step-" + Guid.NewGuid().ToString("N") + ".step");
        try
        {
            using (var output = File.Create(path)) { await step.CopyToAsync(output, ct).ConfigureAwait(false); }
            return await Task.Run(() => Read(path, singlePart, ct), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Trace.TraceError(ex.ToString());
            return Result<IReadOnlyList<TubeModel>>.Failure("step.import-failed", ex.Message);
        }
        finally
        {
            try { File.Delete(path); }
            finally { Gate.Release(); }
        }
    }

    private static Result<IReadOnlyList<TubeModel>> Read(string path, bool singlePart, CancellationToken ct)
    {
        using var reader = new STEPControl_Reader();
        if (reader.ReadFile(path) != IFSelect_ReturnStatus.IFSelect_RetDone || reader.TransferRoots() == 0)
            return Result<IReadOnlyList<TubeModel>>.Failure("step.read-failed", "STEP konnte nicht als Körper eingelesen werden.");
        using var shape = reader.OneShape();
        using var solids = new TopExp_Explorer(shape, TopAbs_ShapeEnum.TopAbs_SOLID);
        int solidCount = 0;
        while (solids.More)
        {
            ct.ThrowIfCancellationRequested();
            solidCount++;
            solids.Next();
        }
        if (singlePart && solidCount > 1)
            return Result<IReadOnlyList<TubeModel>>.Failure("step.solid-count", "Bitte eine STEP-Datei mit genau einem Volumenkörper verwenden.");

        if (solidCount == 0)
        {
            using var sewing = new BRepBuilderAPI_Sewing(0.01);
            sewing.Add(shape);
            sewing.Perform();
            using var sewn = sewing.SewedShape;
            return AsParts(ReadBody(sewn, File.ReadAllText(path), ct));
        }

        using var bodies = new TopExp_Explorer(shape, TopAbs_ShapeEnum.TopAbs_SOLID);
        if (solidCount == 1)
        {
            using var body = bodies.Current;
            return AsParts(ReadBody(body, File.ReadAllText(path), ct));
        }

        var parts = new List<TubeModel>(solidCount);
        var issues = new List<ValidationIssue>();
        while (bodies.More)
        {
            ct.ThrowIfCancellationRequested();
            using var body = bodies.Current;
            var result = ReadBody(body, WritePart(body, path + ".part"), ct);
            issues.AddRange(result.Issues.Select(issue => issue with { Message = $"Körper {parts.Count + 1}: {issue.Message}" }));
            if (!result.IsSuccess)
                return Result<IReadOnlyList<TubeModel>>.Failure(issues);
            parts.Add(result.Value);
            bodies.Next();
        }
        return Result<IReadOnlyList<TubeModel>>.Success(parts, issues);
    }

    private static Result<IReadOnlyList<TubeModel>> AsParts(Result<TubeModel> result) =>
        result.IsSuccess
            ? Result<IReadOnlyList<TubeModel>>.Success([result.Value], result.Issues)
            : Result<IReadOnlyList<TubeModel>>.Failure(result.Issues);

    private static string WritePart(TopoDS_Shape body, string path)
    {
        try
        {
            using var writer = new STEPControl_Writer();
            if (writer.Transfer(body, STEPControl_StepModelType.STEPControl_AsIs) != IFSelect_ReturnStatus.IFSelect_RetDone ||
                writer.Write(path) != IFSelect_ReturnStatus.IFSelect_RetDone)
                throw new InvalidOperationException("STEP-Einzelkörper konnte nicht gespeichert werden.");
            return File.ReadAllText(path);
        }
        finally { File.Delete(path); }
    }

    private static Result<TubeModel> ReadBody(TopoDS_Shape geometry, string stepSource, CancellationToken ct)
    {
        var axisDetector = new TubeAxisDetector();
        TriangleMesh raw = Mesh(geometry, axisDetector, ct);
        if (raw.TriangleCount == 0) return Result<TubeModel>.Failure("step.empty", "Der Körper enthält kein darstellbares Netz.");
        TubeAxisFrame? detectedFrame = axisDetector.Resolve();
        TubeAxisFrame frame = detectedFrame ?? TubeAxisFrame.FromGlobalBounds(raw.Bounds);
        var referenceTransform = new StepCoordinateTransform(raw.Positions[0], frame.X, frame.Y, frame.Z, detectedFrame is not null);
        Bounds3 bounds = Bounds3.Of(raw.Positions.Select(referenceTransform.ToTubePoint));
        Vector3 centre = bounds.Center;
        Vector3 offset = new(bounds.Min.X, centre.Y, centre.Z);
        var coordinateTransform = new StepCoordinateTransform(
            referenceTransform.ToSourcePoint(offset), frame.X, frame.Y, frame.Z, referenceTransform.IsAxisConfirmed);
        var mesh = ToTubeMesh(raw, coordinateTransform);
        var topology = MeshTopology.Analyze(mesh);
        if (!topology.IsValidSolid)
            return Result<TubeModel>.Failure("step.invalid-mesh", "Der STEP-Körper ergibt kein geschlossenes, orientiertes Netz: " + topology);
        double length = bounds.Max.X - bounds.Min.X;
        CustomProfile profile = MeshSection.Extract(mesh, length * 0.5);
        if (profile.Voids.Any(loop => loop.Vertices.Any(point => !profile.Outer.Contains(point))))
            return Result<TubeModel>.Failure("step.section-disconnected",
                "Der mittlere Querschnitt enthält getrennte Bereiche. Die Rohrachse oder der Profilquerschnitt konnte nicht bestätigt werden.");
        var model = new TubeModel(new TubePart(Guid.NewGuid(), "STEP-Import", "Unbekannt", profile, length), [])
        {
            ImportedBody = new ImportedStepBody(mesh, Volume(geometry), length, profile, stepSource)
            {
                CoordinateTransform = coordinateTransform,
                InteriorContours = StepInteriorContours.Read(geometry, coordinateTransform, profile, length),
                EndContours = StepEndContours.Read(geometry, coordinateTransform, profile, length),
            },
        };
        return detectedFrame is not null
            ? Result<TubeModel>.Success(model)
            : Result<TubeModel>.Success(model, [new ValidationIssue("step.axis-unconfirmed",
                "Die Rohrachse ist aus den analytischen Flächen nicht eindeutig bestimmbar. Die Vorschau verwendet eine globale Achse. Länge und Querschnitt sind ungeprüft.",
                IssueSeverity.Warning)]);
    }

    private static TriangleMesh Mesh(TopoDS_Shape geometry, TubeAxisDetector? axisDetector, CancellationToken ct)
    {
        BRepTools.Clean(geometry);
        using var mesher = new BRepMesh_IncrementalMesh(geometry, 0.005, false, 0.05, false);
        var builder = new MeshBuilder();
        using var faces = new TopExp_Explorer(geometry, TopAbs_ShapeEnum.TopAbs_FACE);
        while (faces.More)
        {
            ct.ThrowIfCancellationRequested();
            using var current = faces.Current;
            using var face = new TopoDS_Face { TShape = current.TShape, Location = current.Location, Orientation = current.Orientation };
            axisDetector?.Observe(face);
            using var triangulation = BRep_Tool.Triangulation(face, out var location);
            using (location)
            using (var transform = location.Transformation)
            {
                for (int i = 1; i <= triangulation.NbTriangles; i++)
                {
                    using var triangle = triangulation.Triangle(i);
                    triangle.Get(out int a, out int b, out int c);
                    if (face.Orientation == TopAbs_Orientation.TopAbs_REVERSED) (b, c) = (c, b);
                    Vector3 Position(int index)
                    {
                        using var node = triangulation.Node(index);
                        using var p = node.Transformed(transform);
                        return new(p.X, p.Y, p.Z);
                    }
                    Vector3 p0 = Position(a), p1 = Position(b), p2 = Position(c);
                    Vector3 normal = (p1 - p0).Cross(p2 - p0);
                    if (normal.Length < 1e-12) continue;
                    normal = normal.Normalized();
                    builder.AddTriangle(builder.AddVertex(p0, normal), builder.AddVertex(p1, normal), builder.AddVertex(p2, normal));
                }
            }
            faces.Next();
        }
        return builder.ToMesh();
    }

    private static TriangleMesh ToTubeMesh(TriangleMesh raw, StepCoordinateTransform transform) =>
        new(raw.Positions.Select(transform.ToTubePoint).ToArray(), raw.Normals.Select(transform.ToTubeDirection).ToArray(), raw.Indices);

    private static double Volume(TopoDS_Shape geometry)
    {
        BRepGProp.VolumeProperties(geometry, out var properties, 1e-7);
        using var volumeProperties = properties;
        return volumeProperties.Mass;
    }
}
