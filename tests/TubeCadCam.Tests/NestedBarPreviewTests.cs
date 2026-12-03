using TubeCadCam.Application.Services;
using TubeCadCam.Cad;
using TubeCadCam.Cam;
using TubeCadCam.Domain;
using TubeCadCam.Domain.Profiles;
using TubeCadCam.Geometry;

namespace TubeCadCam.Tests;

public sealed class NestedBarPreviewTests
{
    [Fact]
    public void Bevel_tracks_original_contour_when_cut_order_changes()
    {
        var part = new TubePart(Guid.NewGuid(), "Teil", "S235", new RectangularTubeProfile(40, 30, 2), 100);
        var model = new TubeModel(part, [new HoleFeature(Guid.NewGuid(), 40, 90, 8)]);
        var scene = new NestedBarPreview(model).Generate(300, 2, new(0, 0, 0)).Value;
        var cut = NestedBarPreview.GetCuts(scene)[0];
        scene = NestedBarPreview.SetBevel(scene, cut.Reference, -30).Value;
        scene = NestedBarPreview.ReorderCut(scene, 0, 2);
        Assert.Equal(-30, NestedBarPreview.GetCuts(scene)[2].BevelAngle);
        Assert.All(NestedBarPreview.GetMotionSegments(scene).Where(m => m.BevelAngle != 0),
            m => Assert.True(m.Kind == MotionKind.Cut && m.PlacementIndex == 0));
        Assert.Contains(NestedBarPreview.GetMotionSegments(scene), m => m.BevelAngle == -30);
        Assert.False(NestedBarPreview.SetBevel(scene, cut.Reference, 90).IsSuccess);
        scene = NestedBarPreview.SetBevel(scene, cut.Reference, 0).Value;
        Assert.All(NestedBarPreview.GetMotionSegments(scene), m => Assert.Equal(0, m.BevelAngle));
    }

    [Theory]
    [InlineData(false, TubeEnd.Start)]
    [InlineData(true, TubeEnd.Start)]
    [InlineData(true, TubeEnd.End)]
    public void Whole_bar_order_moves_a_shared_separation_and_runs_an_open_notch(bool angleProfile, TubeEnd end)
    {
        ProfileDefinition profile = angleProfile ? new LProfile(50, 50, 5) : new RectangularTubeProfile(40, 30, 2);
        var notch = new EndNotchFeature(Guid.NewGuid(), end, 90, 12, 25, 3)
        {
            FacePlacement = angleProfile ? new SectionSurface(ProfileSectionBuilder.Build(profile).Outer).DefaultFace(-6, 6) : null,
        };
        var model = new TubeModel(new TubePart(Guid.NewGuid(), "Teil", "S235", profile, 100), [notch]);
        var scene = new NestedBarPreview(model).Generate(300, 2, new(0, 0, 0)).Value;
        var cuts = NestedBarPreview.GetCuts(scene);
        Assert.Equal(4, cuts.Count);
        Assert.Equal(2, cuts.Count(cut => cut.IsSeparation));
        var notchEdges = NestedBarContourEditor.GetContours(scene, 0)[0].Edges;
        double rimX = end == TubeEnd.Start ? 0 : 100;
        Assert.Equal(rimX, notchEdges[0].Start.X, 6);
        Assert.Equal(rimX, notchEdges[^1].End.X, 6);
        Assert.NotEqual(notchEdges[0].Start, notchEdges[^1].End);
        Assert.Contains(notchEdges, edge => Math.Abs(edge.End.X - rimX) > 20);
        var reordered = NestedBarPreview.ReorderCut(scene, 1, 3);
        Assert.Equal(new[] { cuts[0].Reference, cuts[2].Reference, cuts[3].Reference, cuts[1].Reference },
            NestedBarPreview.GetCuts(reordered).Select(cut => cut.Reference));
        var motions = NestedBarPreview.GetMotionSegments(reordered);
        Assert.All(motions.Zip(motions.Skip(1)), pair => Assert.Equal(pair.First.End, pair.Second.Start));
        Assert.Equal(100, motions[^1].End.X, 6);
        Assert.Equal(MotionKind.Separation, motions[^1].Kind);
    }

