using TubeCadCam.Cad;
using TubeCadCam.Presentation;
using System.Text.Json;

namespace TubeCadCam.Tests;

public sealed class FeatureWorkflowTests
{
    [Theory]
    [InlineData(15)]
    [InlineData(85)]
    public void H_beam_hole_accepts_lateral_offset_from_left_edge(double offset)
    {
        var editor = new MainViewModel();
        editor.ProfileEditor.Kind = ProfileKind.H;
        editor.StageFeatureCommand.Execute(FeatureKind.Hole);
        Assert.True(editor.CanSetTopFlangeOffset);
        editor.TopFlangeOffsetText = offset.ToString(System.Globalization.CultureInfo.CurrentCulture);
        Assert.NotNull(editor.SelectedFeaturePreview);
        editor.ExecuteSelectedFeature(true);
        var hole = Assert.IsType<HoleFeature>(Assert.Single(editor.Model!.Features));
        var surface = new SectionSurface(editor.Scene!.Section.Outer);
        var face = Assert.IsType<ProfileFacePlacement>(hole.FacePlacement);
        var hit = Assert.IsType<SurfacePoint>(surface.LocateFace(face));
        Assert.Equal(surface.TopFlangeBounds()!.Value.Left + offset, hit.Position.X, 6);
        Assert.Empty(editor.Scene.Failures);
    }

    [Theory]
    [InlineData(ProfileKind.L, FeatureKind.EndNotch)]
    [InlineData(ProfileKind.U, FeatureKind.RectangularCutout)]
    [InlineData(ProfileKind.I, FeatureKind.Slot)]
    [InlineData(ProfileKind.H, FeatureKind.ContourCutout)]
    public void Open_profiles_preview_and_execute_cuts_on_an_explicit_face(ProfileKind profile, FeatureKind kind)
    {
        var editor = new MainViewModel();
        editor.ProfileEditor.Kind = profile;
        editor.StageFeatureCommand.Execute(kind);
        Assert.NotNull(editor.SelectedFeaturePreview);
        Assert.Empty(editor.Model!.Features);
        editor.ExecuteSelectedFeature(true);
        var cut = Assert.Single(editor.Model.Features);
        Assert.NotNull(cut.FacePlacement);
        Assert.Equal(cut.FacePlacement, JsonSerializer.Deserialize<TubeFeature>(JsonSerializer.Serialize(cut))!.FacePlacement);
        Assert.Empty(editor.Scene!.Failures);
        Assert.Contains(editor.Scene.Solid.TriangleTags, tag => tag.FeatureId == cut.Id);
    }

    [Fact]
    public void A_cut_on_the_inner_flange_of_a_u_profile_stays_on_that_flange()
    {
        var editor = new MainViewModel();
        editor.ProfileEditor.Kind = ProfileKind.U;
        var bounds = editor.Scene!.Section.Outer.Bounds;
        double x = 250;
        double y = bounds.Max.X - 15;
        double z = bounds.Min.Y + 8;
        editor.StageFeatureCommand.Execute(FeatureKind.Hole);
        Assert.True(editor.PlaceSelectedCut(new(x, y, z)));
        editor.ExecuteSelectedFeature(true);
        Assert.True(editor.Model!.Features.Count == 1, editor.Status);
        var opening = Assert.Single(editor.Scene!.Solid.Edges, edge => edge.Side == EdgeSide.Upper);
        Assert.All(opening.Points, point => Assert.InRange(point.Z, z - 0.001, z + 0.001));
    }

    [Fact]
    public void H_beam_hole_can_be_placed_on_the_flange_beside_the_web()
    {
        var editor = new MainViewModel();
        editor.ProfileEditor.Kind = ProfileKind.H;
        editor.StageFeatureCommand.Execute(FeatureKind.Hole);
        Assert.True(editor.PlaceSelectedCut(new(250, -25, 50)));
        Assert.Empty(editor.Model!.Features);
        Assert.Equal(250, editor.SelectedFeaturePreview!.Mesh.Bounds.Center.X, 6);
        editor.ExecuteSelectedFeature(true);
        Assert.True(editor.Model.Features.Count == 1, editor.Status);
        Assert.Empty(editor.Scene!.Failures);
        var opening = Assert.Single(editor.Scene.Solid.Edges, edge => edge.Side == EdgeSide.Upper);
        Assert.All(opening.Points, point => Assert.InRange(point.Y, -30.01, -19.99));
    }

