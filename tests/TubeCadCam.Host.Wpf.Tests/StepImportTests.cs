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
    [Fact]
    public async Task Order_pool_imports_two_solids_and_keeps_each_source_editable()
    {
        using var first = new BRepPrimAPI_MakeBox(400, 40, 30);
        using var origin = new gp_Pnt(0, 100, 0);
        using var second = new BRepPrimAPI_MakeBox(origin, 600, 40, 30);
        using var firstShape = first.Shape;
        using var secondShape = second.Shape;
        using var writer = new STEPControl_Writer();
        string path = Path.Combine(Path.GetTempPath(), $"tubecad-assembly-{Guid.NewGuid():N}.step");
        try
        {
            Assert.Equal(IFSelect_ReturnStatus.IFSelect_RetDone, writer.Transfer(firstShape, STEPControl_StepModelType.STEPControl_AsIs));
            Assert.Equal(IFSelect_ReturnStatus.IFSelect_RetDone, writer.Transfer(secondShape, STEPControl_StepModelType.STEPControl_AsIs));
            Assert.Equal(IFSelect_ReturnStatus.IFSelect_RetDone, writer.Write(path));

            var importer = new OpenCascadeStepImporter();
            var pool = new OrderPoolViewModel(importer);
            await pool.ImportAsync([path]);
            Assert.Equal(2, pool.Entries.Count);
            Assert.Equal(new[] { 400d, 600d }, pool.Entries.Select(entry => entry.LengthMm).Order());

            using var source = File.OpenRead(path);
            var single = await importer.ImportAsync(source);
            Assert.Contains(single.Issues, issue => issue.Code == "step.solid-count");
            source.Position = 0;
            var assembly = await importer.ImportPartsAsync(source);
            Assert.True(assembly.IsSuccess);
            foreach (var part in assembly.Value)
            {
                using var extracted = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(part.ImportedBody!.StepSource!));
                var reimported = await importer.ImportAsync(extracted);
                Assert.True(reimported.IsSuccess);
                Assert.Equal(part.Part.LengthMm, reimported.Value.Part.LengthMm, 6);
            }
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Imported_H_beam_accepts_a_staged_web_or_top_flange_hole(bool topFlange)
    {
        var importer = new OpenCascadeStepImporter();
        using var webOrigin = new gp_Pnt(0, -3, -95);
        using var lowerOrigin = new gp_Pnt(0, -40, -100);
        using var upperOrigin = new gp_Pnt(0, -40, 92);
        using var web = new BRepPrimAPI_MakeBox(webOrigin, 400, 6, 190);
        using var lower = new BRepPrimAPI_MakeBox(lowerOrigin, 400, 80, 8);
        using var upper = new BRepPrimAPI_MakeBox(upperOrigin, 400, 80, 8);
        using var webShape = web.Shape;
        using var lowerShape = lower.Shape;
        using var upperShape = upper.Shape;
        using var bottom = new BRepAlgoAPI_Fuse(webShape, lowerShape);
        using var bottomShape = bottom.Shape;
        using var beam = new BRepAlgoAPI_Fuse(bottomShape, upperShape);
        using var beamShape = beam.Shape;
        var imported = await WriteAndImportAsync(importer, beamShape);
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Issues.Select(issue => issue.Message)));
        var editor = new MainViewModel(null, null, null, importer);
        editor.LoadModel(imported.Value, null);
        double beforeVolume = editor.Scene!.Solid.Topology.Volume;
        editor.StageFeatureCommand.Execute(FeatureKind.Hole);
        if (topFlange)
        {
            Assert.True(editor.CanSetTopFlangeOffset);
            editor.TopFlangeOffsetText = "25";
            Assert.True(editor.SelectedFeaturePreview is not null, editor.Status);
        }
        Assert.NotNull(editor.SelectedFeaturePreview);
        editor.ExecuteSelectedFeature(true);
        Assert.True(editor.Model!.Features.Count == 1, editor.Status);
        Assert.InRange(beforeVolume - editor.Scene!.Solid.Topology.Volume, topFlange ? 600 : 440, topFlange ? 650 : 490);
        if (topFlange)
            Assert.NotNull(Assert.Single(editor.Model.Features).FacePlacement);
        Assert.Empty(editor.Scene.Failures);
    }

    [RequiresStepFiles]
    public async Task H_sample_accepts_a_measured_top_flange_hole()
    {
        string root = Environment.GetEnvironmentVariable("TUBECAD_STEP_DIR")!;
        string? path = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .FirstOrDefault(file => Path.GetFileName(file).Equals("HSample.step", StringComparison.OrdinalIgnoreCase));
        if (path is null)
            return;

        var importer = new OpenCascadeStepImporter();
        using var stream = File.OpenRead(path);
        var loaded = await importer.ImportAsync(stream);
        Assert.True(loaded.IsSuccess);
        var editor = new MainViewModel(null, null, null, importer);
        editor.LoadModel(loaded.Value, null);
        editor.StageFeatureCommand.Execute(FeatureKind.Hole);
        Assert.True(editor.CanSetTopFlangeOffset);
        var surface = new SectionSurface(loaded.Value.ImportedBody!.Section.Outer);
        var bounds = surface.TopFlangeBounds()!.Value;
        editor.TopFlangeOffsetText = ((bounds.Right - bounds.Left) / 4).ToString(System.Globalization.CultureInfo.CurrentCulture);
        Assert.True(editor.SelectedFeaturePreview is not null, editor.Status);
        editor.ExecuteSelectedFeature(true);
        Assert.True(editor.Model!.Features.Count == 1, editor.Status);
    }

    [RequiresStepFiles]
    public async Task H_samples_share_stock_and_cut_openings_before_each_separation()
    {
        string root = Environment.GetEnvironmentVariable("TUBECAD_STEP_DIR")!;
        string[] paths = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Where(file => Path.GetFileNameWithoutExtension(file).Equals("HSample", StringComparison.OrdinalIgnoreCase) &&
                (Path.GetExtension(file).Equals(".step", StringComparison.OrdinalIgnoreCase) ||
                 Path.GetExtension(file).Equals(".stp", StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        if (paths.Length != 2)
            return; // Alternate corpora are covered by the general reference-file test.

        var pool = new OrderPoolViewModel(new OpenCascadeStepImporter()) { StockLengthMm = "14000" };
        await pool.ImportAsync(paths);
        Assert.Equal(2, pool.Entries.Count);
        using (var stream = File.OpenRead(paths.First(path => Path.GetExtension(path).Equals(".step", StringComparison.OrdinalIgnoreCase))))
        {
            var imported = (await new OpenCascadeStepImporter().ImportAsync(stream)).Value.ImportedBody!;
            var start = Assert.IsAssignableFrom<IReadOnlyList<Vector3>>(imported.EndContours?.Start);
            var end = Assert.IsAssignableFrom<IReadOnlyList<Vector3>>(imported.EndContours?.End);
            Assert.True(start.Max(point => point.X) > 250);
            Assert.True(imported.LengthMm - end.Min(point => point.X) > 250);
        }
        foreach (var entry in pool.Entries)
            entry.Material = "S235";
        pool.PlanCommand.Execute(null);

        var bar = Assert.Single(pool.Bars);
        Assert.Equal(2, bar.Placements.Count);
        var preview = Assert.IsType<NestedBarViewModel>(pool.OpenPreview());
        var scene = Assert.IsType<TubeCadCam.Application.Services.NestedBarScene>(preview.Scene);
        foreach (var part in scene.Plan.Parts)
        {
            int firstSeparation = part.Motions.ToList().FindIndex(motion => motion.Kind == TubeCadCam.Cam.MotionKind.Separation);
            Assert.True(firstSeparation > 0);
            Assert.Contains(part.Motions.Take(firstSeparation), motion => motion.Kind == TubeCadCam.Cam.MotionKind.Cut);
            Assert.DoesNotContain(part.Motions.Skip(firstSeparation), motion => motion.Kind == TubeCadCam.Cam.MotionKind.Cut);
            double middle = part.Placement.OffsetMm + part.Placement.LengthMm / 2;
            var endpoints = part.Motions.Where(motion => motion.Kind == TubeCadCam.Cam.MotionKind.Separation)
                .SelectMany(motion => new[] { motion.Start.X, motion.End.X }).ToArray();
            Assert.Contains(endpoints, x => x > part.Placement.OffsetMm + 250 && x < middle);
            Assert.Contains(endpoints, x => x > middle && x < part.Placement.OffsetMm + part.Placement.LengthMm - 250);
        }
        for (int i = 0; i < preview.Placements.Count; i++)
        {
            preview.SelectedIndex = i;
            Assert.Equal(8, preview.InteriorCuts.Count);
        }
        output.WriteLine($"HSample: 2 Teile, 16 Innenkonturen, gemeinsamer Nutzrest {bar.RemnantMm:0.##} mm.");
    }

    [Fact]
    public async Task Existing_step_face_opening_becomes_a_closed_cut_before_separation()
    {
        var importer = new OpenCascadeStepImporter();
        using var outer = new BRepPrimAPI_MakeBox(160, 40, 30);
        using var innerOrigin = new gp_Pnt(-1, 3, 3);
        using var inner = new BRepPrimAPI_MakeBox(innerOrigin, 162, 34, 24);
        using var outerShape = outer.Shape;
        using var innerShape = inner.Shape;
        using var hollow = new BRepAlgoAPI_Cut(outerShape, innerShape);
        using var hollowShape = hollow.Shape;
        using var holeOrigin = new gp_Pnt(45, 20, 31);
        using var down = new gp_Dir(0, 0, -1);
        using var holeAxis = new gp_Ax2(holeOrigin, down);
        using var hole = new BRepPrimAPI_MakeCylinder(holeAxis, 5, 6);
        using var holeShape = hole.Shape;
        using var opened = new BRepAlgoAPI_Cut(hollowShape, holeShape);
        using var openedShape = opened.Shape;

        var imported = await WriteAndImportAsync(importer, openedShape);
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Issues.Select(issue => issue.Message)));
        var contour = Assert.Single(imported.Value.ImportedBody!.InteriorContours!);
        Assert.True(contour.Count >= 12);
        Assert.InRange(contour.Max(point => point.X) - contour.Min(point => point.X), 9.9, 10.1);
        var nesting = new TubeCadCam.Application.Services.NestedBarPreview(imported.Value);
        var scene = nesting.Generate(400, 2, new(0, 0, 0));
        Assert.True(scene.IsSuccess);
        Assert.All(scene.Value.Plan.Parts, part =>
        {
            Assert.Equal(TubeCadCam.Cam.MotionKind.Cut,
                part.Motions.First(motion => motion.Kind != TubeCadCam.Cam.MotionKind.Rapid).Kind);
            Assert.Equal(TubeCadCam.Cam.MotionKind.Separation, part.Motions[^1].Kind);
        });
    }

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
            var editor = new MainViewModel(store, null, null, importer);
            editor.LoadModel(imported.Value, null);
            Assert.Equal(new[] { FeatureKind.Hole, FeatureKind.Slot, FeatureKind.EndMiter, FeatureKind.TubePenetration }, editor.FeatureKinds);
            editor.AddFeatureCommand.Execute(FeatureKind.Hole);
            var originalHole = Assert.Single(editor.Features);
            var edited = Assert.IsType<TubeScene>(editor.Scene);
            Assert.Empty(edited.Failures);
            Assert.True(edited.Solid.Topology.IsValidSolid);
            Assert.InRange(mesh.SignedVolume() - edited.Body.SignedVolume(), 140, 190);
            originalHole.ThroughBody = true;
            Assert.Empty(editor.Scene!.Failures);
            Assert.InRange((mesh.SignedVolume() - editor.Scene.Body.SignedVolume()) /
                (mesh.SignedVolume() - edited.Body.SignedVolume()), 1.9, 2.1);
            originalHole.ThroughBody = false;
            var diameter = Assert.Single(originalHole.Parameters, parameter => parameter.Name == "Diameter");
            diameter.Value = 8;
            Assert.Empty(editor.Scene!.Failures);
            Assert.InRange(mesh.SignedVolume() - editor.Scene.Body.SignedVolume(), 90, 120);
            diameter.Value = 10;
            Assert.Equal(edited.Body.SignedVolume(), editor.Scene!.Body.SignedVolume(), 6);
            Assert.Same(editor.Scene.Body, editor.NestingModel!.ImportedBody!.Mesh);
            Assert.True((await store.SaveAsync(document, editor.Model!)).IsSuccess);
            var loaded = await store.LoadAsync(document);
            Assert.True(loaded.IsSuccess);
            Assert.Equal(transform, loaded.Value.ImportedBody?.CoordinateTransform);
            Assert.Single(loaded.Value.Features);
            editor.NewDocument();
            await editor.OpenPathAsync(document);
            Assert.Empty(editor.Scene!.Failures);
            Assert.Equal(edited.Body.SignedVolume(), editor.Scene.Body.SignedVolume(), 6);
            editor.SelectedFeature = Assert.Single(editor.Features);
            editor.DuplicateSelectedFeature();
            Assert.Single(editor.Scene!.Failures);
            Assert.Equal(edited.Body.SignedVolume(), editor.Scene.Body.SignedVolume(), 6);
            editor.RemoveSelectedFeature();
            editor.SelectedFeature = Assert.Single(editor.Features);
            editor.RemoveSelectedFeature();
            Assert.Equal(mesh.SignedVolume(), editor.Scene!.Body.SignedVolume(), 6);

            editor.AddFeatureCommand.Execute(FeatureKind.TubePenetration);
            var insertion = Assert.Single(editor.Features);
            Assert.Single(insertion.Parameters, parameter => parameter.Name == "InsertionTilt").Value = 25;
            Assert.Empty(editor.Scene!.Failures);
            double oneWall = mesh.SignedVolume() - editor.Scene.Body.SignedVolume();
            Assert.InRange(oneWall, 150, 210);
            Assert.Equal(0, insertion.InsertionDepthIndex);
            insertion.InsertionDepthIndex = 1;
            Assert.True(insertion.ThroughBody);
            Assert.Empty(editor.Scene!.Failures);
            double throughBody = mesh.SignedVolume() - editor.Scene.Body.SignedVolume();
            Assert.InRange(throughBody / oneWall, 1.9, 2.1);
            Assert.True(editor.Scene.Solid.Topology.IsValidSolid);
            Assert.True((await store.SaveAsync(document, editor.Model!)).IsSuccess);
            await editor.OpenPathAsync(document);
            var savedInsertion = Assert.IsType<TubePenetrationFeature>(Assert.Single(editor.Model!.Features));
            Assert.True(savedInsertion.ThroughBody);
            Assert.Equal(25, savedInsertion.InsertionTiltDeg);
            Assert.Empty(editor.Scene!.Failures);
            editor.SelectedFeature = Assert.Single(editor.Features);
            editor.RemoveSelectedFeature();

            editor.AddFeatureCommand.Execute(FeatureKind.Slot);
            var slot = Assert.Single(editor.Features);
            Assert.Empty(editor.Scene!.Failures);
            Assert.InRange(mesh.SignedVolume() - editor.Scene.Body.SignedVolume(), 440, 490);
            var rotation = Assert.Single(slot.Parameters, parameter => parameter.Name == "Rotation");
            if (!round)
            {
                rotation.Value = 35;
                Assert.Single(editor.Scene!.Failures);
                Assert.Equal(mesh.SignedVolume(), editor.Scene.Body.SignedVolume(), 6);
            }
            rotation.Value = 20;
            Assert.Empty(editor.Scene!.Failures);

            editor.AddFeatureCommand.Execute(FeatureKind.EndMiter);
            var miter = Assert.IsType<FeatureViewModel>(editor.SelectedFeature);
            Assert.Empty(editor.Scene!.Failures);
            double startCutVolume = editor.Scene.Body.SignedVolume();
            Assert.True(editor.Scene.Solid.Topology.IsValidSolid);
            Assert.InRange(mesh.SignedVolume() - startCutVolume, 1100, 5100);
            var startPlane = EndPlane.ForMiter(Assert.IsType<EndMiterFeature>(editor.Model!.Features[1]), profile.Outer, length);
            VerifyMiterFace(editor.Scene.Body, startPlane, TubeEnd.Start);
            miter.End = TubeEnd.End;
            Assert.Empty(editor.Scene!.Failures);
            Assert.InRange(Math.Abs(editor.Scene.Body.SignedVolume() - startCutVolume), 0, 40);
            var endPlane = EndPlane.ForMiter(Assert.IsType<EndMiterFeature>(editor.Model!.Features[1]), profile.Outer, length);
            VerifyMiterFace(editor.Scene.Body, endPlane, TubeEnd.End);
            var actualEnd = Assert.IsAssignableFrom<IReadOnlyList<Vector3>>(editor.Scene.EndContours?.End);
            Assert.True(actualEnd.Max(point => point.X) - actualEnd.Min(point => point.X) > 10);
            var miterPreview = new TubeCadCam.Application.Services.NestedBarPreview(editor.NestingModel!);
            var miterPlan = miterPreview.Generate(500, 1, new(0, 0, 0));
            Assert.True(miterPlan.IsSuccess, string.Join(", ", miterPlan.Issues.Select(issue => issue.Message)));
            var rimMotions = miterPlan.Value.Plan.Parts[0].Motions
                .Where(motion => motion.Kind == TubeCadCam.Cam.MotionKind.Separation).ToArray();
            Assert.Equal(actualEnd.Count, rimMotions.Length);
            Assert.Contains(rimMotions, motion => Math.Abs(motion.Start.X - motion.End.X) > 0.1);
            Assert.True((await store.SaveAsync(document, editor.Model!)).IsSuccess);
            editor.NewDocument();
            await editor.OpenPathAsync(document);
            Assert.Equal(new[] { FeatureKind.Slot, FeatureKind.EndMiter }, editor.Features.Select(feature => feature.Kind));
            Assert.Empty(editor.Scene!.Failures);
        }
        finally { File.Delete(document); }
    }

    private static void VerifyMiterFace(TubeCadCam.Geometry.TriangleMesh mesh, EndPlane plane, TubeEnd end)
    {
        const double tolerance = 0.01;
        var onPlane = new List<Vector3>();
        foreach (Vector3 point in mesh.Positions)
        {
            double delta = point.X - plane.XAt(new(point.Y, point.Z));
            Assert.True(end == TubeEnd.Start ? delta >= -tolerance : delta <= tolerance);
            if (Math.Abs(delta) < tolerance)
                onPlane.Add(point);
        }
        Assert.NotEmpty(onPlane);
        Assert.True(onPlane.Max(point => point.X) - onPlane.Min(point => point.X) > 10);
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
    public async Task Reference_files_import_render_survive_save_reload_and_support_nesting()
    {
        string root = Environment.GetEnvironmentVariable("TUBECAD_STEP_DIR")!;
        string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Where(p => Path.GetExtension(p).Equals(".step", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(p).Equals(".stp", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.NotEmpty(files);
        var importer = new OpenCascadeStepImporter();
        var nestingFailures = new List<string>();
        var machiningFailures = new List<string>();
        foreach (string file in files)
        {
            using var stream = File.OpenRead(file);
            var result = await importer.ImportAsync(stream);
            Assert.True(result.IsSuccess, Path.GetFileName(file) + ": " + string.Join("; ", result.Issues.Select(i => i.Message)));
            var model = result.Value;
            Assert.NotNull(model.ImportedBody);
            output.WriteLine($"INNENKONTUREN {Path.GetFileName(file)}: {model.ImportedBody.InteriorContours?.Count ?? 0}");
            output.WriteLine($"GEHRUNG {Path.GetFileName(file)}: Start={model.ImportedBody.EndContours?.Start?.Count ?? 0}, Ende={model.ImportedBody.EndContours?.End?.Count ?? 0}");
            VerifyReferenceMachining(importer, model, Path.GetFileName(file), machiningFailures);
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
                vm.ShowSectionCommand.Execute(null);
                await vm.OpenPathAsync(file);
                Assert.NotNull(vm.Model?.ImportedBody);
                Assert.NotNull(vm.Scene);
                Assert.True(vm.Is3D);
                Assert.False(vm.CanEditProfile);
                Assert.True(vm.CanOpenNesting);
                if (vm.LengthMm > 6000)
                {
                    var nest = new NestedBarViewModel(vm.NestingModel!);
                    nest.GenerateCommand.Execute(null);
                    Assert.Single(nest.Placements);
                    Assert.True(nest.RemnantMm > 0);
                }
                Assert.Equal(scene.Value.Body.TriangleCount, vm.Scene.Body.TriangleCount);
                if (Path.GetFileNameWithoutExtension(file).Equals("SquareSample", StringComparison.OrdinalIgnoreCase))
                {
                    Assert.True(vm.CanEditStep, Path.GetFileName(file));
                    var originalMesh = vm.Scene.Body;
                    vm.AddFeatureCommand.Execute(FeatureKind.Hole);
                    var hole = Assert.Single(vm.Features);
                    Assert.Single(hole.Parameters, parameter => parameter.Name == "AxialPosition").Value = model.Part.LengthMm / 4;
                    Assert.Empty(vm.Scene!.Failures);
                    Assert.True(vm.Scene.Body.SignedVolume() < originalMesh.SignedVolume(), Path.GetFileName(file));
                    vm.RemoveSelectedFeature();
                    Assert.Same(originalMesh, vm.Scene!.Body);

                    vm.AddFeatureCommand.Execute(FeatureKind.Slot);
                    var slot = Assert.Single(vm.Features);
                    Assert.Single(slot.Parameters, parameter => parameter.Name == "AxialPosition").Value = model.Part.LengthMm / 4;
                    Assert.True(vm.Scene!.Failures.Count == 0, string.Join(", ", vm.Scene.Failures.Select(failure => failure.Message)));
                    double slotVolume = vm.Scene.Body.SignedVolume();
                    Assert.True(slotVolume < originalMesh.SignedVolume(), Path.GetFileName(file));

                    vm.AddFeatureCommand.Execute(FeatureKind.EndMiter);
                    Assert.True(vm.Scene!.Failures.Count == 0, string.Join(", ", vm.Scene.Failures.Select(failure => failure.Message)));
                    Assert.True(vm.Scene.Body.SignedVolume() < slotVolume, Path.GetFileName(file));
                    vm.RemoveSelectedFeature();
                    vm.RemoveSelectedFeature();
                    Assert.Same(originalMesh, vm.Scene!.Body);
                    output.WriteLine($"BEARBEITUNG {Path.GetFileName(file)}: Bohrung, Langloch, Gehrung und Rückkehr zum Original geprüft.");
                }
                var nestingFailure = Record.Exception(() => VerifyNesting(vm, model.Part.LengthMm));
                if (nestingFailure is not null)
                    nestingFailures.Add($"{Path.GetFileName(file)}: {nestingFailure.Message}");
                else
                    output.WriteLine($"NESTING {Path.GetFileName(file)}: Belegung, Verschiebung, Nutzrest und Überschneidung geprüft.");
                vm.Name = "Umbenannt";
                Assert.NotNull(vm.Model?.ImportedBody);
                vm.NewDocument();
                Assert.Null(vm.Model?.ImportedBody);
            }
            finally { File.Delete(saved); }
            output.WriteLine($"{Path.GetFileName(file)}: {model.ImportedBody.Mesh.TriangleCount} Dreiecke, Volumenfehler {volumeError:P3}, Länge {model.Part.LengthMm:0.###} mm");
        }
        Assert.True(nestingFailures.Count + machiningFailures.Count == 0,
            string.Join(Environment.NewLine, nestingFailures.Concat(machiningFailures)));
    }

    private void VerifyReferenceMachining(OpenCascadeStepImporter importer, TubeModel model, string name, List<string> failures)
    {
        double length = model.Part.LengthMm;
        var slots = from fraction in new[] { 0.25, 0.5, 0.75 }
                    from angle in new[] { 0.0, 270.0, 180.0, 90.0, 45.0, 135.0, 225.0, 315.0 }
                    select new SlotFeature(Guid.NewGuid(), fraction * length, angle, 20, 6);
        Check("Langloch", slots);
        foreach (TubeEnd end in Enum.GetValues<TubeEnd>())
        {
            var miters = new[] { 90.0, 0.0, 270.0, 180.0 }.Select(axis => new EndMiterFeature(Guid.NewGuid(), end, 15, axis));
            Check($"Gehrung {end}", miters);
        }

        void Check(string operation, IEnumerable<TubeFeature> candidates)
        {
            var reasons = new HashSet<string>();
            foreach (TubeFeature feature in candidates)
            {
                TubeModel edited = model.AddFeature(feature);
                var validation = edited.Validate().Where(issue => issue.Severity == TubeCadCam.Domain.Common.IssueSeverity.Error).ToArray();
                if (validation.Length > 0)
                {
                    reasons.UnionWith(validation.Select(issue => issue.Code));
                    continue;
                }
                var result = importer.BuildEditedScene(edited);
                if (!result.IsSuccess)
                {
                    reasons.UnionWith(result.Issues.Select(issue => issue.Message));
                    continue;
                }
                var scene = result.Value;
                if (scene.Failures.Count > 0)
                {
                    reasons.UnionWith(scene.Failures.Select(failure => failure.Message));
                    continue;
                }
                double removed = model.ImportedBody!.Mesh.SignedVolume() - scene.Body.SignedVolume();
                if (removed <= 0 || !scene.Solid.Topology.IsValidSolid || !scene.Solid.AppliedFeatures.Contains(feature.Id))
                {
                    reasons.Add("Kein nachweisbarer Materialabtrag an einem gültigen Volumenkörper.");
                    continue;
                }
                string parameters = feature switch
                {
                    SlotFeature slot => $"X={slot.AxialPositionMm:0.##} mm, Winkel={slot.AngleDeg:0}°",
                    EndMiterFeature miter => $"Neigungsachse={miter.TiltAxisAngleDeg:0}°",
                    _ => "",
                };
                output.WriteLine($"SCHNITT {name} | {operation} | {parameters} | Abtrag {removed:0.##} mm³");
                return;
            }
            failures.Add($"{name} | {operation} | {string.Join(" / ", reasons.Order())}");
        }
    }

    private static void VerifyNesting(MainViewModel editor, double length)
    {
        static string Input(double value) => value.ToString(System.Globalization.CultureInfo.CurrentCulture);

        Assert.True(editor.CanOpenNesting, string.Join(", ", editor.Issues.Select(issue => issue.Message)));
        var nesting = new NestedBarViewModel(editor.Model!)
        {
            StockLengthMm = Input(2 * length + 100),
            Quantity = "2",
            KerfMm = "2",
            StartTrimMm = "5",
            EndTrimMm = "10",
        };
        nesting.GenerateCommand.Execute(null);
        Assert.True(nesting.Scene is not null, nesting.Status);
        Assert.Equal(2, nesting.Placements.Count);
        Assert.Equal(81, nesting.RemnantMm!.Value, 6);
        Assert.Equal(length + 7, nesting.Placements[1].OffsetMm, 6);
        Assert.True(nesting.HasMotion);
        Assert.True(nesting.MotionSegments[0].IsRapid);
        Assert.Contains(nesting.MotionSegments, segment => !segment.IsRapid);
        var before = nesting.Scene!;
        double expectedStockVolume = editor.Model!.Part.Profile.CrossSectionAreaMm2 * (2 * length + 100);
        Assert.InRange(Math.Abs(before.Stock.SignedVolume() / expectedStockVolume - 1), 0, 1e-6);
        Assert.Equal(editor.Scene!.Body.TriangleCount, before.Parts[1].Body.TriangleCount);
        nesting.SelectedIndex = 1;
        nesting.OffsetMm = Input(length + 27);
        nesting.MoveCommand.Execute(null);
        Assert.True(nesting.Scene is not null && !ReferenceEquals(before, nesting.Scene), nesting.Status);
        var moved = nesting.Scene!;
        Assert.Equal(61, nesting.RemnantMm!.Value, 6);
        Assert.Equal(length + 27, nesting.Placements[1].OffsetMm, 6);
        Assert.Equal(20, moved.Parts[1].Body.Bounds.Min.X - before.Parts[1].Body.Bounds.Min.X, 6);
        Assert.Equal(before.Parts[0].Body.Bounds, moved.Parts[0].Body.Bounds);
        nesting.Progress = 1;
        Assert.Equal(nesting.MotionSegments[^1].End, nesting.ToolPosition);
        double rimStartX = editor.Model?.ImportedBody?.EndContours?.End?[0].X ?? length;
        Assert.Equal(length + 27 + rimStartX, nesting.ToolPosition!.Value.X, 6);

        nesting.OffsetMm = "5";
        nesting.MoveCommand.Execute(null);
        Assert.Contains("überschneidet", nesting.Status);
        Assert.Same(moved, nesting.Scene);
    }
}
