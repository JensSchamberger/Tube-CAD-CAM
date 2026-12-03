using System.Globalization;
using TubeCadCam.Cad;
using TubeCadCam.Domain;
using TubeCadCam.Domain.Profiles;
using TubeCadCam.Presentation;

namespace TubeCadCam.Tests;

public sealed class NestedBarViewModelTests
{
    [Fact]
    public void Direct_nesting_distributes_demand_and_switches_between_bars()
    {
        var model = new TubeModel(new TubePart(Guid.NewGuid(), "Rohr", "S235", new RoundTubeProfile(40, 2), 100), []);
        var preview = new NestedBarViewModel(model) { StockLengthMm = "220", Quantity = "5" };
        preview.GenerateCommand.Execute(null);
        Assert.True(preview.HasMotion);
        Assert.Equal(3, preview.BarChoices.Count);
        Assert.Equal(2, preview.Placements.Count);
        preview.SelectedBarIndex = 2;
        Assert.Single(preview.Placements);
        Assert.Equal(120d, preview.RemnantMm);
        preview.SelectedBarIndex = 0;
        Assert.Equal(2, preview.Placements.Count);
    }

    [Fact]
    public void Nesting_applies_prepared_cuts_to_both_placed_copies()
    {
        var model = new TubeModel(new TubePart(Guid.NewGuid(), "Träger", "S235", new RectangularTubeProfile(40, 30, 2), 100),
            [new HoleFeature(Guid.NewGuid(), 40, 90, 8)]);
        var preparation = new NestedBarViewModel(model) { SeparationLeadInMm = "5" };
        preparation.GenerateCommand.Execute(null);
        int opening = preparation.EditableContours.First(c => !c.IsSeparation).StartIndex;
        preparation.SetBridge(opening, 0, 0.5, 0.25);
        preparation.SetBevel(opening, -30);
        var end = preparation.EditableContours.Last(c => c.IsSeparation);
        preparation.SetSeparationEntry(end.StartIndex, 0, 0.4, 3);
        preparation.ReorderCut(0, 1);
        var edits = Assert.IsType<TubeCadCam.Application.Services.PreparedPartCuts>(preparation.CapturePreparation());

        var nesting = new NestedBarViewModel(model) { Quantity = "2", SeparationLeadInMm = "5", PartPreparation = edits };
        nesting.GenerateCommand.Execute(null);
        Assert.True(nesting.HasMotion, nesting.Status);
        Assert.Equal(2, nesting.Placements.Count);
        for (int index = 0; index < nesting.Placements.Count; index++)
        {
            var cuts = nesting.Cuts.Where(cut => cut.Reference.PlacementIndex == index).ToArray();
            Assert.True(cuts[0].IsSeparation);
            Assert.Equal(-30, cuts[^1].BevelAngle);
            Assert.Contains(nesting.MotionSegments, motion => motion.PlacementIndex == index &&
                motion.Kind == TubeCadCam.Cam.MotionKind.Bridge);
            Assert.Contains(nesting.MotionSegments, motion => motion.PlacementIndex == index &&
                motion.Kind == TubeCadCam.Cam.MotionKind.LeadOut);
        }
    }