    [Fact]
    public void H_beam_hole_starts_beside_the_web_and_has_a_live_preview()
    {
        var editor = new MainViewModel();
        editor.ProfileEditor.Kind = ProfileKind.H;
        var original = editor.Scene;
        editor.StageFeatureCommand.Execute(FeatureKind.Hole);
        var draft = Assert.Single(editor.Features);
        Assert.Equal(23.5, double.Parse(editor.TopFlangeOffsetText, System.Globalization.CultureInfo.CurrentCulture));
        var first = Assert.IsType<FeatureShape>(editor.SelectedFeaturePreview);
        Assert.Same(original, editor.Scene);
        draft.Parameters.Single(p => p.Name == "AxialPosition").Value = 175;
        Assert.Equal(175, editor.SelectedFeaturePreview!.Mesh.Bounds.Center.X, 6);
        Assert.NotEqual(first.Mesh.Bounds.Center.X, editor.SelectedFeaturePreview.Mesh.Bounds.Center.X);
        editor.ExecuteSelectedFeature(true);
        Assert.True(editor.Model!.Features.Count == 1, editor.Status);
        Assert.Empty(editor.Scene!.Failures);
        Assert.Contains(editor.Scene.Solid.Edges, edge => edge.FeatureId == draft.Id);
        Assert.Null(editor.SelectedFeaturePreview);
    }

    [Fact]
    public void Draft_and_edits_are_applied_only_when_executed()
    {
        var editor = new MainViewModel();
        var original = editor.Scene;
        editor.StageFeatureCommand.Execute(FeatureKind.Hole);
        Assert.Same(original, editor.Scene);
        Assert.Empty(editor.Model!.Features);
        Assert.False(editor.StageFeatureCommand.CanExecute(FeatureKind.Hole));
        var draft = Assert.Single(editor.Features);
        draft.Parameters.Single(p => p.Name == "Diameter").Value = 15;
        editor.ExecuteSelectedFeature(true);
        Assert.Equal(15, Assert.IsType<HoleFeature>(Assert.Single(editor.Model!.Features)).DiameterMm);
        Assert.NotSame(original, editor.Scene);
        draft.Parameters.Single(p => p.Name == "Diameter").Value = 100;
        editor.ExecuteSelectedFeature(true);
        Assert.Equal(15, Assert.IsType<HoleFeature>(Assert.Single(editor.Model!.Features)).DiameterMm);
    }

    [Fact]
    public void Five_axial_copies_preserve_through_depth_and_spacing()
    {
        var editor = new MainViewModel();
        editor.StageFeatureCommand.Execute(FeatureKind.Hole);
        var draft = Assert.Single(editor.Features);
        draft.Parameters.Single(p => p.Name == "AxialPosition").Value = 100;
        draft.Parameters.Single(p => p.Name == "Angle").Value = 270;
        draft.ThroughBody = true;
        editor.ExecuteSelectedFeature(true);
        Assert.True(Assert.IsType<HoleFeature>(Assert.Single(editor.Model!.Features)).ThroughBody);
        editor.CopyCount = "5";
        editor.CopySpacing = "100";
        editor.CopyPatternCommand.Execute(null);
        Assert.Equal(new[] { 100d, 200d, 300d, 400d, 500d, 600d },
            editor.Model!.Features.OfType<HoleFeature>().Select(h => h.AxialPositionMm));
        Assert.All(editor.Model.Features.OfType<HoleFeature>(), hole => Assert.True(hole.ThroughBody));
    }

    [Fact]
    public void Angular_pattern_wraps_and_rejects_repeated_full_turn()
    {
        var editor = new MainViewModel();
        editor.StageFeatureCommand.Execute(FeatureKind.Hole);
        var draft = Assert.Single(editor.Features);
        draft.Parameters.Single(p => p.Name == "Angle").Value = 270;
        editor.ExecuteSelectedFeature(true);
        editor.CopyAround = true;
        editor.CopyCount = "5";
        editor.CopyAngleSpacing = "60";
        editor.CopyPatternCommand.Execute(null);
        Assert.True(editor.Model!.Features.Count == 6, editor.Status);
        Assert.Equal(new[] { 270d, 330d, 30d, 90d, 150d, 210d },
            editor.Model.Features.OfType<HoleFeature>().Select(hole => hole.AngleDeg));
        editor.CopyCount = "6";
        editor.CopyPatternCommand.Execute(null);
        Assert.Equal(6, editor.Model.Features.Count);
        Assert.Contains("Umlauf-Duplikat", editor.Status);
    }
}
