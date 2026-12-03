using TubeCadCam.Application.Ports;
using TubeCadCam.Application.Services;
using TubeCadCam.Cad;
using TubeCadCam.Domain;
using TubeCadCam.Domain.Common;
using TubeCadCam.Domain.Profiles;
using TubeCadCam.Geometry;
using TubeCadCam.Infrastructure;
using TubeCadCam.Presentation;

namespace TubeCadCam.Tests;

public sealed class OrderPoolNestingTests
{
    [Theory]
    [InlineData(-45, true)]
    [InlineData(45, false)]
    public void Matching_miters_fit_a_shorter_bar_and_share_one_cut(double frontTilt, bool shares)
    {
        var profile = new RectangularTubeProfile(40, 30, 2);
        var rear = Model("A", 100, profile) with { Features = [new EndMiterFeature(Guid.NewGuid(), TubeEnd.End, 45, 0)] };
        var front = Model("B", 100, profile) with { Features = [new EndMiterFeature(Guid.NewGuid(), TubeEnd.Start, frontTilt, 0)] };
        var result = OrderPoolNesting.Plan([new(rear, 1), new(front, 1)], 185,
            new(2, 0, 0) { ShareMatchingMiters = true });
        Assert.True(result.IsSuccess);
        if (!shares)
        {
            Assert.Equal(2, result.Value.Bars.Count);
            return;
        }

        var bar = Assert.Single(result.Value.Bars);
        Assert.True(bar.Placements[1].OffsetMm < 90);
        var scene = bar.BuildScene();
        Assert.True(scene.IsSuccess, string.Join(" ", scene.Issues.Select(issue => issue.Message)));
        Assert.Equal(2, NestedBarPreview.GetCuts(scene.Value).Count(cut => cut.IsSeparation));
    }

