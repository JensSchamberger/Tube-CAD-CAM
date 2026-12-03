using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using TubeCadCam.Application.Services;
using TubeCadCam.Cam;
using TubeCadCam.Geometry;
using TubeCadCam.Presentation;

namespace TubeCadCam.Host.Wpf;

public partial class NestedBarWindow : Window
{
    private static readonly Material StockMaterial = CreateMaterial(Color.FromArgb(58, 175, 193, 214));
    private static readonly Material PartMaterial = CreateMaterial(Color.FromRgb(70, 170, 205));
    private static readonly Material SelectionMaterial = CreateMaterial(Color.FromRgb(255, 174, 68));
    private static readonly Material RapidMaterial = CreateMotionMaterial(Color.FromRgb(201, 177, 255));
    private static readonly Material CutMaterial = CreateMotionMaterial(Color.FromRgb(188, 243, 115));
    private static readonly Material PlasmaLeadMaterial = CreateMotionMaterial(Color.FromRgb(255, 188, 72));
    private static readonly Material BridgeMaterial = CreateMotionMaterial(Color.FromRgb(57, 214, 240));
    private static readonly Material ToolMaterial = CreateMotionMaterial(Colors.White);
    private static readonly Material LaserBeamMaterial = CreateMotionMaterial(Color.FromRgb(255, 75, 61));
    private const double LaserPreviewStandOffMm = 3;

    private readonly NestedBarViewModel _viewModel;
    private readonly PerspectiveCamera _camera = new() { FieldOfView = OrbitCamera.FieldOfViewDeg };
    private readonly List<GeometryModel3D> _parts = [];
    private readonly Model3DGroup _motionGroup = new();
    private Model3DGroup? _rotaryFixture;
    private readonly DispatcherTimer _playbackTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _playbackClock = new();
    private readonly TranslateTransform3D _toolOffset = new();
    private readonly MatrixTransform3D _laserPose = new();
    private readonly AxisAngleRotation3D _spindle = new(new Vector3D(1, 0, 0), 0);
    private readonly RotateTransform3D _stockRotation;
    private GeometryModel3D? _tool;
    private Model3DGroup? _laserHead;
    private GeometryModel3D? _laserBeam;
    private Vector3 _stockCenter;
    private double _headHeight;
    private double _headGap;
    private bool _canReorderCuts = true;
    private double _cutFocusRadius;
    private ModelVisual3D? _stock;
    private Point _lastPoint;
    private Point _mouseDownPoint;
    private bool _dragged;
    private MouseButton? _mouseButton;
    private Button? _selectedCutMarker;

