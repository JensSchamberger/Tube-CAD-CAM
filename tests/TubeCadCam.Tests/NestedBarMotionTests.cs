using TubeCadCam.Application.Services;
using TubeCadCam.Cam;
using TubeCadCam.Geometry;
using TubeCadCam.Nesting;

namespace TubeCadCam.Tests;

public sealed class NestedBarMotionTests
{
    private static readonly StockBar Stock = new("bar", "profile", "steel", 300);

    [Fact]
    public void Composes_actual_part_paths_at_each_placement_without_synthesizing_connectors()
    {
        var nesting = BarNester.Nest(
            [new("a", Stock.ProfileKey, Stock.MaterialId, 80, 2), new("b", Stock.ProfileKey, Stock.MaterialId, 40, 1)],
            [Stock], new(2, 10, 5));
        var assignment = Assert.Single(nesting.Assignments);
        var cut = new PartMotion(MotionKind.Cut, new(80, 4, -2), new(80, 2, 4));
        var rapid = new PartMotion(MotionKind.Rapid, new(0, 8, 8), new(5, 4, 3));
        var mark = new PartMotion(MotionKind.Mark, new(5, 4, 3), new(20, 2, 3));

        var result = NestedBarMotionComposer.Compose(assignment, new Dictionary<string, PartMotionProgram>
        {
            ["a"] = new("a", [cut]),
            ["b"] = new("b", [rapid, mark]),
        });

        Assert.True(result.IsSuccess);
        Assert.Equal(79, result.Value.Assignment.RemnantMm);
        Assert.Collection(result.Value.Parts,
            first => Assert.Equal(new(MotionKind.Cut, new(90, 4, -2), new(90, 2, 4)), Assert.Single(first.Motions)),
            second => Assert.Equal(new(MotionKind.Cut, new(172, 4, -2), new(172, 2, 4)), Assert.Single(second.Motions)),
            third =>
            {
                Assert.Equal("b", third.Placement.PartId);
                Assert.Equal(new(MotionKind.Rapid, new(174, 8, 8), new(179, 4, 3)), third.Motions[0]);
                Assert.Equal(new(MotionKind.Mark, new(179, 4, 3), new(194, 2, 3)), third.Motions[1]);
            });
    }

    [Fact]
    public void Missing_motion_program_returns_a_diagnostic_instead_of_an_empty_simulation()
    {
        var result = NestedBarMotionComposer.Compose(new(Stock, [new("a", 10, 80)], 210),
            new Dictionary<string, PartMotionProgram>());

        Assert.Contains(result.Issues, issue => issue.Code == "simulation.part-motion-missing");
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void Refuses_motion_outside_the_stock()
    {
        var result = NestedBarMotionComposer.Compose(new(Stock, [new("a", 210, 80)], 10),
            new Dictionary<string, PartMotionProgram>
            {
                ["a"] = new("a", [new(MotionKind.Cut, Vector3.Zero, new(100, 0, 0))]),
            });

        Assert.Contains(result.Issues, issue => issue.Code == "simulation.motion-outside-bar");
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void Refuses_overlapping_placements()
    {
        var result = NestedBarMotionComposer.Compose(new(Stock, [new("a", 10, 80), new("a", 80, 80)], 140),
            new Dictionary<string, PartMotionProgram>
            {
                ["a"] = new("a", [new(MotionKind.Cut, Vector3.Zero, new(20, 0, 0))]),
            });

        Assert.Contains(result.Issues, issue => issue.Code == "simulation.placement-invalid");
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void Preserves_assignment_order_even_when_axial_placement_order_differs()
    {
        var first = new PlacedPart("a", 100, 20);
        var second = new PlacedPart("a", 10, 20);
        var result = NestedBarMotionComposer.Compose(new(Stock, [first, second], 180),
            new Dictionary<string, PartMotionProgram>
            {
                ["a"] = new("a", [new(MotionKind.Cut, Vector3.Zero, new(20, 0, 0))]),
            });

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { first, second }, result.Value.Assignment.Placed);
        Assert.Equal(new[] { first, second }, result.Value.Parts.Select(p => p.Placement));
    }
}
