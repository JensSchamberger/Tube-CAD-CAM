using System.IO;
using Occt;
using TubeCadCam.Cad;
using TubeCadCam.Domain.Profiles;
using TubeCadCam.Infrastructure;
using TubeCadCam.Presentation;
using TubeCadCam.Step.Windows;
using Xunit.Abstractions;
using Vector3 = TubeCadCam.Geometry.Vector3;

namespace TubeCadCam.Host.Wpf.Tests;

public sealed class RequiresStepFilesAttribute : FactAttribute
{
    public RequiresStepFilesAttribute()
    {
        if (!Directory.Exists(Environment.GetEnvironmentVariable("TUBECAD_STEP_DIR")))
            Skip = "TUBECAD_STEP_DIR fehlt oder ist nicht erreichbar.";
    }
}

public sealed class StepImportTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(false, 120, 30, 22)]
    [InlineData(true, 120, 30, 30)]
    [InlineData(false, 1, 100, 10)]
    public async Task Tilted_tube_recovers_its_length_and_cross_section(bool round, double length, double width, double height)
    {
        const double wall = 2;
        var importer = new OpenCascadeStepImporter();
        using var origin = new gp_Pnt(40, -80, 65);
        using var axis = new gp_Dir(1, 2, 2);
        using var across = new gp_Dir(2, -1, 0);
        using var placement = new gp_Ax2(origin, axis, across);
        using var xDirection = placement.XDirection;
        using var yDirection = placement.YDirection;
        using var innerOrigin = round
            ? new gp_Pnt(origin.X, origin.Y, origin.Z)
            : new gp_Pnt(origin.X + wall * (xDirection.X + yDirection.X),
                origin.Y + wall * (xDirection.Y + yDirection.Y),
                origin.Z + wall * (xDirection.Z + yDirection.Z));
        using var innerPlacement = new gp_Ax2(innerOrigin, axis, across);
        using BRepBuilderAPI_MakeShape outer = round
            ? new BRepPrimAPI_MakeCylinder(placement, width / 2, length)
            : new BRepPrimAPI_MakeBox(placement, width, height, length);
        using BRepBuilderAPI_MakeShape inner = round
            ? new BRepPrimAPI_MakeCylinder(innerPlacement, width / 2 - wall, length)
            : new BRepPrimAPI_MakeBox(innerPlacement, width - 2 * wall, height - 2 * wall, length);
        using var outerBody = outer.Shape;
        using var innerBody = inner.Shape;
        using var cut = new BRepAlgoAPI_Cut(outerBody, innerBody);
        using var body = cut.Shape;
        var imported = await WriteAndImportAsync(importer, body);
        if (length == 1)
        {
            Assert.False(imported.IsSuccess);
            Assert.Contains(imported.Issues, issue => issue.Code == "step.section-disconnected");
            return;
        }
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Issues.Select(issue => issue.Message)));
        Assert.Empty(imported.Issues);
        Assert.Equal(length, imported.Value.Part.LengthMm, 5);
        var profile = Assert.IsType<CustomProfile>(imported.Value.Part.Profile);
        Assert.Single(profile.Voids);
        double area = round
            ? Math.PI * (Math.Pow(width / 2, 2) - Math.Pow(width / 2 - wall, 2))
            : width * height - (width - 2 * wall) * (height - 2 * wall);
        Assert.InRange(profile.CrossSectionAreaMm2, area * 0.995, area * 1.005);
        Assert.NotNull(imported.Value.ImportedBody);
        Assert.Equal(area * length, imported.Value.ImportedBody.VolumeMm3, 4);
        var mesh = imported.Value.ImportedBody.Mesh;
        Assert.Equal(0, mesh.Bounds.Min.X, 8);
        Assert.InRange(mesh.SignedVolume(), area * length * 0.995, area * length * 1.005);
        if (!round)
        {
            double[] sizes = [profile.Outer.Bounds.Width, profile.Outer.Bounds.Height];
            Array.Sort(sizes);
            Assert.Equal(height, sizes[0], 5);
            Assert.Equal(width, sizes[1], 5);
        }

        var transform = Assert.IsType<StepCoordinateTransform>(imported.Value.ImportedBody.CoordinateTransform);
        Assert.True(transform.IsAxisConfirmed);
        var sourceAxis = new Vector3(axis.X, axis.Y, axis.Z);
        Vector3 axisInTube = transform.ToTubeDirection(sourceAxis);
        Assert.Equal(1, Math.Abs(axisInTube.X), 8);
        Assert.Equal(0, axisInTube.Y, 8);
        Assert.Equal(0, axisInTube.Z, 8);
        Assert.InRange((transform.ToSourceDirection(axisInTube) - sourceAxis).Length, 0, 1e-8);

        var sourceStart = new Vector3(origin.X, origin.Y, origin.Z);
        var widthDirection = new Vector3(xDirection.X, xDirection.Y, xDirection.Z);
        var heightDirection = new Vector3(yDirection.X, yDirection.Y, yDirection.Z);
        Vector3 sourceCenter = sourceStart + sourceAxis * (length / 2);
        if (!round)
            sourceCenter += widthDirection * (width / 2) + heightDirection * (height / 2);
        Vector3 tubeCenter = transform.ToTubePoint(sourceCenter);
        Assert.Equal(length / 2, tubeCenter.X, 8);
        Assert.InRange(Math.Abs(tubeCenter.Y), 0, 0.01);
        Assert.InRange(Math.Abs(tubeCenter.Z), 0, 0.01);
        Assert.InRange((transform.ToSourcePoint(tubeCenter) - sourceCenter).Length, 0, 1e-8);

        if (!round)
        {
            Vector3 mappedCorner = transform.ToTubePoint(sourceStart);
            Assert.Contains(mesh.Positions, point => (point - mappedCorner).Length < 1e-6);
        }

        string document = Path.Combine(Path.GetTempPath(), $"tubecad-transform-{Guid.NewGuid():N}.json");
        try
        {
            var store = new JsonModelDocumentStore();
            Assert.True((await store.SaveAsync(document, imported.Value)).IsSuccess);
            var loaded = await store.LoadAsync(document);
            Assert.True(loaded.IsSuccess);
            Assert.Equal(transform, loaded.Value.ImportedBody?.CoordinateTransform);
        }
        finally { File.Delete(document); }
    }

    [Fact]
    public async Task Ambiguous_cube_keeps_preview_with_axis_warning()
    {
        var importer = new OpenCascadeStepImporter();
        using var box = new BRepPrimAPI_MakeBox(20, 20, 20);
        using var body = box.Shape;

        var imported = await WriteAndImportAsync(importer, body);

        Assert.True(imported.IsSuccess, string.Join("; ", imported.Issues.Select(issue => issue.Message)));
        var issue = Assert.Single(imported.Issues);
        Assert.Equal("step.axis-unconfirmed", issue.Code);
        Assert.Equal(TubeCadCam.Domain.Common.IssueSeverity.Warning, issue.Severity);
        Assert.True(TubeSceneBuilder.Build(imported.Value).IsSuccess);
        var transform = Assert.IsType<StepCoordinateTransform>(imported.Value.ImportedBody?.CoordinateTransform);
        Assert.False(transform.IsAxisConfirmed);
        Assert.Equal(new Vector3(0, -10, -10), transform.ToTubePoint(Vector3.Zero));
    }

    private static async Task<TubeCadCam.Domain.Common.Result<TubeModel>> WriteAndImportAsync(
        OpenCascadeStepImporter importer, TopoDS_Shape body)
    {
        using var writer = new STEPControl_Writer();
        string path = Path.Combine(Path.GetTempPath(), $"tubecad-tilted-{Guid.NewGuid():N}.step");
        try
        {
            Assert.Equal(IFSelect_ReturnStatus.IFSelect_RetDone, writer.Transfer(body, STEPControl_StepModelType.STEPControl_AsIs));
            Assert.Equal(IFSelect_ReturnStatus.IFSelect_RetDone, writer.Write(path));
            using var stream = File.OpenRead(path);
            return await importer.ImportAsync(stream);
        }
        finally { File.Delete(path); }
    }

    [RequiresStepFiles]
    public async Task Reference_files_import_render_and_survive_save_reload()
    {
        string root = Environment.GetEnvironmentVariable("TUBECAD_STEP_DIR")!;
        string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Where(p => Path.GetExtension(p).Equals(".step", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(p).Equals(".stp", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.NotEmpty(files);
        var importer = new OpenCascadeStepImporter();
        foreach (string file in files)
        {
            using var stream = File.OpenRead(file);
            var result = await importer.ImportAsync(stream);
            Assert.True(result.IsSuccess, Path.GetFileName(file) + ": " + string.Join("; ", result.Issues.Select(i => i.Message)));
            var model = result.Value;
            Assert.NotNull(model.ImportedBody);
            Assert.True(model.ImportedBody.Mesh.TriangleCount > 0);
            double volumeError = Math.Abs(model.ImportedBody.Mesh.SignedVolume() - model.ImportedBody.VolumeMm3) / model.ImportedBody.VolumeMm3;
            output.WriteLine($"VOLUME {Path.GetFileName(file)} analytic={model.ImportedBody.VolumeMm3} mesh={model.ImportedBody.Mesh.SignedVolume()} topology={TubeCadCam.Geometry.MeshTopology.Analyze(model.ImportedBody.Mesh)}");
            Assert.True(volumeError < 0.01, $"{file}: Volumenabweichung {volumeError:P2}");
            var scene = TubeSceneBuilder.Build(model);
            Assert.True(scene.IsSuccess);
            Assert.Equal(model.ImportedBody.Mesh.TriangleCount, scene.Value.Body.TriangleCount);
            string saved = Path.Combine(Path.GetTempPath(), "tubecad-step-test-" + Guid.NewGuid() + ".json");
            try
            {
                var store = new JsonModelDocumentStore();
                Assert.True((await store.SaveAsync(saved, model)).IsSuccess);
                var loaded = await store.LoadAsync(saved);
                Assert.True(loaded.IsSuccess);
                Assert.NotNull(loaded.Value.ImportedBody);
                Assert.Equal(model.ImportedBody.Mesh.TriangleCount, loaded.Value.ImportedBody.Mesh.TriangleCount);
                var vm = new MainViewModel(store, null, null, importer);
                await vm.OpenPathAsync(file);
                Assert.NotNull(vm.Model?.ImportedBody);
                Assert.NotNull(vm.Scene);
                Assert.Equal(scene.Value.Body.TriangleCount, vm.Scene.Body.TriangleCount);
                vm.Name = "Umbenannt";
                Assert.NotNull(vm.Model?.ImportedBody);
                vm.NewDocument();
                Assert.Null(vm.Model?.ImportedBody);
            }
            finally { File.Delete(saved); }
            output.WriteLine($"{Path.GetFileName(file)}: {model.ImportedBody.Mesh.TriangleCount} Dreiecke, Volumenfehler {volumeError:P3}, Länge {model.Part.LengthMm:0.###} mm");
        }
    }
}
