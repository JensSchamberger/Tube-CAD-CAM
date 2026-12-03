using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using TubeCadCam.Host.Wpf;
using TubeCadCam.Infrastructure;
using TubeCadCam.Presentation;

namespace TubeCadCam.Host.Wpf.Tests;

/// <summary>
/// Drives the real MainWindow on an STA thread. Requires Windows (WPF). Fails on any WPF data-binding error,
/// which would otherwise only show up as a silently empty control.
/// </summary>
public sealed class MainWindowSmokeTests
{
    private sealed class BindingErrorListener : TraceListener
    {
        public List<string> Errors { get; } = [];
        public override void Write(string? message) { }
        public override void WriteLine(string? message) { if (!string.IsNullOrWhiteSpace(message)) { lock (Errors) { Errors.Add(message); } } }
    }

    private sealed class NoDialogs : IFileDialogService
    {
        public string? PickFileToOpen() => null;
        public string? PickFileToSave(string suggestedName) => null;
    }

    private static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) { throw new Xunit.Sdk.XunitException(error.ToString()); }
    }

    private static T? Find<T>(DependencyObject root, Func<T, bool>? matches = null) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject c = VisualTreeHelper.GetChild(root, i);
            if (c is T t && (matches is null || matches(t))) { return t; }
            if (Find(c, matches) is { } r) { return r; }
        }

        return null;
    }

    private static void Pump(Window w) => w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);

    [Fact]
    public void H_beam_flange_hit_sets_the_hole_preview_at_the_clicked_position()
    {
        RunSta(() =>
        {
            var editor = new MainViewModel();
            editor.ProfileEditor.Kind = ProfileKind.H;
            var window = new MainWindow { DataContext = editor };
            try
            {
                window.Show();
                var add = Assert.IsType<Button>(window.FindName("StageFeatureButton"));
                add.Command.Execute(add.CommandParameter);
                Pump(window);
                Assert.True(editor.IsPlacingCut);
                var view = Assert.IsType<SceneView>(window.FindName("Scene3D"));
                var viewport = Assert.IsType<Viewport3D>(view.FindName("Viewport"));
                var body = Assert.IsType<ModelVisual3D>(viewport.Children[1]);
                Point screen = body.TransformToAncestor(viewport).Transform(new Point3D(250, -25, 50));
                var place = typeof(SceneView).GetMethod("PlaceCut", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.NotNull(place);
                place.Invoke(view, [screen]);
                Assert.False(editor.IsPlacingCut);
                Assert.Equal(250, editor.SelectedFeaturePreview!.Mesh.Bounds.Center.X, 6);
                Assert.Equal(-25, editor.SelectedFeaturePreview.Mesh.Bounds.Center.Y, 6);
                var execute = Assert.IsType<Button>(window.FindName("ExecuteFeatureButton"));
                execute.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Single(editor.Model!.Features);
                Assert.Empty(editor.Scene!.Failures);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Clicking_a_visible_trennschnitt_updates_the_3d_preview()
    {
        RunSta(() =>
        {
            var profile = new TubeCadCam.Domain.Profiles.RectangularTubeProfile(40, 30, 2);
            var part = new TubeCadCam.Domain.TubePart(Guid.NewGuid(), "Teil", "S235", profile, 100);
            var preview = new NestedBarViewModel(new TubeCadCam.Cad.TubeModel(part, []))
            {
                StockLengthMm = "300",
                SeparationLeadInMm = "5",
            };
            preview.GenerateCommand.Execute(null);
            var window = new NestedBarWindow(preview);
            try
            {
                window.Show();
                var mode = Assert.IsType<ComboBox>(window.FindName("ContourEditMode"));
                mode.SelectedIndex = 1;
                Assert.IsType<TextBox>(window.FindName("LeadOutInput")).Text = "3";
                Pump(window);

                var viewport = Assert.IsType<Viewport3D>(window.FindName("Viewport"));
                var partVisual = Assert.IsType<ModelVisual3D>(viewport.Children[1]);
                var body = Assert.IsType<GeometryModel3D>(partVisual.Content);
                var rim = Assert.Single(preview.EditableContours);
                var camera = Assert.IsType<PerspectiveCamera>(viewport.Camera);
                var target = rim.Edges.Select(edge => edge.Start + (edge.End - edge.Start) * 0.4)
                    .OrderBy(point => (body.Transform.Transform(new Point3D(point.X, point.Y, point.Z)) - camera.Position).LengthSquared)
                    .First();
                var world = body.Transform.Transform(new Point3D(target.X, target.Y, target.Z));
                Point screen = partVisual.TransformToAncestor(viewport).Transform(world);
                var click = typeof(NestedBarWindow).GetMethod("EditContourAt", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.NotNull(click);
                click.Invoke(window, [screen]);

                var edited = Assert.Single(preview.EditableContours);
                var newLead = Assert.IsType<TubeCadCam.Cam.PartMotion>(edited.LeadIn);
                Assert.InRange((newLead.End - target).Length, 0, 0.01);
                var exit = Assert.IsType<TubeCadCam.Cam.PartMotion>(edited.LeadOut);
                Assert.Equal(3, (exit.End - exit.Start).Length, 6);

                mode.SelectedIndex = 4;
                Assert.Equal(4, mode.SelectedIndex);
                Pump(window);
                partVisual = Assert.IsType<ModelVisual3D>(viewport.Children[1]);
                body = Assert.IsType<GeometryModel3D>(partVisual.Content);
                world = body.Transform.Transform(new Point3D(target.X, target.Y, target.Z));
                click.Invoke(window, [partVisual.TransformToAncestor(viewport).Transform(world)]);
                Assert.Equal(30, Assert.Single(preview.Cuts).BevelAngle);
                var span = preview.MotionSegments.First(segment => segment.BevelAngle == 30);
                double preceding = preview.MotionSegments.TakeWhile(segment => !ReferenceEquals(segment, span)).Sum(segment => segment.Direction.Length);
                preview.Progress = (preceding + span.Direction.Length / 2) / preview.MotionSegments.Sum(segment => segment.Direction.Length);
                var lighting = Assert.IsType<Model3DGroup>(Assert.IsType<ModelVisual3D>(viewport.Children[0]).Content);
                var paths = Assert.IsType<Model3DGroup>(lighting.Children[3]);
                var head = Assert.Single(paths.Children.OfType<Model3DGroup>());
                var tilted = head.Transform.Transform(new Vector3D(0, 0, 1));
                Assert.Equal(30, Vector3D.AngleBetween(new Vector3D(0, 0, 1), tilted), 6);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Clicking_contour_numbers_moves_the_cut_to_the_clicked_position()
    {
        RunSta(() =>
        {
            var profile = new TubeCadCam.Domain.Profiles.RoundTubeProfile(60, 3);
            var part = new TubeCadCam.Domain.TubePart(Guid.NewGuid(), "Teil", "S235", profile, 200);
            var model = new TubeCadCam.Cad.TubeModel(part,
                [new TubeCadCam.Cad.HoleFeature(Guid.NewGuid(), 50, 90, 8),
                 new TubeCadCam.Cad.HoleFeature(Guid.NewGuid(), 140, 90, 8)]);
            var preview = new NestedBarViewModel(model) { Quantity = "2" };
            preview.GenerateCommand.Execute(null);
            var window = new NestedBarWindow(preview);
            try
            {
                window.Show();
                window.FocusCutOrder();
                Pump(window);
                var markers = Assert.IsType<Canvas>(window.FindName("CutOrderMarkers"));
                Button[] original = markers.Children.OfType<Button>().ToArray();
                Assert.Equal(Enumerable.Range(1, 6).Cast<object>(), original.Select(button => button.Content));
                Assert.All(original, button => Assert.True(button.IsVisible));
                var before = preview.Cuts.Select(cut => cut.Reference).ToArray();
                Assert.True(preview.Cuts[^1].IsSeparation);
                Assert.Equal(1, preview.Cuts[^1].Reference.PlacementIndex);

                original[^1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(before, preview.Cuts.Select(cut => cut.Reference));
                original[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.Equal(before.TakeLast(1).Concat(before.SkipLast(1)), preview.Cuts.Select(cut => cut.Reference));
                var renumbered = markers.Children.OfType<Button>().ToArray();
                Assert.Equal(Enumerable.Range(1, 6).Cast<object>(), renumbered.Select(button => button.Content));
                Assert.Equal(Canvas.GetLeft(original[^1]), Canvas.GetLeft(renumbered[0]), 6);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Nesting_window_places_parts_and_updates_the_3d_selection_after_axial_edit()
    {
        RunSta(() =>
        {
            var listener = new BindingErrorListener();
            PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
            var editor = new MainViewModel(new JsonModelDocumentStore(),
                new JsonProfileCatalogProvider(null, Path.Combine(Path.GetTempPath(), "tubecadcam-ui-test-user.json")), new NoDialogs());
            var main = new MainWindow { DataContext = editor };
            try
            {
                main.Show();
                Pump(main);
                var menu = (MenuItem)main.FindName("OpenNestingMenu");
                Assert.True(menu.IsEnabled);
                var nestingButton = Assert.IsType<Button>(main.FindName("OpenNestingButton"));
                Assert.True(nestingButton.IsEnabled);
                Assert.Equal("Nesting", nestingButton.Content);
                Assert.NotNull(Find<System.Windows.Shapes.Path>(nestingButton));
                Assert.False(Assert.IsType<Button>(main.FindName("NcOutputButton")).IsEnabled);
                var cutOrderButton = Assert.IsType<Button>(main.FindName("CutOrderToolbarButton"));
                Assert.True(cutOrderButton.IsEnabled);
                var inline = Assert.IsType<ContentControl>(main.FindName("InlinePreparationHost"));
                foreach (string tool in new[] { "InlineLeadTool", "InlineBridgeTool", "InlineBevelTool" })
                {
                    Assert.IsType<Button>(main.FindName(tool)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump(main);
                    Assert.True(inline.IsVisible);
                    Assert.Empty(main.OwnedWindows);
                }
                var approve = main.Dispatcher.InvokeAsync(() =>
                {
                    var preparation = Assert.Single(main.OwnedWindows.OfType<NestedBarWindow>());
                    try
                    {
                        Assert.Equal("Schneidreihenfolge am Bauteil", preparation.Title);
                        Assert.Single(Assert.IsType<NestedBarViewModel>(preparation.DataContext).Placements);
                        Assert.Equal(Visibility.Collapsed, Assert.IsType<GroupBox>(preparation.FindName("StockInputs")).Visibility);
                        Assert.IsType<Button>(preparation.FindName("ContinueButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    catch
                    {
                        preparation.Close();
                        throw;
                    }
                }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                var exerciseDialog = main.Dispatcher.InvokeAsync(() =>
                {
                    var window = Assert.Single(main.OwnedWindows.OfType<NestedBarWindow>());
                    try
                    {
                        ((TextBox)window.FindName("StockLengthInput")).Text = "6000";
                        ((TextBox)window.FindName("QuantityInput")).Text = "2";
                        var generate = (Button)window.FindName("GenerateButton");
                        Assert.True(generate.IsEnabled);
                        generate.Command.Execute(generate.CommandParameter);
                        Pump(window);

                        var list = (ListView)window.FindName("PlacementList");
                        Assert.Equal(2, list.Items.Count);
                        list.SelectedIndex = 1;
                        Pump(window);
                        ((TextBox)window.FindName("OffsetInput")).Text = "4500";
                        var move = (Button)window.FindName("MoveButton");
                        Assert.True(move.IsEnabled);
                        move.Command.Execute(move.CommandParameter);
                        Pump(window);

                        var vm = (NestedBarViewModel)window.DataContext;
                        Assert.Equal(4500, vm.Placements[1].OffsetMm);
                        Assert.Equal(1, list.SelectedIndex);
                        var viewport = (Viewport3D)window.FindName("Viewport");
                        Assert.Equal(4, viewport.Children.Count);
                        var firstPart = (GeometryModel3D)((ModelVisual3D)viewport.Children[1]).Content;
                        var selectedPart = (GeometryModel3D)((ModelVisual3D)viewport.Children[2]).Content;
                        Assert.Equal(4500, selectedPart.Bounds.X);
                        Assert.NotSame(firstPart.Material, selectedPart.Material);

                        var progress = (Slider)window.FindName("PlaybackProgressSlider");
                        var play = (Button)window.FindName("PlaybackPlayButton");
                        var pause = (Button)window.FindName("PlaybackPauseButton");
                        var reset = (Button)window.FindName("PlaybackResetButton");
                        Assert.True(progress.IsEnabled);
                        Assert.True(play.IsEnabled);
                        play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.True(vm.IsPlaying);
                        pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.False(vm.IsPlaying);

                        progress.Value = 0.5;
                        Pump(window);
                        Assert.Equal(0.5, vm.Progress, 6);
                        var tool = Assert.IsType<TubeCadCam.Geometry.Vector3>(vm.ToolPosition);
                        var lightingAndMotion = (Model3DGroup)((ModelVisual3D)viewport.Children[0]).Content;
                        var motionGroup = Assert.IsType<Model3DGroup>(lightingAndMotion.Children[3]);
                        var cutVectors = Assert.IsType<GeometryModel3D>(motionGroup.Children[1]);
                        int originalVectorIndices = ((MeshGeometry3D)cutVectors.Geometry).TriangleIndices.Count;
                        var spacingInput = Assert.IsType<TextBox>(window.FindName("VectorSpacingInput"));
                        var applySpacing = Assert.IsType<Button>(window.FindName("CutOrderButton"));
                        spacingInput.Text = "40";
                        applySpacing.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        var spacedVectors = Assert.IsType<GeometryModel3D>(motionGroup.Children[1]);
                        Assert.True(((MeshGeometry3D)spacedVectors.Geometry).TriangleIndices.Count < originalVectorIndices);
                        var fixture = Assert.IsType<Model3DGroup>(lightingAndMotion.Children[4]);
                        Assert.Equal(7, fixture.Children.Count);
                        Assert.InRange(fixture.Bounds.X, 5900, 6000);
                        var fitFixture = Assert.IsType<Button>(window.FindName("FitFixtureButton"));
                        fitFixture.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.InRange(vm.Camera.Target.X, 5900, 6100);
                        var marker = Assert.IsType<GeometryModel3D>(motionGroup.Children[^1]);
                        var translation = Assert.IsType<TranslateTransform3D>(marker.Transform);
                        var stockRotation = Assert.IsType<RotateTransform3D>(selectedPart.Transform);
                        var rotaryAxis = Assert.IsType<AxisAngleRotation3D>(stockRotation.Rotation);
                        Assert.Same(stockRotation, fixture.Children[4].Transform);
                        var rotatedTool = stockRotation.Transform(new Point3D(tool.X, tool.Y, tool.Z));
                        Assert.Equal(tool.X, translation.OffsetX, 6);
                        Assert.Equal(rotatedTool.Y, translation.OffsetY, 6);
                        Assert.Equal(rotatedTool.Z, translation.OffsetZ, 6);
                        double fullLength = vm.MotionSegments.Sum(segment => segment.Direction.Length);
                        double rapidLength = vm.MotionSegments[0].Direction.Length;
                        progress.Value = (rapidLength + (vm.MotionSegments[1].Direction.Length / 2)) / fullLength;
                        Assert.True(vm.IsCutting);
                        Assert.Equal(5, motionGroup.Children.Count);
                        var head = Assert.IsType<Model3DGroup>(motionGroup.Children[2]);
                        Assert.Equal(8, head.Children.Count);
                        var nozzle = Assert.IsType<GeometryModel3D>(head.Children[0]);
                        var beam = Assert.IsType<GeometryModel3D>(motionGroup.Children[3]);
                        Assert.Equal(3, nozzle.Geometry.Bounds.Z, 6);
                        Assert.Equal(0, beam.Geometry.Bounds.Z, 6);
                        Assert.Equal(nozzle.Geometry.Bounds.Z, beam.Geometry.Bounds.SizeZ, 6);
                        Assert.True(beam.Geometry.Bounds.SizeX < nozzle.Geometry.Bounds.SizeX);
                        Assert.Equal(vm.ToolPosition!.Value.X, head.Transform.Value.OffsetX, 6);
                        Assert.Equal(new Vector3D(0, 0, 1), head.Transform.Transform(new Vector3D(0, 0, 1)));
                        Assert.Equal(0, head.Transform.Value.OffsetY, 6);
                        double headHeight = head.Transform.Value.OffsetZ;
                        Assert.True(headHeight >= vm.Scene!.Stock.Bounds.Max.Z);
                        double firstAngle = rotaryAxis.Angle;
                        progress.Value = (rapidLength + fullLength / 100) / fullLength;
                        Assert.NotEqual(firstAngle, rotaryAxis.Angle);
                        Assert.Equal(headHeight, head.Transform.Value.OffsetZ, 6);
                        Assert.Equal(new Vector3D(0, 0, 1), head.Transform.Transform(new Vector3D(0, 0, 1)));
                        var fitCut = Assert.IsType<Button>(window.FindName("FitCutButton"));
                        fitCut.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Equal(vm.ActiveCutX, vm.Camera.Target.X);
                        progress.Value = 1;
                        Assert.False(vm.IsCutting);
                        Assert.Equal(4, motionGroup.Children.Count);
                        Assert.Equal(2, vm.CompletedCuts);
                        Assert.True(selectedPart.Transform.Value.OffsetZ < 0);
                        var stock = Assert.IsType<ModelVisual3D>(viewport.Children[3]);
                        Assert.Equal(5500, stock.Transform.Transform(((GeometryModel3D)stock.Content).Bounds.Location).X, 6);
                        play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.True(vm.IsPlaying);
                        Assert.Equal(0d, progress.Value);
                        progress.Value = 0.5;
                        reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.False(vm.IsPlaying);
                        Assert.Equal(0d, progress.Value);
                        Assert.Equal(0, vm.CompletedCuts);
                        Assert.Equal(0, selectedPart.Transform.Value.OffsetZ);
                    }
                    finally
                    {
                        window.Close();
                    }
                }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                nestingButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                approve.Task.GetAwaiter().GetResult();
                Assert.False(exerciseDialog.Abort(), "Die Schaltfläche hat den modalen Nesting-Dialog nicht geöffnet.");
                exerciseDialog.Task.GetAwaiter().GetResult();
                var reopen = main.Dispatcher.InvokeAsync(() =>
                {
                    var window = Assert.Single(main.OwnedWindows.OfType<NestedBarWindow>());
                    try
                    {
                        var vm = Assert.IsType<NestedBarViewModel>(window.DataContext);
                        Assert.Equal(2, vm.Placements.Count);
                        Assert.Equal(4500, vm.Placements[1].OffsetMm);
                        Assert.Equal("40", Assert.IsType<TextBox>(window.FindName("VectorSpacingInput")).Text);
                    }
                    finally
                    {
                        window.Close();
                    }
                }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                nestingButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(reopen.Abort(), "Die Schaltfläche hat die Schneidreihenfolge nicht geöffnet.");
                reopen.Task.GetAwaiter().GetResult();
                Assert.Empty(listener.Errors);
            }
            finally
            {
                main.Close();
                PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
            }
        });
    }

    [Fact]
    public void Window_renders_3d_scene_features_and_switches_to_2d_without_binding_errors()
    {
        RunSta(() =>
        {
            var listener = new BindingErrorListener();
            PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
            if (System.Windows.Application.Current is null) { _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; }

            var vm = new MainViewModel(new JsonModelDocumentStore(), new JsonProfileCatalogProvider(null, Path.Combine(Path.GetTempPath(), "tubecadcam-ui-test-user.json")), new NoDialogs());
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 820 };
            window.Show();
            Pump(window);

            var view = (SceneView)window.FindName("Scene3D");
            var section = Assert.IsType<Border>(((Grid)view.Parent).Children[1]);
            Assert.True(view.IsVisible);
            Assert.False(section.IsVisible);
            Assert.NotNull(Find<Viewport3D>(view));
            Assert.Equal(0, view.FeatureVisualCount);
            Assert.Equal(vm.Scene!.Body.TriangleCount, view.BodyTriangleCount);
            int bodyWithoutFeatures = view.BodyTriangleCount;

            var details = Assert.IsType<DockPanel>(window.FindName("DetailPanel"));
            Assert.Equal(Visibility.Collapsed, details.Visibility);
            Assert.IsType<Button>(window.FindName("ProfileDetailsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(window);
            Assert.True(details.IsVisible);
            Assert.True(Assert.IsType<GroupBox>(window.FindName("ProfileDetails")).IsVisible);
            Assert.False(Assert.IsType<GroupBox>(window.FindName("FeatureDetails")).IsVisible);
            Assert.IsType<Button>(window.FindName("CloseDetailsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(Visibility.Collapsed, details.Visibility);

            var add = Assert.IsType<Button>(window.FindName("StageFeatureButton"));
            add.Command.Execute(add.CommandParameter);
            Pump(window);
            Assert.True(Assert.IsType<GroupBox>(window.FindName("FeatureDetails")).IsVisible);
            foreach (string name in new[] { "FeatureKindPicker", "InsertionDepthPicker" })
            {
                var picker = Assert.IsType<ComboBox>(window.FindName(name));
                Assert.NotNull(picker.SelectedItem);
                picker.ApplyTemplate();
                var toggle = Assert.IsType<System.Windows.Controls.Primitives.ToggleButton>(
                    Find<System.Windows.Controls.Primitives.ToggleButton>(picker));
                var peer = new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(toggle);
                var action = Assert.IsAssignableFrom<System.Windows.Automation.Provider.IToggleProvider>(
                    peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Toggle));
                action.Toggle();
                Pump(window);
                var popup = Assert.IsType<System.Windows.Controls.Primitives.Popup>(picker.Template.FindName("PART_Popup", picker));
                Assert.True(popup.IsOpen);
                int previous = picker.SelectedIndex;
                int next = (previous + 1) % picker.Items.Count;
                var item = Assert.IsType<ComboBoxItem>(picker.ItemContainerGenerator.ContainerFromIndex(next));
                item.IsSelected = true;
                Assert.Equal(next, picker.SelectedIndex);
                picker.SelectedIndex = previous;
                picker.IsDropDownOpen = false;
            }
            Assert.Empty(vm.Model!.Features);
            Assert.Equal(1, view.FeatureVisualCount);
            Assert.Equal(bodyWithoutFeatures, view.BodyTriangleCount);
            Assert.False(add.IsEnabled);
            var execute = Assert.IsType<Button>(window.FindName("ExecuteFeatureButton"));
            Pump(window);
            execute.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(vm.Model!.Features);
            Assert.Equal(0, view.FeatureVisualCount);
            Assert.True(add.IsEnabled);
            vm.AddFeature(FeatureKind.Slot);
            Pump(window);
            Assert.Empty(vm.Scene!.Failures);
            Assert.Equal(vm.Scene.Body.TriangleCount, view.BodyTriangleCount);
            Assert.True(view.BodyTriangleCount != bodyWithoutFeatures);   // the openings are part of the displayed body
            Assert.Equal(1, view.FeatureVisualCount);                    // only the selected feature is previewed by default
            Assert.True(execute.IsVisible);
            var previousScene = vm.Scene;
            execute.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.NotSame(previousScene, vm.Scene);
            Assert.Contains("Langloch ausgeführt", vm.Status);
            var input = Assert.IsType<TextBox>(Find<TextBox>((StackPanel)window.FindName("FeatureEditor"), field => field.IsVisible));
            string validText = input.Text;
            input.SetCurrentValue(TextBox.TextProperty, "ungültig");
            Pump(window);
            previousScene = vm.Scene;
            execute.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Same(previousScene, vm.Scene);
            Assert.Contains("Eingabefelder prüfen", vm.Status);
            input.SetCurrentValue(TextBox.TextProperty, validText);
            Pump(window);

            vm.ShowFeaturePreview = true;
            Pump(window);
            Assert.Equal(2, view.FeatureVisualCount);

            vm.AddFeature(FeatureKind.ContourCutout);   // exercises the contour text editor binding
            vm.AddFeature(FeatureKind.EndMiter);        // exercises the end selector binding
            Pump(window);
            Assert.Equal(3, view.FeatureVisualCount);   // miter is part of the body, not a cutter
            vm.ShowFeaturePreview = false;
            Pump(window);
            Assert.Equal(0, view.FeatureVisualCount);   // the miter is selected and has no preview volume

            vm.ToggleViewModeCommand.Execute(null);
            Pump(window);
            Assert.False(view.IsVisible);
            Assert.True(section.IsVisible);
            vm.SetViewCommand.Execute(ViewPreset.Isometric);
            Pump(window);
            Assert.True(view.IsVisible);
            Assert.False(section.IsVisible);

            vm.ProfileEditor.Kind = ProfileKind.I;
            vm.ProfileEditor.Kind = ProfileKind.Custom;
            Pump(window);

            window.Close();
            lock (listener.Errors) { Assert.True(listener.Errors.Count == 0, string.Join(Environment.NewLine, listener.Errors)); }
        });
    }

    [Fact]
    public void Every_profile_kind_with_every_feature_kind_renders_the_view_model_body_without_binding_errors()
    {
        RunSta(() =>
        {
            var listener = new BindingErrorListener();
            PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
            if (System.Windows.Application.Current is null) { _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; }

            var vm = new MainViewModel(new JsonModelDocumentStore(), new JsonProfileCatalogProvider(null, Path.Combine(Path.GetTempPath(), "tubecadcam-ui-test-user2.json")), new NoDialogs());
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 820 };
            window.Show();
            Pump(window);
            var view = (SceneView)window.FindName("Scene3D");

            foreach (ProfileKind pk in new[] { ProfileKind.Round, ProfileKind.Rectangular, ProfileKind.Square, ProfileKind.U, ProfileKind.L, ProfileKind.I, ProfileKind.H })
            {
                vm.ProfileEditor.Kind = pk;
                Pump(window);
                foreach (FeatureKind fk in vm.FeatureKinds)
                {
                    vm.AddFeature(fk);
                    Pump(window);
                    // Whatever the outcome (opening or explicit failure), the view must show exactly the view-model body.
                    Assert.Equal(vm.Scene!.Body.TriangleCount, view.BodyTriangleCount);
                }
            }

            window.Close();
            lock (listener.Errors) { Assert.True(listener.Errors.Count == 0, string.Join(Environment.NewLine, listener.Errors)); }
        });
    }
}
