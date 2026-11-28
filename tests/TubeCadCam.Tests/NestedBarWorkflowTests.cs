using TubeCadCam.Application.Services;
using TubeCadCam.Cad;
using TubeCadCam.Cam;
using TubeCadCam.Domain;
using TubeCadCam.Domain.Profiles;
using TubeCadCam.Geometry;
using TubeCadCam.Nesting;

namespace TubeCadCam.Tests;

public sealed class NestedBarWorkflowTests
{
    [Fact]
    public void Manual_offset_updates_remnant_and_moves_both_part_geometry_and_sampled_motion()
    {
        var profile = new RoundTubeProfile(20, 2);
        var stock = new StockBar("stock", profile.ProfileKey, "steel", 200);
        var settings = new NestingSettings(2, 10, 5);
        var nesting = BarNester.Nest(
            [new("A", profile.ProfileKey, "steel", 60, 1), new("B", profile.ProfileKey, "steel", 40, 1)],
            [stock], settings);
        var original = Assert.Single(nesting.Assignments);

        var edit = BarPlacementEditor.Move(original, 1, 125, settings);
        Assert.True(edit.IsSuccess, string.Join(", ", edit.Issues.Select(issue => issue.Message)));
        Assert.Equal(72, original.Placed[1].OffsetMm, 6);
        Assert.Equal(28, edit.Value.RemnantMm, 6);

        var plans = new Dictionary<string, PartMotionProgram>
        {
            ["A"] = new("A", [new(MotionKind.Mark, new(0, 10, 0), new(10, 10, 0))]),
            ["B"] = new("B", [new(MotionKind.Mark, new(0, 10, 0), new(10, 10, 0))]),
        };
        var movement = NestedBarMotionComposer.Compose(edit.Value, plans);
        Assert.True(movement.IsSuccess);
        var scene = NestedBarSceneBuilder.Build(movement.Value, profile, new Dictionary<string, TubeModel>
        {
            ["A"] = new(new TubePart(Guid.NewGuid(), "Teil A", "steel", profile, 60), []),
            ["B"] = new(new TubePart(Guid.NewGuid(), "Teil B", "steel", profile, 40), []),
        });
        Assert.True(scene.IsSuccess, string.Join(", ", scene.Issues.Select(issue => issue.Message)));
        Assert.Equal(200, scene.Value.Stock.Bounds.Max.X, 6);
        Assert.Equal(125, scene.Value.Parts[1].Body.Bounds.Min.X, 6);
        Assert.Equal(165, scene.Value.Parts[1].Body.Bounds.Max.X, 6);
        Assert.Equal(new Vector3(130, 10, 0), NestedBarMotionReplay.Sample(scene.Value.Plan, 1, 0, 0.5).Value.Position);
    }
}