    [Fact]
    public void Setting_a_seam_and_bridge_updates_the_toolpath_without_losing_the_bridge_on_reorder()
    {
        var model = new TubeModel(new TubePart(Guid.NewGuid(), "Teil", "S235", new RectangularTubeProfile(40, 30, 2), 100),
            [new SlotFeature(Guid.NewGuid(), 25, 90, 12, 6), new HoleFeature(Guid.NewGuid(), 65, 90, 8)]);
        var scene = new NestedBarPreview(model).Generate(300, 2, new(2, 0, 0, 5)).Value;
        var contours = NestedBarContourEditor.GetContours(scene, 0);
        var rim = contours.Single(contour => contour.IsSeparation);
        int edge = Enumerable.Range(0, rim.Edges.Count).MaxBy(i => (rim.Edges[i].End - rim.Edges[i].Start).Length);
        var selected = rim.Edges[edge];
        var entry = selected.Start + (selected.End - selected.Start) * 0.4;
        var edited = NestedBarContourEditor.SetSeparationEntry(scene, 0, rim.StartIndex, edge, 0.4, 3).Value;
        var lead = Assert.Single(edited.Plan.Parts[0].Motions, motion => motion.Kind == MotionKind.LeadIn);
        Assert.Equal(entry, lead.End);
        Assert.Equal(entry.X + 5, lead.Start.X);
        var exit = Assert.Single(edited.Plan.Parts[0].Motions, motion => motion.Kind == MotionKind.LeadOut);
        Assert.Equal(entry, exit.Start);
        Assert.InRange(exit.End.X, entry.X + 0.001, lead.Start.X);
        Assert.NotEqual(lead.Start, exit.End);
        Assert.Equal(exit.End, edited.Plan.Parts[1].Motions[0].Start);

        var opening = contours.First(contour => !contour.IsSeparation);
        edited = NestedBarContourEditor.SetBridge(edited, 0, opening.StartIndex, 0, 0.5, 1).Value;
        edited = NestedBarPreview.ReorderInteriorCut(edited, 0, 0, 1);
        var bridges = edited.Plan.Parts[0].Motions.Where(motion => motion.Kind == MotionKind.Bridge).ToArray();
        Assert.Equal(1, bridges.Sum(motion => (motion.End - motion.Start).Length), 6);
        Assert.All(NestedBarPreview.GetMotionSegments(edited).Where(segment => segment.Kind == MotionKind.Bridge),
            segment => Assert.False(segment.IsCutting));
        Assert.Equal(2, NestedBarPreview.GetInteriorCuts(edited, 0).Count);
        Assert.All(edited.Plan.Parts, part =>
            Assert.All(part.Motions.Zip(part.Motions.Skip(1)), pair => Assert.Equal(pair.First.End, pair.Second.Start)));
        var reorderedOpening = NestedBarContourEditor.GetContours(edited, 0)
            .Single(contour => contour.Edges.Any(motion => motion.Kind == MotionKind.Bridge));
        var restored = NestedBarContourEditor.RemoveBridges(edited, 0, reorderedOpening.StartIndex);
        Assert.True(restored.IsSuccess);
        Assert.DoesNotContain(restored.Value.Plan.Parts[0].Motions, motion => motion.Kind == MotionKind.Bridge);
    }

    [Fact]
    public void Plasma_leads_enter_both_straight_ends_from_reserved_waste()
    {
        var profile = new RectangularTubeProfile(40, 30, 2);
        var model = new TubeModel(new TubePart(Guid.NewGuid(), "Teil", "S235", profile, 100),
            [new HoleFeature(Guid.NewGuid(), 25, 90, 8), new HoleFeature(Guid.NewGuid(), 65, 90, 8)]);
        var preview = new NestedBarPreview(model);
        var settings = new NestedBarPreviewSettings(2, 0, 0, SeparationLeadInMm: 5);
        var result = preview.Generate(300, 2, settings);
        Assert.True(result.IsSuccess);
        var scene = result.Value;
        Assert.Equal(112, scene.Plan.Assignment.Placed[1].OffsetMm);
        var leads = scene.Plan.Parts.SelectMany(part => part.Motions).Where(motion => motion.Kind == MotionKind.LeadIn);
        Assert.Equal(new[] { (105d, 100d), (107d, 112d), (217d, 212d) },
            leads.Select(motion => (motion.Start.X, motion.End.X)));
        Assert.All(leads, motion => Assert.True(motion.End.Y == 0 || motion.End.Z == 0));
        Assert.False(preview.Move(scene, 1, 107, settings).IsSuccess);
        Assert.False(preview.Move(scene, 0, 3, settings).IsSuccess);
        var single = preview.Generate(107, 1, settings);
        Assert.True(single.IsSuccess);
        Assert.False(preview.Move(preview.Generate(200, 1, settings).Value, 0, 3, settings).IsSuccess);
        var reordered = NestedBarPreview.ReorderInteriorCut(scene, 0, 0, 1);
        Assert.Equal(leads, reordered.Plan.Parts.SelectMany(part => part.Motions).Where(motion => motion.Kind == MotionKind.LeadIn));
        Assert.All(reordered.Plan.Parts, part =>
            Assert.All(part.Motions.Zip(part.Motions.Skip(1)), pair => Assert.Equal(pair.First.End, pair.Second.Start)));
    }

