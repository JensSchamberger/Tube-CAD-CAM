using TubeCadCam.Nesting;

namespace TubeCadCam.Tests;

public sealed class BarPlacementEditorTests
{
    private static readonly NestingSettings Settings = new(2, 10, 5);

    private static BarAssignment CreateAssignment()
    {
        var part = new NestingPart("A", "profile", "material", 30, 2);
        var bar = new StockBar("bar", part.ProfileKey, part.MaterialId, 125);
        return Assert.Single(BarNester.Nest([part], [bar], Settings).Assignments);
    }

    [Fact]
    public void Move_updates_only_the_selected_instance_and_recalculates_contiguous_tail()
    {
        var assignment = CreateAssignment();

        var moved = BarPlacementEditor.Move(assignment, 0, 74, Settings);

        Assert.True(moved.IsSuccess);
        Assert.Equal(assignment.Bar, moved.Value.Bar);
        Assert.Equal([74.0, 42.0], moved.Value.Placed.Select(part => part.OffsetMm));
        Assert.Equal([10.0, 42.0], assignment.Placed.Select(part => part.OffsetMm));
        Assert.Equal(14, moved.Value.RemnantMm);
        Assert.Equal(46, assignment.RemnantMm);
    }

    [Fact]
    public void Final_cut_kerf_may_meet_the_end_trim_exactly()
    {
        var moved = BarPlacementEditor.Move(CreateAssignment(), 1, 88, Settings);

        Assert.True(moved.IsSuccess);
        Assert.Equal(0, moved.Value.RemnantMm);
    }

    [Theory]
    [InlineData(-1, 50, "nesting.placement-index")]
    [InlineData(2, 50, "nesting.placement-index")]
    [InlineData(1, double.NaN, "nesting.placement-offset")]
    [InlineData(1, double.PositiveInfinity, "nesting.placement-offset")]
    [InlineData(0, 9, "nesting.placement-outside-usable-stock")]
    [InlineData(1, 89, "nesting.placement-outside-usable-stock")]
    [InlineData(1, 41, "nesting.placement-conflict")]
    public void Invalid_move_returns_a_diagnostic_without_changing_the_assignment(int index, double offset, string code)
    {
        var assignment = CreateAssignment();

        var moved = BarPlacementEditor.Move(assignment, index, offset, Settings);

        Assert.False(moved.IsSuccess);
        Assert.Equal(code, Assert.Single(moved.Issues).Code);
        Assert.Equal([10.0, 42.0], assignment.Placed.Select(part => part.OffsetMm));
        Assert.Equal(46, assignment.RemnantMm);
    }

    [Fact]
    public void Invalid_settings_are_rejected()
    {
        var moved = BarPlacementEditor.Move(CreateAssignment(), 1, 50, Settings with { KerfMm = double.NaN });

        Assert.False(moved.IsSuccess);
        Assert.Equal("nesting.placement-settings", Assert.Single(moved.Issues).Code);
    }
}
