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

public sealed class OpenCascadeStepImporter : IStepImporter
{
    private static readonly SemaphoreSlim Gate = new(1);
[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string directory);
    private static readonly bool NativeDirectoryReady = SetDllDirectory(Path.Combine(AppContext.BaseDirectory, "occt", "x64"));

    static OpenCascadeStepImporter() { if (!NativeDirectoryReady) throw new InvalidOperationException("OpenCascade-Laufzeitverzeichnis fehlt."); }

    public async Task<Result<TubeModel>> ImportAsync(Stream step, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        string path = Path.Combine(Path.GetTempPath(), "tubecad-step-" + Guid.NewGuid().ToString("N") + ".step");
        try
        {
            await using (var output = File.Create(path)) { await step.CopyToAsync(output, ct); }
            return await Task.Run(() => Read(path, ct), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Trace.TraceError(ex.ToString());
            return Result<TubeModel>.Failure("step.import-failed", ex.Message);
        }
        finally
        {
            try { File.Delete(path); }
            finally { Gate.Release(); }
        }
    }

    private static Result<TubeModel> Read(string path, CancellationToken ct)
    {
        using var reader = new STEPControl_Reader();
        if (reader.ReadFile(path) != IFSelect_ReturnStatus.IFSelect_RetDone || reader.TransferRoots() == 0)
            return Result<TubeModel>.Failure("step.read-failed", "STEP konnte nicht als Körper eingelesen werden.");
        using var shape = reader.OneShape();
        using var solids = new TopExp_Explorer(shape, TopAbs_ShapeEnum.TopAbs_SOLID);
        TopoDS_Shape? body = null;
        int solidCount = 0;
        while (solids.More) { solidCount++; body ??= solids.Current; solids.Next(); }
        if (solidCount > 1)
            return Result<TubeModel>.Failure("step.solid-count", "Bitte eine STEP-Datei mit genau einem Volumenkörper verwenden.");
        using var sewing = new BRepBuilderAPI_Sewing(0.01);
        if (body is null)
        {
            sewing.Add(shape);
            sewing.Perform();
            body = sewing.SewedShape;
        }
        using var geometry = body;
        BRepTools.Clean(geometry);
        using var mesher = new BRepMesh_IncrementalMesh(geometry, 0.005, false, 0.05, false);
        var builder = new MeshBuilder();
        using var faces = new TopExp_Explorer(geometry, TopAbs_ShapeEnum.TopAbs_FACE);
        while (faces.More)
        {
            ct.ThrowIfCancellationRequested();
            using var current = faces.Current;
            using var face = new TopoDS_Face { TShape = current.TShape, Location = current.Location, Orientation = current.Orientation };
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
        TriangleMesh raw = builder.ToMesh();
        if (raw.TriangleCount == 0) return Result<TubeModel>.Failure("step.empty", "Der Körper enthält kein darstellbares Netz.");
        Bounds3 bounds = raw.Bounds;
        Vector3 extent = bounds.Max - bounds.Min;
        int axis = extent.X >= extent.Y && extent.X >= extent.Z ? 0 : extent.Y >= extent.Z ? 1 : 2;
        Vector3 Rotate(Vector3 p) => axis switch { 0 => p, 1 => new(p.Y, p.Z, p.X), _ => new(p.Z, p.X, p.Y) };
        Vector3 minimum = Rotate(bounds.Min), centre = Rotate(bounds.Center);
        Vector3 Normalize(Vector3 p) { Vector3 r = Rotate(p); return new(r.X - minimum.X, r.Y - centre.Y, r.Z - centre.Z); }
        var mesh = new TriangleMesh(raw.Positions.Select(Normalize).ToArray(), raw.Normals.Select(Rotate).ToArray(), raw.Indices);
        var topology = MeshTopology.Analyze(mesh);
        if (!topology.IsValidSolid)
            return Result<TubeModel>.Failure("step.invalid-mesh", "Der STEP-Körper ergibt kein geschlossenes, orientiertes Netz: " + topology);
        double length = mesh.Bounds.Max.X;
        CustomProfile profile = MeshSection.Extract(mesh, length * 0.5);
        BRepGProp.VolumeProperties(geometry, out var properties, 1e-7);
        using var volumeProperties = properties;
        var model = new TubeModel(new TubePart(Guid.NewGuid(), "STEP-Import", "Unbekannt", profile, length), [])
        {
            ImportedBody = new ImportedStepBody(mesh, volumeProperties.Mass, length, profile, File.ReadAllText(path)),
        };
        return Result<TubeModel>.Success(model);
    }
}