    [Fact]
    public void Adjacent_straight_parts_share_one_separation_with_one_kerf_allowance()
    {
        var profile = new RectangularTubeProfile(40, 30, 2);
        var model = new TubeModel(new TubePart(Guid.NewGuid(), "Teil", "S235", profile, 100), []);
        var result = new NestedBarPreview(model).Generate(300, 2, new(2, 0, 0));
        Assert.True(result.IsSuccess);
        var scene = result.Value;
        Assert.Equal(102, scene.Parts[1].Placement.OffsetMm);
        PartMotion[] separation = scene.Plan.Parts.SelectMany(part => part.Motions)
            .Where(motion => motion.Kind == MotionKind.Separation).ToArray();
        Assert.Equal(new double[] { 100, 202 }, separation.Select(motion => motion.Start.X).Distinct());
        Assert.Equal(2 * ProfileSectionBuilder.Build(profile).Outer.Vertices.Count, separation.Length);
    }

    [Fact]
    public void Mitered_part_replays_the_end_plane_in_stock_coordinates()
    {
        var profile = new RectangularTubeProfile(40, 30, 2);
        var miter = new EndMiterFeature(Guid.NewGuid(), TubeEnd.End, 30, 90);
        var model = new TubeModel(new TubePart(Guid.NewGuid(), "Gehrung", "S235", profile, 200), [miter]);
        var preview = new NestedBarPreview(model);
        var plan = preview.Generate(500, 2, new(0, 0, 0));
        Assert.True(plan.IsSuccess, string.Join(", ", plan.Issues.Select(issue => issue.Message)));
        var endPlane = EndPlane.ForMiter(miter, ProfileSectionBuilder.Build(profile).Outer, 200);
        var second = plan.Value.Plan.Parts[1];
        var cuts = second.Motions.Where(motion => motion.Kind == MotionKind.Separation).ToArray();
        Assert.Contains(cuts, cut => cut.Start.X == 200 && cut.End.X == 200);
        var lastRim = cuts.Where(cut => cut.Start.X > 200 && cut.End.X > 200).ToArray();
        Assert.NotEmpty(lastRim);
        foreach (var point in lastRim.Select(cut => cut.Start))
            Assert.Equal(200 + endPlane.XAt(new(point.Y, point.Z)), point.X, 6);
        Assert.True(lastRim.Max(cut => cut.Start.X) - lastRim.Min(cut => cut.Start.X) > 10);
    }

    [Fact]
    public void Applied_wall_opening_is_cut_before_each_parts_separation()
    {
        var profile = new RoundTubeProfile(60, 3);
        var model = new TubeModel(new TubePart(Guid.NewGuid(), "Teil", "steel", profile, 100),
            [new HoleFeature(Guid.NewGuid(), 40, 90, 12)]);
        var preview = new NestedBarPreview(model);
        var result = preview.Generate(300, 2, new(0, 0, 0));
        Assert.True(result.IsSuccess);
        for (int i = 0; i < 2; i++)
        {
            PartMotion[] cutting = result.Value.Plan.Parts[i].Motions.Where(motion => motion.Kind != MotionKind.Rapid).ToArray();
            Assert.Equal(MotionKind.Cut, cutting[0].Kind);
            Assert.Equal(MotionKind.Separation, cutting[^1].Kind);
            Assert.InRange(cutting[0].Start.X, i * 100 + 34, i * 100 + 46);
            Assert.Equal(i * 100 + 100, cutting[^1].End.X, 6);
        }
    }