    [Fact]
    public async Task Order_round_trip_restores_manual_toolpaths_even_after_saving_without_opening_preview()
    {
        var source = new OrderPoolViewModel(null) { StockLengthMm = "360", KerfMm = "2", SeparationLeadInMm = "5" };
        source.Add(Model("Teil", 100, new RectangularTubeProfile(40, 30, 2)) with
        {
            Features = [new HoleFeature(Guid.NewGuid(), 40, 90, 8)],
        });
        source.Entries[0].Quantity = "2";
        source.PlanCommand.Execute(null);
        var preview = Assert.IsType<NestedBarViewModel>(source.OpenPreview());
        preview.SelectedIndex = 0;
        var baseline = preview.MotionSegments.ToArray();
        int opening = preview.EditableContours.First(c => !c.IsSeparation).StartIndex;
        preview.SetBridge(opening, 0, 0.5, 0.25);
        preview.SetBevel(opening, -30);
        var rim = preview.EditableContours.First(c => c.IsSeparation);
        preview.SetSeparationEntry(rim.StartIndex, 0, 0.4, 3);
        preview.ReorderCut(0, 2);
        Assert.Contains(preview.MotionSegments, motion => motion.Kind == TubeCadCam.Cam.MotionKind.Bridge);
        Assert.Contains(preview.MotionSegments, motion => motion.Kind == TubeCadCam.Cam.MotionKind.LeadOut);
        Assert.Contains(preview.MotionSegments, motion => motion.BevelAngle == -30);
        Assert.NotEqual(baseline, preview.MotionSegments.ToArray());

        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.tubeorder");
        try
        {
            Assert.True((await JsonOrderPoolStore.SaveAsync(path, source.CreateDocument())).IsSuccess);
            var firstLoad = await JsonOrderPoolStore.LoadAsync(path);
            Assert.True(firstLoad.IsSuccess);
            var unopened = new OrderPoolViewModel(null);
            unopened.LoadDocument(firstLoad.Value);
            Assert.True((await JsonOrderPoolStore.SaveAsync(path, unopened.CreateDocument())).IsSuccess);
            var secondLoad = await JsonOrderPoolStore.LoadAsync(path);
            Assert.True(secondLoad.IsSuccess);
            var reopened = new OrderPoolViewModel(null);
            reopened.LoadDocument(secondLoad.Value);
            var restored = Assert.IsType<NestedBarViewModel>(reopened.OpenPreview());
            Assert.Equal(preview.Cuts.Select(cut => cut.Reference), restored.Cuts.Select(cut => cut.Reference));
            Assert.Equal(preview.MotionSegments.ToArray(), restored.MotionSegments.ToArray());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Explicit_stock_limits_planning_and_returns_reusable_remnants()
    {
        var profile = new RoundTubeProfile(40, 2);
        var part = Model("Teil", 100, profile);
        var plan = OrderPoolNesting.Plan([new(part, 3)], 6000, new(2, 0, 0),
            [new(profile, part.Part.MaterialId, 120, 1), new(profile, part.Part.MaterialId, 150, 1)]);
        Assert.True(plan.IsSuccess);
        Assert.Equal(new[] { 120d, 150d }, plan.Value.Bars.Select(bar => bar.LengthMm));
        Assert.Equal(1, Assert.Single(plan.Value.Unplaced).Quantity);
        Assert.Equal(18d, plan.Value.Bars[0].ReusableRemnant!.LengthMm);
    }

    [Fact]
    public async Task Saved_order_reopens_with_its_models_inputs_and_calculated_bars()
    {
        var source = new OrderPoolViewModel(null) { StockLengthMm = "360", KerfMm = "2" };
        source.Add(Model("Teil A", 100, new RoundTubeProfile(40, 2)));
        source.Entries[0].Quantity = "2";
        source.Entries[0].Material = "S355";
        source.AddStock();
        source.PlanCommand.Execute(null);
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.tubeorder");
        try
        {
            Assert.True((await JsonOrderPoolStore.SaveAsync(path, source.CreateDocument())).IsSuccess);
            var loaded = await JsonOrderPoolStore.LoadAsync(path);
            Assert.True(loaded.IsSuccess);
            var reopened = new OrderPoolViewModel(null);
            reopened.LoadDocument(loaded.Value);
            Assert.Equal("S355", Assert.Single(reopened.Entries).Material);
            Assert.Equal("2", reopened.Entries[0].Quantity);
            Assert.Equal("360", reopened.StockLengthMm);
            Assert.IsType<RoundTubeProfile>(Assert.Single(reopened.Stock).Profile);
            Assert.Equal(new[] { 0d, 102d }, Assert.Single(reopened.Bars).Placements.Select(part => part.OffsetMm));
            var followUp = reopened.CreateRemnantDocument();
            Assert.NotNull(followUp);
            Assert.Empty(followUp.Entries);
            Assert.Equal(156d, Assert.Single(followUp.Stock!).LengthMm);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Compatible_distinct_parts_share_a_bar_and_incompatible_parts_are_separated()
    {
        var shortPart = Model("Teil A", 100, new RoundTubeProfile(40, 2));
        var longPart = Model("Teil B", 140, new RoundTubeProfile(40, 2));
        var other = Model("Teil C", 90, new RoundTubeProfile(50, 2));

        var plan = OrderPoolNesting.Plan([new(shortPart, 2), new(longPart, 1), new(other, 1)], 360, new(2, 4, 6));

        Assert.True(plan.IsSuccess);
        Assert.Empty(plan.Value.Unplaced);
        var shared = Assert.Single(plan.Value.Bars, bar => bar.Placements.Count == 3);
        Assert.Equal(new[] { "Teil B", "Teil A", "Teil A" }, shared.Placements.Select(placement => placement.PartId));
        Assert.Equal(new[] { 4d, 146d, 248d }, shared.Placements.Select(placement => placement.OffsetMm));
        Assert.Equal(4d, shared.RemnantMm);
        Assert.Single(plan.Value.Bars, bar => bar.Placements.Count == 1 && bar.Placements[0].PartId == "Teil C");
        var scene = shared.BuildScene();
        Assert.True(scene.IsSuccess, string.Join(" ", scene.Issues.Select(issue => issue.Message)));
        Assert.Equal(3, scene.Value.Parts.Count);
        Assert.Equal(146, scene.Value.Parts[1].Body.Bounds.Min.X, 6);
    }

    [Fact]
    public void Parts_longer_than_available_stock_remain_unplaced()
    {
        var part = Model("Zu lang", 200, new RoundTubeProfile(40, 2));
        var plan = OrderPoolNesting.Plan([new(part, 2)], 200, new(2, 5, 5));

        Assert.True(plan.IsSuccess);
        Assert.Empty(plan.Value.Bars);
        Assert.Equal(2, Assert.Single(plan.Value.Unplaced).Quantity);
    }

    [Fact]
    public void Independently_sampled_profiles_with_same_section_can_share_stock()
    {
        var outer = Polygon2.Rectangle(30, 20, Vector2.Zero);
        var inner = Polygon2.Rectangle(26, 16, Vector2.Zero);
        var sampled = new List<Vector2>();
        for (int i = 0; i < outer.Vertices.Count; i++)
        {
            Vector2 a = outer.Vertices[i];
            Vector2 b = outer.Vertices[(i + 1) % outer.Vertices.Count];
            sampled.Add(a);
            sampled.Add((a + b) * 0.5);
        }
        var first = Model("Teil A", 130, new CustomProfile("A", outer, [inner]));
        var second = Model("Teil B", 140, new CustomProfile("B", new Polygon2(sampled), [inner]));
        var plan = OrderPoolNesting.Plan([new(first, 1), new(second, 1)], 300, new(0, 0, 0));

        Assert.True(plan.IsSuccess);
        var bar = Assert.Single(plan.Value.Bars);
        Assert.Equal(2, bar.Placements.Count);
        var scene = bar.BuildScene();
        Assert.True(scene.IsSuccess, string.Join(" ", scene.Issues.Select(issue => issue.Message)));
    }

    [Fact]
    public void Editing_a_pool_row_invalidates_the_precomputed_preview()
    {
        var vm = new OrderPoolViewModel(null);
        var profile = new RoundTubeProfile(40, 2);
        vm.Add(Model("Teil A", 100, profile));
        vm.Add(Model("Teil B", 120, profile));
        vm.PlanCommand.Execute(null);

        var preview = Assert.IsType<NestedBarViewModel>(vm.OpenPreview());
        Assert.Same(preview, vm.OpenPreview());
        Assert.False(preview.CanEditPlacement);
        Assert.Equal(new[] { "Teil B", "Teil A" }, preview.Placements.Select(placement => placement.PartId));
        vm.Entries[0].Quantity = "3";
        Assert.Null(vm.SelectedBar);
        Assert.Empty(vm.Bars);
    }

    [Fact]
    public async Task Multi_file_import_preserves_names_and_stock_grouping_waits_for_material()
    {
        string directory = Directory.CreateTempSubdirectory("tube-order-test-").FullName;
        string first = Path.Combine(directory, "Erstes Rohr.step");
        string second = Path.Combine(directory, "Zweites Rohr.stp");
        try
        {
            await File.WriteAllTextAsync(first, "one");
            await File.WriteAllTextAsync(second, "two");
            var profile = new RoundTubeProfile(40, 2);
            var vm = new OrderPoolViewModel(new TestImporter(profile));

            await vm.ImportAsync([first, second]);
            Assert.Equal(new[] { "Erstes Rohr", "Zweites Rohr" }, vm.Entries.Select(entry => entry.Name));
            vm.PlanCommand.Execute(null);
            Assert.Equal(2, vm.Bars.Count);

            foreach (OrderPoolEntry entry in vm.Entries)
                entry.Material = "S235";
            vm.PlanCommand.Execute(null);
            Assert.Equal(2, Assert.Single(vm.Bars).Placements.Count);
        }
        finally
        {
            File.Delete(first);
            File.Delete(second);
            Directory.Delete(directory);
        }
    }

    private sealed class TestImporter(ProfileDefinition profile) : IStepImporter
    {
        public Task<Result<TubeModel>> ImportAsync(Stream step, CancellationToken ct = default)
        {
            TubeModel imported = Model("Import", 100, profile);
            return Task.FromResult(Result<TubeModel>.Success(imported with
            {
                Part = imported.Part with { MaterialId = OrderPoolNesting.UnknownMaterial },
            }));
        }
    }

    private static TubeModel Model(string name, double length, ProfileDefinition profile) =>
        new(new TubePart(Guid.NewGuid(), name, "S235", profile, length), []);
}