    public NestedBarWindow(NestedBarViewModel viewModel)
    {
        _viewModel = viewModel;
        _stockRotation = new RotateTransform3D(_spindle);
        InitializeComponent();
        string languageTag = CultureInfo.CurrentCulture.IetfLanguageTag;
        if (!string.IsNullOrEmpty(languageTag))
        {
            Language = XmlLanguage.GetLanguage(languageTag);
        }

        DataContext = viewModel;
        VectorSpacingInput.Text = viewModel.VectorSpacingMm.ToString(CultureInfo.CurrentCulture);
        Viewport.Camera = _camera;
        ContourEditMode.SelectionChanged += OnContourEditModeChanged;
        UpdateContourEditControls();
        _viewModel.PropertyChanged += OnViewModelChanged;
        _viewModel.Camera.Changed += OnCameraChanged;
        _playbackTimer.Tick += OnPlaybackTick;
        RebuildScene();
        RebuildMotion();
        UpdatePlaybackTimer();
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.IsPlaying = false;
        _playbackTimer.Stop();
        _playbackTimer.Tick -= OnPlaybackTick;
        _viewModel.PropertyChanged -= OnViewModelChanged;
        _viewModel.Camera.Changed -= OnCameraChanged;
        base.OnClosed(e);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(NestedBarViewModel.Scene):
                RebuildScene();
                break;
            case nameof(NestedBarViewModel.SelectedIndex):
                UpdateSelection();
                break;
            case nameof(NestedBarViewModel.CompletedCuts):
                UpdateSeparation();
                break;
            case nameof(NestedBarViewModel.MotionSegments):
                RebuildMotion();
                break;
            case nameof(NestedBarViewModel.Cuts):
                RebuildCutMarkers();
                break;
            case nameof(NestedBarViewModel.ToolPosition):
            case nameof(NestedBarViewModel.IsCutting):
                UpdateToolPosition();
                break;
            case nameof(NestedBarViewModel.IsPlaying):
                UpdatePlaybackTimer();
                break;
        }
    }

    private void RebuildScene()
    {
        Viewport.Children.Clear();
        _parts.Clear();
        _stock = null;
        _rotaryFixture = null;
        if (_viewModel.Scene is not { } scene)
        {
            return;
        }

        _rotaryFixture = CreateRotaryFixture(scene.Stock);
        Bounds3 stockBounds = scene.Stock.Bounds;
        _stockRotation.CenterY = stockBounds.Center.Y;
        _stockRotation.CenterZ = stockBounds.Center.Z;
        foreach (Model3D jaw in _rotaryFixture.Children.Skip(4))
            jaw.Transform = _stockRotation;
        Viewport.Children.Add(new ModelVisual3D
        {
            Content = new Model3DGroup
            {
                Children =
                {
                    new AmbientLight(Color.FromRgb(100, 100, 100)),
                    new DirectionalLight(Color.FromRgb(190, 190, 190), new Vector3D(-1, -0.6, -1.2)),
                    new DirectionalLight(Color.FromRgb(70, 70, 70), new Vector3D(1, 1, 0.4)),
                    _motionGroup,
                    _rotaryFixture,
                },
            },
        });

        foreach (NestedBarScenePart part in scene.Parts)
        {
            var model = new GeometryModel3D(MeshConverter.ToGeometry(part.Body), PartMaterial)
            {
                BackMaterial = PartMaterial,
            };
            _parts.Add(model);
            Viewport.Children.Add(new ModelVisual3D { Content = model });
        }

        // Draw translucent stock after the opaque parts.
        _stock = new ModelVisual3D
        {
            Content = new GeometryModel3D(MeshConverter.ToGeometry(scene.Stock), StockMaterial)
            {
                BackMaterial = StockMaterial,
                Transform = _stockRotation,
            },
        };
        UpdateSeparation();
        UpdateSelection();
        ApplyCamera();
        UpdateToolPosition();
    }

    private void RebuildMotion()
    {
        _motionGroup.Children.Clear();
        _tool = null;
        _laserHead = null;
        _laserBeam = null;
        if (_viewModel.Scene is not { } scene || _viewModel.MotionSegments.Count == 0)
            return;

        Bounds3 bounds = scene.Stock.Bounds;
        _stockCenter = bounds.Center;
        _headHeight = _stockCenter.Z + scene.Stock.Positions.Max(point =>
            new Vector2(point.Y - _stockCenter.Y, point.Z - _stockCenter.Z).Length);
        double width = Math.Max(bounds.Max.Y - bounds.Min.Y, bounds.Max.Z - bounds.Min.Z);
        double radius = Math.Clamp(width * 0.015, 0.8, 5);
        double rapidRadius = Math.Clamp((bounds.Max.X - bounds.Min.X) * 0.00028, 0.8, 3.5);
        var rapid = new MeshGeometry3D();
        var cut = new MeshGeometry3D();
        var lead = new MeshGeometry3D();
        var bridges = new MeshGeometry3D();
        double vectorSpacing = Math.Max(_viewModel.VectorSpacingMm, (bounds.Max.X - bounds.Min.X) / 300);
        bool drawContourArrows = CanDrawContourArrows(vectorSpacing);
        VectorSpacingError.Text = drawContourArrows ? "" : "Bitte einen größeren Vektorabstand wählen.";
        double untilArrow = vectorSpacing / 2;
        foreach (NestedBarPreviewMotion segment in _viewModel.MotionSegments)
        {
            if (segment.IsRapid)
            {
                AddArrow(rapid, segment.Start, segment.End, rapidRadius);
                untilArrow = vectorSpacing / 2;
                continue;
            }
            if (segment.Kind is MotionKind.LeadIn or MotionKind.LeadOut)
            {
                AddArrow(lead, segment.Start, segment.End, radius);
                untilArrow = vectorSpacing / 2;
                continue;
            }
            if (segment.Kind == MotionKind.Bridge)
            {
                AddArrow(bridges, segment.Start, segment.End, radius, showTip: false);
                untilArrow = vectorSpacing / 2;
                continue;
            }

            double length = segment.Direction.Length;
            AddArrow(cut, segment.Start, segment.End, radius, showTip: false);
            if (!drawContourArrows || length <= Tolerance.Linear)
                continue;

            Vector3 direction = segment.Direction * (1 / length);
            while (untilArrow < length)
            {
                Vector3 spot = segment.Start + direction * untilArrow;
                double halfSpan = Math.Min(vectorSpacing * 0.42, radius * 7);
                AddArrow(cut, spot - direction * halfSpan, spot + direction * halfSpan, radius * 1.65, showShaft: false);
                untilArrow += vectorSpacing;
            }
            untilArrow -= length;
        }

        if (rapid.TriangleIndices.Count > 0)
            _motionGroup.Children.Add(CreateRotatingPath(rapid, RapidMaterial));
        if (cut.TriangleIndices.Count > 0)
            _motionGroup.Children.Add(CreateRotatingPath(cut, CutMaterial));
        if (lead.TriangleIndices.Count > 0)
            _motionGroup.Children.Add(CreateRotatingPath(lead, PlasmaLeadMaterial));
        if (bridges.TriangleIndices.Count > 0)
            _motionGroup.Children.Add(CreateRotatingPath(bridges, BridgeMaterial));

        double headRadius = Math.Clamp(width * 0.17, 8, 20);
        double gap = LaserPreviewStandOffMm;
        double headEnd = gap + (headRadius * 3.8);
        _cutFocusRadius = Math.Max(30, width / 2 + headEnd);
        _laserHead = CreateLaserHead(gap, headRadius);
        _headGap = gap;
        _laserHead.Transform = _laserPose;
        _laserBeam = CreateMotionModel(CreateAxialMesh([(0, 0.16), (gap, 0.35)]), LaserBeamMaterial);

        double markerRadius = radius * 1.9;
        var marker = new MeshGeometry3D
        {
            Positions =
            [
                new Point3D(markerRadius, 0, 0), new Point3D(-markerRadius, 0, 0),
                new Point3D(0, markerRadius, 0), new Point3D(0, -markerRadius, 0),
                new Point3D(0, 0, markerRadius), new Point3D(0, 0, -markerRadius),
            ],
            TriangleIndices = [0, 2, 4, 2, 1, 4, 1, 3, 4, 3, 0, 4, 2, 0, 5, 1, 2, 5, 3, 1, 5, 0, 3, 5],
        };
        _tool = CreateMotionModel(marker, ToolMaterial);
        _tool.Transform = _toolOffset;
        UpdateToolPosition();
    }

    private GeometryModel3D CreateRotatingPath(MeshGeometry3D mesh, Material material)
    {
        var path = CreateMotionModel(mesh, material);
        path.Transform = _stockRotation;
        return path;
    }

    private static MeshGeometry3D CreateAxialMesh((double Height, double Radius)[] rings)
    {
        const int sides = 16;
        var mesh = new MeshGeometry3D();
        foreach ((double height, double radius) in rings)
        {
            for (int side = 0; side < sides; side++)
            {
                double angle = 2 * Math.PI * side / sides;
                mesh.Positions.Add(new Point3D(radius * Math.Cos(angle), radius * Math.Sin(angle), height));
            }
        }

        for (int ring = 0; ring < rings.Length - 1; ring++)
        {
            for (int side = 0; side < sides; side++)
            {
                int a = ring * sides + side;
                int b = ring * sides + (side + 1) % sides;
                foreach (int index in new[] { a, b, b + sides, a, b + sides, a + sides })
                    mesh.TriangleIndices.Add(index);
            }
        }

        void AddCap(int ring, bool start)
        {
            int center = mesh.Positions.Count;
            mesh.Positions.Add(new Point3D(0, 0, rings[ring].Height));
            for (int side = 0; side < sides; side++)
            {
                int a = ring * sides + side;
                int b = ring * sides + (side + 1) % sides;
                mesh.TriangleIndices.Add(center);
                mesh.TriangleIndices.Add(start ? b : a);
                mesh.TriangleIndices.Add(start ? a : b);
            }
        }
        AddCap(0, true);
        AddCap(rings.Length - 1, false);
        return mesh;
    }

    private static void AddArrow(MeshGeometry3D mesh, Vector3 start, Vector3 end, double radius, bool showTip = true, bool showShaft = true)
    {
        Vector3 displacement = end - start;
        double length = displacement.Length;
        if (length <= Tolerance.Linear)
            return;

        Vector3 axis = displacement * (1 / length);
        Vector3 reference = Math.Abs(axis.Z) < 0.8 ? new(0, 0, 1) : new(0, 1, 0);
        Vector3 side = axis.Cross(reference).Normalized();
        // Two orthogonal planes keep the line and arrowhead legible from either side.
        AddArrowPlane(mesh, start, end, side, axis, length, radius, showTip, showShaft);
        AddArrowPlane(mesh, start, end, axis.Cross(side), axis, length, radius, showTip, showShaft);
    }

    private static void AddArrowPlane(MeshGeometry3D mesh, Vector3 start, Vector3 end, Vector3 side,
        Vector3 axis, double length, double radius, bool showTip, bool showShaft)
    {
        Vector3 edge = side * radius;
        Vector3 tip = start + ((end - start) * 0.72);
        Vector3 baseCenter = tip - (axis * Math.Min(length * 0.32, radius * 7));
        Vector3 wing = side * Math.Min(radius * 3, length * 0.2);
        if (showShaft)
        {
            int first = mesh.Positions.Count;
            foreach (Vector3 vertex in new[] { start - edge, start + edge, end + edge, end - edge })
                mesh.Positions.Add(new Point3D(vertex.X, vertex.Y, vertex.Z));
            foreach (int index in new[] { 0, 1, 2, 0, 2, 3 })
                mesh.TriangleIndices.Add(first + index);
        }
        if (showTip)
        {
            int first = mesh.Positions.Count;
            foreach (Vector3 vertex in new[] { baseCenter - wing, baseCenter + wing, tip })
                mesh.Positions.Add(new Point3D(vertex.X, vertex.Y, vertex.Z));
            for (int i = 0; i < 3; i++)
                mesh.TriangleIndices.Add(first + i);
        }
    }

    private void OnOpenCutOrder(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(VectorSpacingInput.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double spacing) ||
            !double.IsFinite(spacing) || spacing < 1 || !CanDrawContourArrows(spacing))
        {
            VectorSpacingError.Text = "Bitte einen größeren Abstand ab 1 mm wählen.";
        }
        else
        {
            _viewModel.VectorSpacingMm = spacing;
            RebuildMotion();
        }
        FocusCutOrder();
    }

    public void FocusCutOrder()
    {
        if (CutOrderPanel.IsExpanded)
            FitCutOrderPart();
        else
            CutOrderPanel.IsExpanded = true;
    }

    private void OnCutOrderExpanded(object sender, RoutedEventArgs e)
    {
        FitCutOrderPart();
        RebuildCutMarkers();
    }

    private void OnCutOrderCollapsed(object sender, RoutedEventArgs e) => RebuildCutMarkers();

    private void FitCutOrderPart()
    {
        if (_viewModel.Scene is not { Parts.Count: > 0 } scene)
            return;
        _viewModel.IsPlaying = false;
        _viewModel.Camera.SetPreset(ViewPreset.Isometric);
        _viewModel.Camera.Fit(Bounds3.Of(scene.Parts.SelectMany(part => new[] { part.Body.Bounds.Min, part.Body.Bounds.Max })));
    }

    private void FitSelectedPart()
    {
        int index = _viewModel.SelectedIndex;
        if (_viewModel.Scene is not { } scene || index < 0 || index >= scene.Parts.Count)
            return;

        _viewModel.IsPlaying = false;
        _viewModel.Progress = 0;
        _viewModel.Camera.SetPreset(ViewPreset.Isometric);
        _viewModel.Camera.Fit(scene.Parts[index].Body.Bounds);
    }

    private void RebuildCutMarkers()
    {
        _selectedCutMarker = null;
        CutOrderMarkers.Children.Clear();
        if (!CutOrderPanel.IsExpanded)
            return;

        foreach (NestedBarCut cut in _viewModel.Cuts)
        {
            var marker = new Button
            {
                Content = cut.Number,
                Tag = cut,
                Width = 28,
                Height = 26,
                Padding = new Thickness(0),
                FontWeight = FontWeights.Bold,
                Cursor = Cursors.Hand,
                Background = cut.IsSeparation ? Brushes.LightSkyBlue : Brushes.White,
                Foreground = Brushes.Black,
                ToolTip = $"{cut.Number}. {cut.Label} · X {cut.StartX:0.##} mm",
            };
            AutomationProperties.SetName(marker, $"{cut.Number}. {cut.Label}");
            marker.Click += OnCutMarkerClicked;
            CutOrderMarkers.Children.Add(marker);
        }

        UpdateCutOrderHint();
        PositionCutMarkers();
    }

    private void OnCutMarkerClicked(object sender, RoutedEventArgs e)
    {
        var target = (Button)sender;
        int to = ((NestedBarCut)target.Tag).Number - 1;
        if (!_canReorderCuts)
        {
            CutOrderList.SelectedIndex = to;
            return;
        }
        if (_selectedCutMarker is null)
        {
            _selectedCutMarker = target;
            target.Background = Brushes.Orange;
            CutOrderList.SelectedIndex = to;
        }
        else
        {
            var selected = (NestedBarCut)_selectedCutMarker.Tag;
            int from = selected.Number - 1;
            _selectedCutMarker.Background = selected.IsSeparation ? Brushes.LightSkyBlue : Brushes.White;
            _selectedCutMarker = null;
            _viewModel.ReorderCut(from, to);
            CutOrderList.SelectedIndex = to;
        }

        UpdateCutOrderHint();
    }

    private void UpdateCutOrderHint()
    {
        CutOrderHint.Text = _selectedCutMarker is { } selected
            ? $"Kontur {selected.Content} ausgewählt. Jetzt die Nummer der Zielposition anklicken."
            : CutOrderMarkers.Children.Count == 0
                ? "Die Belegung enthält keine Schnitte."
                : _canReorderCuts
                    ? "Schnittnummer anklicken, dann die Nummer der Zielposition. Trennschnitte sind blau."
                    : "Die Schneidreihenfolge wurde am Bauteil festgelegt. Trennschnitte sind blau.";
    }

    private void OnCutOrderMarkersResized(object sender, SizeChangedEventArgs e) => PositionCutMarkers();

    private void PositionCutMarkers()
    {
        if (CutOrderMarkers.Children.Count == 0)
            return;

        foreach (Button marker in CutOrderMarkers.Children.OfType<Button>())
        {
            var cut = (NestedBarCut)marker.Tag;
            int index = cut.Reference.PlacementIndex;
            if (index >= _parts.Count || EditMode != ContourMode.Off || _viewModel.IsPlaying ||
                !TryProject(index, cut.Start, out Point point, out _))
            {
                marker.Visibility = Visibility.Collapsed;
                continue;
            }

            marker.Visibility = Visibility.Visible;
            Canvas.SetLeft(marker, point.X - marker.Width / 2);
            Canvas.SetTop(marker, point.Y - marker.Height / 2);
        }
    }

    internal enum ContourMode { Off, Separation, Bridge, RemoveBridges, Bevel }

    internal void ConfigurePreparation(ContourMode mode, bool cutOrder, string title)
    {
        Title = title;
        PreparationTitle.Text = title;
        StockInputs.Visibility = Visibility.Collapsed;
        PlacementPanel.Visibility = Visibility.Collapsed;
        PreparationPanel.Visibility = Visibility.Visible;
        PreparationLeadInputs.Visibility = mode == ContourMode.Separation ? Visibility.Visible : Visibility.Collapsed;
        ContourTools.Visibility = cutOrder ? Visibility.Collapsed : Visibility.Visible;
        ContinueButton.Visibility = cutOrder ? Visibility.Visible : Visibility.Collapsed;
        ContourEditMode.SelectedIndex = (int)mode;
        ShowStock.IsChecked = false;
        if (cutOrder)
            Loaded += (_, _) => FocusCutOrder();
    }

    internal FrameworkElement CreateInlinePreparation(ContourMode mode, string title, Action close)
    {
        ConfigurePreparation(mode, false, title);
        DialogFooter.Visibility = Visibility.Collapsed;
        PreviewViewTools.Visibility = Visibility.Collapsed;
        InlineStatus.Visibility = Visibility.Visible;
        InlineCloseButton.Visibility = Visibility.Visible;
        InlineCloseButton.Click += (_, _) => close();
        if (ContourTools.Parent is Panel panel)
            panel.Children.Remove(ContourTools);
        PreparationToolsHost.Content = ContourTools;
        PreviewContent.Margin = new Thickness(0);
        PreviewContent.DataContext = _viewModel;
        Content = null;
        return PreviewContent;
    }

    internal void LockCutOrder()
    {
        _canReorderCuts = false;
        CutOrderActions.Visibility = Visibility.Collapsed;
        UpdateCutOrderHint();
    }

    private void OnApplyPreparationLead(object sender, RoutedEventArgs e)
    {
        if (_viewModel.CapturePreparation() is not null && MessageBox.Show(this,
            "Die neue Anschnittlänge baut die Einzelteilvorschau neu auf. Bisherige Konturänderungen gehen verloren.",
            "Anschnittlänge ändern", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK)
            return;
        _viewModel.GenerateCommand.Execute(null);
    }

    private void OnContinueToNesting(object sender, RoutedEventArgs e)
    {
        if (_viewModel.HasMotion)
            DialogResult = true;
    }

    private ContourMode EditMode => (ContourMode)ContourEditMode.SelectedIndex;

    private void OnContourEditModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (EditMode != ContourMode.Off)
            FitSelectedPart();
        UpdateContourEditControls();
        PositionCutMarkers();
    }

    private void UpdateContourEditControls()
    {
        LeadOutInput.IsEnabled = EditMode == ContourMode.Separation;
        BridgeWidthInput.IsEnabled = EditMode == ContourMode.Bridge;
        BevelAngleInput.IsEnabled = EditMode == ContourMode.Bevel;
        ContourEditHint.Text = EditMode switch
        {
            ContourMode.Separation => "Trennkontur mit Plasma-Anschnitt anklicken. 0 mm Ausfahrt entfernt den Ausfahrweg.",
            ContourMode.Bridge => "Innenkontur an der gewünschten Stegposition anklicken.",
            ContourMode.RemoveBridges => "Innenkontur anklicken, um alle Stege dieser Kontur zu entfernen.",
            ContourMode.Bevel => "Winkel eingeben und Kontur anklicken. Das Vorzeichen wählt die Neigungsseite. 0° entfernt die Fase.",
            _ => "",
        };
    }

    private bool TryProject(int partIndex, Vector3 point, out Point projected, out double depth)
    {
        projected = default;
        Point3D world = _parts[partIndex].Transform.Transform(new Point3D(point.X, point.Y, point.Z));
        Vector3D relative = world - _camera.Position;
        depth = Vector3D.DotProduct(relative, _camera.LookDirection);
        double width = Viewport.ActualWidth;
        double height = Viewport.ActualHeight;
        if (width <= 0 || height <= 0 || depth < _camera.NearPlaneDistance || depth > _camera.FarPlaneDistance)
            return false;

        double scale = width / (2 * Math.Tan(_camera.FieldOfView * Math.PI / 360) * depth);
        Vector3D right = Vector3D.CrossProduct(_camera.LookDirection, _camera.UpDirection);
        projected = new(width / 2 + scale * Vector3D.DotProduct(relative, right),
            height / 2 - scale * Vector3D.DotProduct(relative, _camera.UpDirection));
        return true;
    }

    private void EditContourAt(Point click)
    {
        int part = _viewModel.SelectedIndex;
        if (EditMode == ContourMode.Off || _viewModel.IsPlaying || part < 0 || part >= _parts.Count ||
            _viewModel.IsPlacementSeparated(part))
            return;

        (NestedBarContour Contour, int Edge, double Fraction)? hit = null;
        double nearest = 11;
        double nearestDepth = double.PositiveInfinity;
        foreach (var contour in _viewModel.EditableContours)
        {
            if (EditMode == ContourMode.Separation ? !contour.IsSeparation || contour.LeadIn is null :
                EditMode != ContourMode.Bevel && contour.IsSeparation)
                continue;
            for (int i = 0; i < contour.Edges.Count; i++)
            {
                PartMotion edge = contour.Edges[i];
                if (!TryProject(part, edge.Start, out Point start, out double startDepth) ||
                    !TryProject(part, edge.End, out Point end, out double endDepth))
                    continue;
                Vector projected = end - start;
                if (projected.LengthSquared <= 0.0001)
                    continue;
                double f = Math.Clamp(Vector.Multiply(click - start, projected) / projected.LengthSquared, 0, 1);
                double distance = (click - (start + projected * f)).Length;
                double fraction = f * startDepth / ((1 - f) * endDepth + f * startDepth);
                double depth = startDepth + (endDepth - startDepth) * fraction;
                if (distance > 10 || (Math.Abs(distance - nearest) <= 1 ? depth >= nearestDepth : distance >= nearest))
                    continue;
                hit = (contour, i, fraction);
                nearest = distance;
                nearestDepth = depth;
            }
        }

        if (hit is not { } target)
        {
            ContourEditHint.Text = EditMode == ContourMode.Separation
                ? "Keine Trennkontur getroffen. Plasma-Anschnitt aktivieren und auf die Trennkontur klicken."
                : "Keine passende Kontur getroffen. Näher heranzoomen und auf die Konturlinie klicken.";
            return;
        }

        if (EditMode == ContourMode.RemoveBridges)
            _viewModel.RemoveBridges(target.Contour.StartIndex);
        else
        {
            TextBox input = EditMode switch
            {
                ContourMode.Separation => LeadOutInput,
                ContourMode.Bevel => BevelAngleInput,
                _ => BridgeWidthInput,
            };
            if (!double.TryParse(input.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double mm) || !double.IsFinite(mm))
            {
                ContourEditHint.Text = EditMode == ContourMode.Bevel
                    ? "Bitte einen gültigen Winkel in Grad eingeben."
                    : "Bitte eine gültige Länge in Millimetern eingeben.";
                return;
            }
            if (EditMode == ContourMode.Separation)
                _viewModel.SetSeparationEntry(target.Contour.StartIndex, target.Edge, target.Fraction, mm);
            else if (EditMode == ContourMode.Bevel)
                _viewModel.SetBevel(target.Contour.StartIndex, mm);
            else
                _viewModel.SetBridge(target.Contour.StartIndex, target.Edge, target.Fraction, mm);
        }
        UpdateContourEditControls();
    }

    private void OnMoveEarlier(object sender, RoutedEventArgs e) => MoveInteriorCut(-1);
    private void OnMoveLater(object sender, RoutedEventArgs e) => MoveInteriorCut(1);

    private void MoveInteriorCut(int direction)
    {
        int from = CutOrderList.SelectedIndex;
        int to = from + direction;
        if (from < 0 || to < 0 || to >= _viewModel.Cuts.Count)
            return;

        _viewModel.ReorderCut(from, to);
        CutOrderList.SelectedIndex = to;
    }

    private bool CanDrawContourArrows(double spacing) =>
        _viewModel.MotionSegments.Where(segment => !segment.IsRapid).Sum(segment => segment.Direction.Length) / spacing <= 100_000;

    private void UpdateToolPosition()
    {
        if (_tool is null || _laserHead is null || _laserBeam is null)
            return;
        if (_viewModel.ToolPosition is not { } position)
        {
            _motionGroup.Children.Remove(_tool);
            _motionGroup.Children.Remove(_laserHead);
            _motionGroup.Children.Remove(_laserBeam);
            return;
        }

        _spindle.Angle = _viewModel.ToolRotationAngle;
        Point3D contact = _stockRotation.Transform(new Point3D(position.X, position.Y, position.Z));
        var pose = Matrix3D.Identity;
        if (_viewModel.IsCutting && _viewModel.ActiveMotion is { BevelAngle: not 0 } motion)
        {
            Vector3 direction = motion.Direction;
            Vector3D axis = _stockRotation.Transform(new Vector3D(direction.X, direction.Y, direction.Z));
            axis.Z = 0;
            if (axis.LengthSquared > 1e-12)
                pose.Rotate(new Quaternion(axis, motion.BevelAngle));
        }
        pose.Translate(new Vector3D(contact.X, _stockCenter.Y, _headHeight));
        _laserPose.Matrix = pose;
        Point3D nozzle = pose.Transform(new Point3D(0, 0, _headGap));
        Vector3D beam = nozzle - contact;
        var beamPose = Matrix3D.Identity;
        beamPose.Scale(new Vector3D(1, 1, beam.Length / _headGap));
        var vertical = new Vector3D(0, 0, 1);
        var beamAxis = Vector3D.CrossProduct(vertical, beam);
        if (beamAxis.LengthSquared > 1e-12)
            beamPose.Rotate(new Quaternion(beamAxis, Vector3D.AngleBetween(vertical, beam)));
        beamPose.Translate(new Vector3D(contact.X, contact.Y, contact.Z));
        _laserBeam.Transform = new MatrixTransform3D(beamPose);
        _toolOffset.OffsetX = contact.X;
        _toolOffset.OffsetY = contact.Y;
        _toolOffset.OffsetZ = contact.Z;
        if (!_motionGroup.Children.Contains(_laserHead))
            _motionGroup.Children.Add(_laserHead);
        if (!_viewModel.IsCutting)
            _motionGroup.Children.Remove(_laserBeam);
        else if (!_motionGroup.Children.Contains(_laserBeam))
        {
            int toolIndex = _motionGroup.Children.IndexOf(_tool);
            _motionGroup.Children.Insert(toolIndex < 0 ? _motionGroup.Children.Count : toolIndex, _laserBeam);
        }
        if (!_motionGroup.Children.Contains(_tool))
            _motionGroup.Children.Add(_tool);
        PositionCutMarkers();
    }

    private void OnFitCut(object sender, RoutedEventArgs e)
    {
        if (_viewModel.ActiveCutX is not { } x)
            return;

        Vector3 center = _stockCenter with { X = x };
        Vector3 extent = new(_cutFocusRadius * 0.65, _cutFocusRadius, _cutFocusRadius);
        _viewModel.Camera.SetPreset(ViewPreset.Isometric);
        _viewModel.Camera.Fit(new Bounds3(center - extent, center + extent));
    }

    private void OnFitFixture(object sender, RoutedEventArgs e)
    {
        if (_rotaryFixture is not { } fixture)
            return;

        Rect3D bounds = fixture.Bounds;
        _viewModel.Camera.SetPreset(ViewPreset.Isometric);
        _viewModel.Camera.Fit(new Bounds3(new(bounds.X, bounds.Y, bounds.Z),
            new(bounds.X + bounds.SizeX, bounds.Y + bounds.SizeY, bounds.Z + bounds.SizeZ)));
    }

    private void OnPlaybackPlay(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Progress == 1)
            _viewModel.Progress = 0;

        _viewModel.IsPlaying = true;
    }

    private void OnPlaybackPause(object sender, RoutedEventArgs e) => _viewModel.IsPlaying = false;

    private void OnPlaybackReset(object sender, RoutedEventArgs e)
    {
        _viewModel.IsPlaying = false;
        _viewModel.Progress = 0;
    }

    private void UpdatePlaybackTimer()
    {
        if (_viewModel.IsPlaying)
        {
            _playbackClock.Restart();
            _playbackTimer.Start();
        }
        else
        {
            _playbackTimer.Stop();
            _playbackClock.Reset();
        }
        PositionCutMarkers();
    }

    private void OnPlaybackTick(object? sender, EventArgs e)
    {
        double elapsed = _playbackClock.Elapsed.TotalSeconds;
        _playbackClock.Restart();
        _viewModel.AdvancePlayback(elapsed);
    }

    private void UpdateSelection()
    {
        for (int i = 0; i < _parts.Count; i++)
        {
            Material material = i == _viewModel.SelectedIndex ? SelectionMaterial : PartMaterial;
            _parts[i].Material = material;
            _parts[i].BackMaterial = material;
        }
    }

    private void UpdateSeparation()
    {
        if (_viewModel.Scene is not { } scene || _stock is null)
            return;

        Bounds3 bounds = scene.Stock.Bounds;
        double separationOffset = Math.Max(8, (bounds.Max.Z - bounds.Min.Z) * 1.15);
        for (int i = 0; i < _parts.Count; i++)
        {
            _parts[i].Transform = _viewModel.IsPlacementSeparated(i)
                ? new TranslateTransform3D(0, 0, -separationOffset)
                : _stockRotation;
        }

        double length = bounds.Max.X - bounds.Min.X;
        double remaining = Math.Max(0, bounds.Max.X - (_viewModel.LastCompletedCutX ?? bounds.Min.X));
        _stock.Transform = new ScaleTransform3D(length > 0 ? remaining / length : 1, 1, 1, bounds.Max.X, 0, 0);
        UpdateStockVisibility();
    }

    private void OnStockVisibilityChanged(object sender, RoutedEventArgs e) => UpdateStockVisibility();

    private void UpdateStockVisibility()
    {
        if (_stock is null)
        {
            return;
        }

        Viewport.Children.Remove(_stock);
        if (ShowStock.IsChecked == true &&
            (_viewModel.LastCompletedCutX is not { } lastCut || lastCut < _viewModel.Scene!.Stock.Bounds.Max.X - 1e-6))
        {
            Viewport.Children.Add(_stock);
        }
    }

    private void OnCameraChanged(object? sender, EventArgs e) => ApplyCamera();

    private void ApplyCamera()
    {
        OrbitCamera camera = _viewModel.Camera;
        Vector3 position = camera.Position;
        Vector3 direction = camera.LookDirection;
        Vector3 up = camera.UpDirection;
        double radius = _viewModel.Scene?.Bounds.Radius ?? 100;
        _camera.Position = new Point3D(position.X, position.Y, position.Z);
        _camera.LookDirection = new Vector3D(direction.X, direction.Y, direction.Z);
        _camera.UpDirection = new Vector3D(up.X, up.Y, up.Z);
        _camera.NearPlaneDistance = Math.Max(camera.Distance * 0.01, 0.1);
        _camera.FarPlaneDistance = (camera.Distance + (radius * 4)) * 4;
        PositionCutMarkers();
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_mouseButton is null
            && e.ChangedButton is MouseButton.Left or MouseButton.Right or MouseButton.Middle
            && Surface.CaptureMouse())
        {
            _mouseButton = e.ChangedButton;
            _lastPoint = _mouseDownPoint = e.GetPosition(Surface);
            _dragged = false;
            e.Handled = true;
        }
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_mouseButton is null)
        {
            return;
        }

        Point current = e.GetPosition(Surface);
        if (_mouseButton == MouseButton.Left && EditMode != ContourMode.Off && !_dragged)
        {
            Vector displacement = current - _mouseDownPoint;
            if (Math.Abs(displacement.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(displacement.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            _dragged = true;
        }
        Vector delta = current - _lastPoint;
        _lastPoint = current;
        if (_mouseButton == MouseButton.Left)
        {
            _viewModel.Camera.Orbit(delta.X, delta.Y);
        }
        else
        {
            _viewModel.Camera.Pan(delta.X, delta.Y, Surface.ActualHeight);
        }
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_mouseButton == e.ChangedButton)
        {
            bool edit = e.ChangedButton == MouseButton.Left && !_dragged && EditMode != ContourMode.Off;
            Surface.ReleaseMouseCapture();
            if (edit)
                EditContourAt(e.GetPosition(Surface));
            e.Handled = true;
        }
    }

    private void OnLostMouseCapture(object sender, MouseEventArgs e) => _mouseButton = null;

    private void OnMouseWheel(object sender, MouseWheelEventArgs e) => _viewModel.Camera.Zoom(e.Delta);

    private static Material CreateMaterial(Color color)
    {
        var material = new DiffuseMaterial(new SolidColorBrush(color));
        material.Freeze();
        return material;
    }

    private static Material CreateMotionMaterial(Color color)
    {
        var material = new MaterialGroup
        {
            Children =
            {
                new DiffuseMaterial(Brushes.Black),
                new EmissiveMaterial(new SolidColorBrush(color)),
            },
        };
        material.Freeze();
        return material;
    }

    private static GeometryModel3D CreateMotionModel(MeshGeometry3D mesh, Material material)
    {
        mesh.Freeze();
        return new GeometryModel3D(mesh, material) { BackMaterial = material };
    }
}
