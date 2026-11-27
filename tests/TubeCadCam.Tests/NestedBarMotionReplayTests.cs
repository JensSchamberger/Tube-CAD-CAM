using TubeCadCam.Application.Services;
using TubeCadCam.Cam;
using TubeCadCam.Geometry;
using TubeCadCam.Nesting;

namespace TubeCadCam.Tests;

public class NestedBarMotionReplayTests
{
    private static NestedBarMotionPlan Plan()
    {
        var first = new PlacedPart("A", 10, 20);
        var second = new PlacedPart("A", 40, 20);
        var bar = new StockBar("Bar", "Profile", "Material", 100);
        return new(new BarAssignment(bar, [first, second], 40),
        [
            new(first, [new PartMotion(MotionKind.Cut, new(10, 2, 4), new(18, 6, 12))]),
            new(second, [new PartMotion(MotionKind.Cut, new(40, 2, 4), new(48, 6, 12))]),
        ]);
    }

    [Fact]
    public void Sampling_addresses_a_specific_part_instance_and_only_its_selected_segment()
    {
        var plan = Plan();

        Assert.Equal(new Vector3(18, 6, 12), NestedBarMotionReplay.Sample(plan, 0, 0, 1).Value.Position);
        Assert.Equal(new Vector3(40, 2, 4), NestedBarMotionReplay.Sample(plan, 1, 0, 0).Value.Position);
        var frame = NestedBarMotionReplay.Sample(plan, 1, 0, 0.25).Value;
        Assert.Equal(1, frame.PlacementIndex);
        Assert.Equal(0, frame.MotionIndex);
        Assert.Equal(MotionKind.Cut, frame.Kind);
        Assert.Equal(new Vector3(42, 3, 6), frame.Position);
    }

    [Theory]
    [InlineData(-1, 0, 0.5, "simulation.placement-index")]
    [InlineData(2, 0, 0.5, "simulation.placement-index")]
    [InlineData(0, -1, 0.5, "simulation.motion-index")]
    [InlineData(0, 1, 0.5, "simulation.motion-index")]
    [InlineData(0, 0, -0.01, "simulation.progress")]
    [InlineData(0, 0, 1.01, "simulation.progress")]
    [InlineData(0, 0, double.NaN, "simulation.progress")]
    public void Sampling_rejects_index_and_progress_outside_recorded_motion(
        int placement, int motion, double progress, string code)
    {
        var sampled = NestedBarMotionReplay.Sample(Plan(), placement, motion, progress);

        Assert.False(sampled.IsSuccess);
        Assert.Equal(code, Assert.Single(sampled.Issues).Code);
    }
}