    [Fact]
    public void Preview_replays_vectors_and_restarts_after_a_successful_move()
    {
        NestedBarViewModel viewModel = CreateViewModel();
        viewModel.GenerateCommand.Execute(null);

        Assert.True(viewModel.HasMotion);
        Assert.True(viewModel.MotionSegments[0].IsRapid);
        Assert.Contains(viewModel.MotionSegments, segment => !segment.IsRapid);
        Assert.Equal(viewModel.MotionSegments[0].Start, viewModel.ToolPosition);
        var first = viewModel.MotionSegments[0];
        double totalDistance = viewModel.MotionSegments.Sum(segment => segment.Direction.Length);
        viewModel.Progress = first.Direction.Length / (2 * totalDistance);
        Assert.Equal(first.Start.X + first.Direction.X / 2, viewModel.ToolPosition!.Value.X, 6);
        Assert.False(viewModel.IsCutting);
        Assert.Equal(10, viewModel.ActiveCutX);
        Assert.Equal(0, viewModel.CompletedCuts);
        double frontCutEnd = viewModel.MotionSegments.TakeWhile((segment, index) => index == 0 || !segment.IsRapid)
            .Sum(segment => segment.Direction.Length);
        viewModel.Progress = (first.Direction.Length + frontCutEnd) / (2 * totalDistance);
        Assert.True(viewModel.IsCutting);
        Assert.Equal(0, viewModel.CompletedCuts);
        viewModel.Progress = frontCutEnd / totalDistance;
        Assert.Equal(0, viewModel.CompletedCuts);
        double firstPartEnd = viewModel.MotionSegments.TakeWhile(segment => segment.PlacementIndex == 0)
            .Sum(segment => segment.Direction.Length);
        viewModel.Progress = firstPartEnd / totalDistance;
        Assert.Equal(1, viewModel.CompletedCuts);
        Assert.True(viewModel.IsPlacementSeparated(0));
        Assert.False(viewModel.IsPlacementSeparated(1));
        Assert.Equal(70, viewModel.LastCompletedCutX);
        viewModel.Progress = 0;
        viewModel.IsPlaying = true;
        viewModel.AdvancePlayback(1);
        Assert.True(viewModel.Progress > 0);
        Assert.NotEqual(viewModel.MotionSegments[0].Start, viewModel.ToolPosition);
        double normalSpeedProgress = viewModel.Progress;
        viewModel.Progress = 0;
        viewModel.PlaybackSpeed = 0.25;
        viewModel.AdvancePlayback(1);
        Assert.InRange(viewModel.Progress, 0.000001, normalSpeedProgress);
        viewModel.PlaybackSpeed = 1;
        viewModel.IsPlaying = false;
        double paused = viewModel.Progress;
        viewModel.AdvancePlayback(1);
        Assert.Equal(paused, viewModel.Progress);
        viewModel.IsPlaying = true;
        viewModel.AdvancePlayback(100);
        Assert.Equal(1, viewModel.Progress);
        Assert.False(viewModel.IsPlaying);
        Assert.False(viewModel.IsCutting);
        Assert.Equal(2, viewModel.CompletedCuts);
        Assert.True(viewModel.IsPlacementSeparated(1));
        Assert.Equal(viewModel.MotionSegments[^1].End, viewModel.ToolPosition);

        viewModel.SelectedIndex = 1;
        viewModel.OffsetMm = "120";
        viewModel.MoveCommand.Execute(null);
        Assert.Equal(0, viewModel.Progress);
        Assert.Equal(0, viewModel.CompletedCuts);
        Assert.Equal(180, viewModel.MotionSegments[^1].End.X, 6);
        Assert.Equal(viewModel.MotionSegments[0].Start, viewModel.ToolPosition);
    }

    [Fact]
    public void Move_updates_selected_instance_geometry_and_remnant_using_generated_settings()
    {
        NestedBarViewModel viewModel = CreateViewModel();
        viewModel.GenerateCommand.Execute(null);

        Assert.Equal(2, viewModel.Placements.Count);
        Assert.Equal(72, viewModel.Scene!.Parts[1].Body.Bounds.Min.X, 6);
        viewModel.SelectedIndex = 1;
        viewModel.KerfMm = "20";
        viewModel.EndTrimMm = "30";
        viewModel.OffsetMm = 125.5.ToString(CultureInfo.CurrentCulture);
        viewModel.MoveCommand.Execute(null);

        Assert.Equal(1, viewModel.SelectedIndex);
        Assert.Equal(7.5, viewModel.RemnantMm!.Value, 6);
        Assert.Equal(10, viewModel.Scene!.Parts[0].Body.Bounds.Min.X, 6);
        Assert.Equal(125.5, viewModel.Scene.Parts[1].Body.Bounds.Min.X, 6);
        Assert.Equal(200, viewModel.Scene.Stock.Bounds.Max.X, 6);
    }

    [Fact]
    public void Rejected_move_retains_selection_geometry_and_remnant_and_reports_failure()
    {
        NestedBarViewModel viewModel = CreateViewModel();
        viewModel.GenerateCommand.Execute(null);
        viewModel.SelectedIndex = 1;
        var original = viewModel.Scene;
        Assert.NotNull(original);
        double? remnant = viewModel.RemnantMm;
        string status = viewModel.Status;
        viewModel.OffsetMm = "60";
        viewModel.MoveCommand.Execute(null);

        Assert.Equal(1, viewModel.SelectedIndex);
        Assert.Same(original, viewModel.Scene);
        Assert.Equal(remnant, viewModel.RemnantMm);
        Assert.Equal(72, viewModel.Scene!.Parts[1].Body.Bounds.Min.X, 6);
        Assert.NotEqual(status, viewModel.Status);
        Assert.Contains("überschneidet", viewModel.Status);
    }

    private static NestedBarViewModel CreateViewModel()
    {
        var model = new TubeModel(new TubePart(Guid.NewGuid(), "Teil", "steel", new RoundTubeProfile(20, 2), 60), []);
        return new NestedBarViewModel(model)
        {
            StockLengthMm = "200",
            Quantity = "2",
            KerfMm = "2",
            StartTrimMm = "10",
            EndTrimMm = "5",
        };
    }
}
