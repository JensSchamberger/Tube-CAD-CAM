using System.IO;
using Occt;
using TubeCadCam.Application.Services;
using TubeCadCam.Cam;
using TubeCadCam.Step.Windows;

namespace TubeCadCam.Host.Wpf.Tests;

public sealed class StepCrossFaceContourTests
{
    [Fact]
    public async Task Rectangular_opening_crossing_two_outer_faces_is_one_cut()
    {
        var importer = new OpenCascadeStepImporter();
        using var outer = new BRepPrimAPI_MakeBox(160, 40, 30);
        using var innerOrigin = new gp_Pnt(-1, 3, 3);
        using var inner = new BRepPrimAPI_MakeBox(innerOrigin, 162, 34, 24);
        using var outerShape = outer.Shape;
        using var innerShape = inner.Shape;
        using var hollow = new BRepAlgoAPI_Cut(outerShape, innerShape);
        using var hollowShape = hollow.Shape;
        using var openingOrigin = new gp_Pnt(40, 35, 25);
        using var opening = new BRepPrimAPI_MakeBox(openingOrigin, 15, 10, 10);
        using var cutter = opening.Shape;
        using var subtraction = new BRepAlgoAPI_Cut(hollowShape, cutter);
        using var shape = subtraction.Shape;
        using var writer = new STEPControl_Writer();
        string path = Path.Combine(Path.GetTempPath(), $"tubecad-corner-{Guid.NewGuid():N}.step");
        try
        {
            Assert.Equal(IFSelect_ReturnStatus.IFSelect_RetDone, writer.Transfer(shape, STEPControl_StepModelType.STEPControl_AsIs));
            Assert.Equal(IFSelect_ReturnStatus.IFSelect_RetDone, writer.Write(path));
            await using var step = File.OpenRead(path);
            var imported = await importer.ImportAsync(step);
            Assert.True(imported.IsSuccess, string.Join("; ", imported.Issues.Select(issue => issue.Message)));
            var contour = Assert.Single(imported.Value.ImportedBody!.InteriorContours!);
            Assert.InRange(contour.Max(point => point.X) - contour.Min(point => point.X), 14.99, 15.01);
            Assert.InRange(contour.Max(point => point.Y) - contour.Min(point => point.Y), 4.99, 5.01);
            Assert.InRange(contour.Max(point => point.Z) - contour.Min(point => point.Z), 4.99, 5.01);
            var plan = new NestedBarPreview(imported.Value).Generate(300, 1, new(0, 0, 0));
            Assert.True(plan.IsSuccess, string.Join("; ", plan.Issues.Select(issue => issue.Message)));
            var motions = Assert.Single(plan.Value.Plan.Parts).Motions;
            var cut = motions.Where(segment => segment.Kind == MotionKind.Cut).ToArray();
            Assert.Equal(contour.Count, cut.Length);
            Assert.Equal(cut[0].Start, cut[^1].End);
            Assert.Equal(MotionKind.Separation, motions[^1].Kind);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
