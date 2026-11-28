using TubeCadCam.Application.Services;
using TubeCadCam.Cad;
using TubeCadCam.Cam;
using TubeCadCam.Domain.Profiles;
using TubeCadCam.Geometry;
using TubeCadCam.Nesting;

namespace TubeCadCam.Tests;

public sealed class NestedBarSceneTests
{
    private static readonly RoundTubeProfile Profile = new(60, 3);

    [Fact]
    public void Builds_stock_and_final_part_geometry_in_the_same_3d_frame_as_recorded_motion()
    {
        TubeModel model = NewPart(100).AddFeature(new HoleFeature(Guid.NewGuid(), 40, 90, 10));
        var assignment = new BarAssignment(new("stock", Profile.ProfileKey, model.Part.MaterialId, 400),
            [new("a", 20, 100), new("a", 122, 100)], 176);
        var plan = NestedBarMotionComposer.Compose(assignment, new Dictionary<string, PartMotionProgram>
        {
            ["a"] = new("a", [new(MotionKind.Cut, new(40, 0, 30), new(45, 0, 30))]),
        }).Value;

        var result = NestedBarSceneBuilder.Build(plan, Profile, new Dictionary<string, TubeModel> { ["a"] = model });

        Assert.True(result.IsSuccess, string.Join(", ", result.Issues.Select(i => i.Message)));
        Assert.Same(plan, result.Value.Plan);
        var stock = result.Value.Stock;
        Assert.True(MeshTopology.Analyze(stock).IsValidSolid);
        Assert.Equal(0, stock.Bounds.Min.X, 6);
        Assert.Equal(400, stock.Bounds.Max.X, 6);
        var original = TubeSceneBuilder.Build(model).Value.Body;
        Assert.Collection(result.Value.Parts,
            first => Assert.Equal(original.Positions.Select(p => p + new Vector3(20, 0, 0)), first.Body.Positions),
            second => Assert.Equal(original.Positions.Select(p => p + new Vector3(122, 0, 0)), second.Body.Positions));
        Assert.Equal(new Vector3(164.5, 0, 30), NestedBarMotionReplay.Sample(result.Value.Plan, 1, 0, 0.5).Value.Position);
        Assert.Equal(400, result.Value.Bounds.Max.X, 6);
    }

    [Fact]
    public void Parts_with_mismatched_stock_or_dimensions_do_not_produce_visual_geometry()
    {
        TubeModel model = NewPart(100);
        var assignment = new BarAssignment(new("stock", Profile.ProfileKey, model.Part.MaterialId, 200),
            [new("a", 20, 80)], 100);
        var plan = new NestedBarMotionPlan(assignment, [new(assignment.Placed[0], [])]);
        var models = new Dictionary<string, TubeModel> { ["a"] = model };

        Assert.Contains(NestedBarSceneBuilder.Build(plan, new RoundTubeProfile(90, 3), models).Issues,
            i => i.Code == "simulation.stock-profile-mismatch");
        Assert.Contains(NestedBarSceneBuilder.Build(plan, Profile, models).Issues,
            i => i.Code == "simulation.part-geometry-mismatch");
        Assert.Contains(NestedBarSceneBuilder.Build(plan, Profile, new Dictionary<string, TubeModel>()).Issues,
            i => i.Code == "simulation.part-geometry-missing");
    }

    [Fact]
    public void Reports_a_part_with_unapplied_features_instead_of_presenting_it_as_the_final_body()
    {
        TubeModel model = NewPart(100).AddFeature(new HoleFeature(Guid.NewGuid(), 40, 90, 600));
        var assignment = new BarAssignment(new("stock", Profile.ProfileKey, model.Part.MaterialId, 200),
            [new("a", 20, 100)], 80);
        var plan = new NestedBarMotionPlan(assignment, [new(assignment.Placed[0], [])]);

        var result = NestedBarSceneBuilder.Build(plan, Profile, new Dictionary<string, TubeModel> { ["a"] = model });

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Issues, i => i.Code == "simulation.part-geometry-incomplete");
    }

    [Fact]
    public void Custom_profiles_are_compared_by_their_boundaries_even_with_equal_profile_keys()
    {
        var stock = new CustomProfile("Custom", Polygon2.Rectangle(30, 20, Vector2.Zero), []);
        var mismatch = new CustomProfile("Custom", Polygon2.Rectangle(20, 30, Vector2.Zero), []);
        var equivalent = new CustomProfile("Custom",
            new Polygon2(stock.Outer.Vertices.Reverse().ToArray()), []);
        Assert.Equal(stock.ProfileKey, mismatch.ProfileKey);
        var model = TubeModelTests.NewModel(100, mismatch);
        var assignment = new BarAssignment(new("stock", stock.ProfileKey, model.Part.MaterialId, 200),
            [new("a", 20, 100)], 80);
        var plan = new NestedBarMotionPlan(assignment, [new(assignment.Placed[0], [])]);

        Assert.Contains(NestedBarSceneBuilder.Build(plan, stock, new Dictionary<string, TubeModel> { ["a"] = model }).Issues,
            i => i.Code == "simulation.part-geometry-mismatch");
        Assert.True(NestedBarSceneBuilder.Build(plan, stock, new Dictionary<string, TubeModel>
        {
            ["a"] = model with { Part = model.Part with { Profile = equivalent } },
        }).IsSuccess);
    }

    [Theory]
    [InlineData(20, 10, true)]
    [InlineData(40, 5, false)]
    public void Custom_profiles_with_the_same_key_must_have_matching_contours(double width, double height, bool expected)
    {
        var stockProfile = new CustomProfile("Custom", Polygon2.Rectangle(20, 10, Vector2.Zero), []);
        var partProfile = new CustomProfile("Custom", Polygon2.Rectangle(width, height, Vector2.Zero), []);
        Assert.Equal(stockProfile.ProfileKey, partProfile.ProfileKey);
        var model = TubeModelTests.NewModel(60, partProfile);
        var assignment = new BarAssignment(new("stock", stockProfile.ProfileKey, model.Part.MaterialId, 200),
            [new("a", 20, 60)], 120);
        var plan = NestedBarMotionComposer.Compose(assignment, new Dictionary<string, PartMotionProgram>
        {
            ["a"] = new("a", [new(MotionKind.Mark, new(5, 0, 0), new(10, 0, 0))]),
        }).Value;

        var scene = NestedBarSceneBuilder.Build(plan, stockProfile, new Dictionary<string, TubeModel> { ["a"] = model });

        Assert.Equal(expected, scene.IsSuccess);
        if (!expected)
            Assert.Contains(scene.Issues, issue => issue.Code == "simulation.part-geometry-mismatch");
    }

    private static TubeModel NewPart(double length) => TubeModelTests.NewModel(length, Profile);
}