    [Fact]
    public void Reordering_an_interior_cut_reconnects_rapids_and_keeps_separation_last()
    {
        var model = new TubeModel(new TubePart(Guid.NewGuid(), "Teil", "steel", new RoundTubeProfile(60, 3), 100),
            [new HoleFeature(Guid.NewGuid(), 25, 90, 8), new HoleFeature(Guid.NewGuid(), 65, 90, 8)]);
        var result = new NestedBarPreview(model).Generate(300, 2, new(0, 0, 0));
        Assert.True(result.IsSuccess);
        var scene = result.Value;
        var original = NestedBarPreview.GetInteriorCuts(scene, 0);
        Assert.Equal(2, original.Count);
        var changed = NestedBarPreview.ReorderInteriorCut(scene, 0, 0, 1);
        var reordered = NestedBarPreview.GetInteriorCuts(changed, 0);
        Assert.Equal(original.Select(cut => cut.StartX).Reverse(), reordered.Select(cut => cut.StartX));
        Assert.Equal(scene.Plan.Parts[1].Motions, changed.Plan.Parts[1].Motions);
        var motions = changed.Plan.Parts[0].Motions;
        Assert.Equal(MotionKind.Separation, motions[^1].Kind);
        Assert.All(motions.Zip(motions.Skip(1)), pair => Assert.Equal(pair.First.End, pair.Second.Start));
    }

    [Fact]
    public void Invalid_profile_returns_validation_issues()
    {
        var profile = new RoundTubeProfile(20, 20);
        var model = new TubeModel(new TubePart(Guid.NewGuid(), "Teil", "steel", profile, 60), []);
        var result = new NestedBarPreview(model).Generate(200, 1, new(2, 10, 5));

        Assert.False(result.IsSuccess);
        Assert.Equal(profile.Validate(), result.Issues);
    }

    [Fact]
    public void Motion_groups_connect_in_axial_order_when_part_list_order_differs()
    {
        var profile = new RoundTubeProfile(20, 2);
        var model = new TubeModel(new TubePart(Guid.NewGuid(), "Teil", "steel", profile, 60), []);
        var preview = new NestedBarPreview(model);
        var settings = new NestedBarPreviewSettings(2, 10, 5);
        var initial = preview.Generate(300, 2, settings);
        Assert.True(initial.IsSuccess);
        var moved = preview.Move(initial.Value, 0, 150, settings);
        Assert.True(moved.IsSuccess);

        var scene = moved.Value;
        var first = scene.Plan.Parts[1].Motions;
        var second = scene.Plan.Parts[0].Motions;
        var outer = ProfileSectionBuilder.Build(profile).Outer.Vertices;
        var start = new Vector3(0, outer[0].X, outer[0].Y);
        Assert.Equal(150, scene.Parts[0].Placement.OffsetMm);
        Assert.Equal(72, scene.Parts[1].Placement.OffsetMm);
        Assert.Equal(2 * (outer.Count + 1), first.Count);
        Assert.Equal(2 * (outer.Count + 1), second.Count);
        Assert.Equal(MotionKind.Rapid, first[0].Kind);
        Assert.Equal(start, first[0].Start);
        Assert.Equal(start with { X = 72 }, first[0].End);
        Assert.Equal(start with { X = 132 }, first[outer.Count + 1].End);
        Assert.Equal(MotionKind.Rapid, second[0].Kind);
        Assert.Equal(first[^1].End, second[0].Start);
        Assert.Equal(start with { X = 150 }, second[0].End);
        Assert.Equal(start with { X = 210 }, second[outer.Count + 1].End);

        var segments = NestedBarPreview.GetMotionSegments(scene);
        Assert.Equal(first.Count + second.Count, segments.Count);
        Assert.True(segments[0].IsRapid);
        Assert.Equal(new Vector3(72, 0, 0), segments[0].Direction);
        Assert.True(segments[first.Count].IsRapid);
        Assert.Equal(new Vector3(18, 0, 0), segments[first.Count].Direction);
        Assert.False(segments[^1].IsRapid);

        foreach (var motions in new[] { first, second })
        {
            foreach (var loop in motions.Chunk(outer.Count + 1))
            {
                for (int i = 0; i < outer.Count; i++)
                {
                    Assert.Equal(MotionKind.Separation, loop[i + 1].Kind);
                    Assert.Equal(loop[i].End, loop[i + 1].Start);
                    Vector2 end = outer[(i + 1) % outer.Count];
                    Assert.Equal(new Vector3(loop[0].End.X, end.X, end.Y), loop[i + 1].End);
                }
            }
        }
    }
}
