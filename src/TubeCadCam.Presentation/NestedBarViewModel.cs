using System.Globalization;
using System.Windows.Input;
using TubeCadCam.Application.Services;
using TubeCadCam.Cad;
using TubeCadCam.Geometry;
using TubeCadCam.Domain.Common;

namespace TubeCadCam.Presentation;

public sealed class NestedBarViewModel : ViewModelBase
{
    private const int MaximumQuantity = 1000;
    private const double CutSpeedMmPerSecond = 160;
    private const double RapidSpeedMmPerSecond = 650;
    private const double RotationDegreesPerSecond = 30;
    private readonly NestedBarPreview? _preview;
    private readonly OrderPoolBar? _poolBar;
    private readonly NestedBarScene? _initialPoolScene;
    private readonly RelayCommand _move;
    private readonly RelayCommand _fit;
    private NestedBarPreviewSettings? _settings;
    private NestedBarScene? _scene;
    private NestedBarScene? _generatedScene;
    private NestedBarBatch? _batch;
    private readonly Dictionary<int, NestedBarScene> _barScenes = [];
    private int _selectedBarIndex = -1;
    private IReadOnlyList<NestedBarPreviewPlacement> _placements = [];
    private int _selectedIndex = -1;
    private int _unplaced;
    private string _stockLengthMm;
    private string _quantity = "1";
    private string _kerfMm = "0";
    private string _startTrimMm = "0";
    private string _endTrimMm = "0";
    private string _separationLeadInMm = "0";
    private string _offsetMm = "";
    private string _status = "";
    private IReadOnlyList<NestedBarPreviewMotion> _motionSegments = [];
    private double[] _segmentEnds = [];
    private double[] _segmentTimes = [];
    private double[] _placementCutEnds = [];
    private double[] _placementCutPositions = [];
    private int[] _cutOrder = [];
    private double[] _orderedCutEnds = [];
    private Vector3? _toolPosition;
    private bool _isCutting;
    private double? _activeCutX;
    private int _completedCuts;
    private double _progress;
    private double _playbackSpeed = 1;
    private Vector3 _previewStockCenter;
    private bool _isPlaying;

    public NestedBarViewModel(TubeModel model)
        : this(new NestedBarPreview(model), Math.Max(6000, Math.Ceiling((model.Part.LengthMm + 1) / 1000) * 1000))
    {
    }

    public NestedBarViewModel(OrderPoolBar bar, NestedBarScene scene) : this(null, bar.LengthMm)
    {
        _poolBar = bar;
        _initialPoolScene = scene;
        Publish(scene, 0);
        Fit();
        Status = $"Vorschau für Rohstange {bar.Number} · {bar.Material}";
    }

    private NestedBarViewModel(NestedBarPreview? preview, double defaultLength)
    {
        _preview = preview;
        _stockLengthMm = defaultLength.ToString(CultureInfo.CurrentCulture);
        GenerateCommand = new RelayCommand(_ => Generate(), _ => _preview is not null);
        _move = new RelayCommand(_ => Move(), _ => _preview is not null && SelectedIndex >= 0);
        _fit = new RelayCommand(_ => Fit(), _ => Scene is not null);
    }

    public bool CanEditPlacement => _poolBar is null;
    public PreparedPartCuts? PartPreparation { get; set; }
    public double AppliedSeparationLeadInMm => _settings?.SeparationLeadInMm ?? 0;
    public PreparedPartCuts? CapturePreparation() => _generatedScene is { } original && Scene is { } edited &&
        original.Plan.Parts.Count == 1 && edited.Plan.Parts.Count == 1 && !ReferenceEquals(original, edited)
        ? new(original, edited) : null;
    internal bool HasManualEdits => _poolBar is not null && !ReferenceEquals(_initialPoolScene, Scene);

    public string StockLengthMm { get => _stockLengthMm; set => Set(ref _stockLengthMm, value); }
    public string Quantity { get => _quantity; set => Set(ref _quantity, value); }
    public string KerfMm { get => _kerfMm; set => Set(ref _kerfMm, value); }
    public string StartTrimMm { get => _startTrimMm; set => Set(ref _startTrimMm, value); }
    public string EndTrimMm { get => _endTrimMm; set => Set(ref _endTrimMm, value); }
    public string SeparationLeadInMm { get => _separationLeadInMm; set => Set(ref _separationLeadInMm, value); }
    public string OffsetMm { get => _offsetMm; set => Set(ref _offsetMm, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public NestedBarScene? Scene => _scene;
    public IReadOnlyList<NestedBarPreviewPlacement> Placements => _placements;
    public double? RemnantMm => Scene is null ? null : NestedBarPreview.GetRemnant(Scene);
    public OrbitCamera Camera { get; } = new();
    public ICommand GenerateCommand { get; }
    public ICommand MoveCommand => _move;
    public ICommand FitCommand => _fit;

    public IReadOnlyList<NestedBarPreviewMotion> MotionSegments => _motionSegments;
    public bool HasMotion => MotionSegments.Count > 0;
    public IReadOnlyList<string> BarChoices { get; private set; } = [];
    public bool HasMultipleBars => BarChoices.Count > 1;
    public int SelectedBarIndex
    {
        get => _selectedBarIndex;
        set
        {
            if (value == _selectedBarIndex || value < 0 || _batch is not { } batch ||
                value >= batch.PartCounts.Count || _preview is null || _settings is null)
                return;
            if (!_barScenes.TryGetValue(value, out var scene))
            {
                var result = BuildPlannedBar(batch, value, _settings);
                if (!result.IsSuccess)
                {
                    Status = result.Issues[0].Message;
                    OnPropertyChanged(nameof(SelectedBarIndex));
                    return;
                }
                scene = result.Value;
            }
            _selectedBarIndex = value;
            OnPropertyChanged(nameof(SelectedBarIndex));
            Publish(scene, 0);
            Fit();
            ReportPlacement($"Rohstange {value + 1} von {batch.PartCounts.Count}.");
        }
    }
    public double VectorSpacingMm { get; set; } = 10;
    public double PlaybackSpeed
    {
        get => _playbackSpeed;
        set
        {
            if (double.IsFinite(value))
                Set(ref _playbackSpeed, Math.Clamp(value, 0.25, 1));
        }
    }
    public double ToolRotationAngle { get; private set; }
    public NestedBarPreviewMotion? ActiveMotion { get; private set; }
    public IReadOnlyList<NestedBarInteriorCut> InteriorCuts =>
        Scene is { } scene ? NestedBarPreview.GetInteriorCuts(scene, SelectedIndex) : [];
    public IReadOnlyList<NestedBarCut> Cuts { get; private set; } = [];

    public void SetBevel(int contourStart, double angle)
    {
        if (Scene is not { } scene)
            return;
        var contours = EditableContours;
        for (int i = 0; i < contours.Count; i++)
        {
            if (contours[i].StartIndex != contourStart)
                continue;
            ApplyContourEdit(NestedBarPreview.SetBevel(scene, new(SelectedIndex, i), angle),
                angle == 0 ? "Fase entfernt." : $"Fase mit {angle:0.##}° übernommen.");
            return;
        }
    }

    public void ReorderCut(int from, int to)
    {
        if (Scene is not { } scene)
            return;
        NestedBarScene reordered = NestedBarPreview.ReorderCut(scene, from, to);
        if (!ReferenceEquals(reordered, scene))
            Publish(reordered, SelectedIndex);
    }

    public IReadOnlyList<NestedBarContour> EditableContours =>
        Scene is { } scene ? NestedBarContourEditor.GetContours(scene, SelectedIndex) : [];

    public void SetSeparationEntry(int contourStart, int edge, double fraction, double leadOutMm)
    {
        if (Scene is { } scene)
            ApplyContourEdit(NestedBarContourEditor.SetSeparationEntry(scene, SelectedIndex, contourStart, edge, fraction, leadOutMm),
                "Einstichpunkt und Ausfahrt übernommen.");
    }

    public void SetBridge(int contourStart, int edge, double fraction, double widthMm)
    {
        if (Scene is { } scene)
            ApplyContourEdit(NestedBarContourEditor.SetBridge(scene, SelectedIndex, contourStart, edge, fraction, widthMm),
                "Steg übernommen.");
    }

    public void RemoveBridges(int contourStart)
    {
        if (Scene is { } scene)
            ApplyContourEdit(NestedBarContourEditor.RemoveBridges(scene, SelectedIndex, contourStart), "Stege dieser Kontur entfernt.");
    }

    private void ApplyContourEdit(TubeCadCam.Domain.Common.Result<NestedBarScene> result, string success)
    {
        if (result.IsSuccess)
            Publish(result.Value, SelectedIndex);
        Status = result.IsSuccess ? success : result.Issues[0].Message;
    }

    public void ReorderInteriorCut(int from, int to)
    {
        if (Scene is not { } scene)
            return;
        NestedBarScene reordered = NestedBarPreview.ReorderInteriorCut(scene, SelectedIndex, from, to);
        if (!ReferenceEquals(reordered, scene))
            Publish(reordered, SelectedIndex);
    }
    public Vector3? ToolPosition { get => _toolPosition; private set => Set(ref _toolPosition, value); }
    public bool IsCutting { get => _isCutting; private set => Set(ref _isCutting, value); }
    public double? ActiveCutX { get => _activeCutX; private set => Set(ref _activeCutX, value); }
    public int CompletedCuts => _completedCuts;
    public double? LastCompletedCutX => CompletedCuts == 0 ? null :
        Scene?.Plan.CutSequence is null ? _placementCutPositions[_cutOrder[CompletedCuts - 1]] :
        Enumerable.Range(0, Placements.Count).OrderBy(i => Placements[i].OffsetMm)
            .TakeWhile(IsPlacementSeparated).Select(i => (double?)_placementCutPositions[i]).LastOrDefault();

    public bool IsPlacementSeparated(int index) =>
        index >= 0 && index < _placementCutEnds.Length && CompletedCuts > 0 &&
        _placementCutEnds[index] <= _orderedCutEnds[CompletedCuts - 1];

    public double Progress
    {
        get => _progress;
        set
        {
            if (!double.IsFinite(value))
                return;

            double progress = HasMotion ? Math.Clamp(value, 0, 1) : 0;
            if (Set(ref _progress, progress))
                UpdateToolPosition();
            if (progress == 1)
                IsPlaying = false;
        }
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        set => Set(ref _isPlaying, value && HasMotion && Progress < 1);
    }

    public void AdvancePlayback(double elapsedSeconds)
    {
        if (!IsPlaying || !double.IsFinite(elapsedSeconds) || elapsedSeconds <= 0)
            return;

        double distance = Progress * _segmentEnds[^1];
        int index = FindSegment(_segmentEnds, distance);
        double startDistance = PreviousEnd(_segmentEnds, index);
        double startTime = PreviousEnd(_segmentTimes, index);
        double length = _segmentEnds[index] - startDistance;
        double time = startTime + (length > 0 ? (distance - startDistance) / length * (_segmentTimes[index] - startTime) : 0);
        time += elapsedSeconds * PlaybackSpeed;
        if (time >= _segmentTimes[^1])
        {
            Progress = 1;
            return;
        }

        index = FindSegment(_segmentTimes, time);
        startTime = PreviousEnd(_segmentTimes, index);
        startDistance = PreviousEnd(_segmentEnds, index);
        distance = startDistance + (time - startTime) / (_segmentTimes[index] - startTime) * (_segmentEnds[index] - startDistance);
        Progress = distance / _segmentEnds[^1];
    }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            int index = value >= 0 && value < Placements.Count ? value : -1;
            if (Set(ref _selectedIndex, index))
            {
                UpdateOffset();
                _move.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(InteriorCuts));
            }
        }
    }

    private void Generate()
    {
        if (_preview is null)
            return;

        if (!TryReadMm(StockLengthMm, out double length) || length <= 0 ||
            !TryReadMm(KerfMm, out double kerf) || !TryReadMm(StartTrimMm, out double start) ||
            !TryReadMm(EndTrimMm, out double end) || end >= length - start ||
            !TryReadMm(SeparationLeadInMm, out double leadIn) ||
            !int.TryParse(Quantity, NumberStyles.Integer, CultureInfo.CurrentCulture, out int quantity) ||
            quantity is < 1 or > MaximumQuantity)
        {
            Status = $"Bitte gültige Millimeterwerte, Rohstangenlänge größer als beide Beschnitte zusammen und eine Stückzahl von 1 bis {MaximumQuantity} eingeben.";
            return;
        }

        var settings = new NestedBarPreviewSettings(kerf, start, end, leadIn);
        var plan = _preview.PlanBars(length, quantity, settings, stockCount: quantity);
        if (!plan.IsSuccess)
        {
            Status = plan.Issues[0].Message;
            return;
        }
        var result = BuildPlannedBar(plan.Value, 0, settings);
        if (!result.IsSuccess)
        {
            Status = result.Issues[0].Message;
            return;
        }

        _settings = settings;
        _generatedScene = result.Value;
        _batch = plan.Value;
        _barScenes.Clear();
        _selectedBarIndex = 0;
        BarChoices = _batch.PartCounts.Select((count, index) => $"Rohstange {index + 1} · {count} Teile").ToArray();
        OnPropertyChanged(nameof(BarChoices));
        OnPropertyChanged(nameof(SelectedBarIndex));
        OnPropertyChanged(nameof(HasMultipleBars));
        Publish(result.Value, 0);
        _unplaced = _batch.UnplacedQuantity;
        Fit();
        ReportPlacement($"{_batch.PartCounts.Count} Rohstangen belegt.");
    }

    private Result<NestedBarScene> BuildPlannedBar(NestedBarBatch batch, int index, NestedBarPreviewSettings settings)
    {
        var result = _preview!.BuildBar(batch, index, settings);
        return result.IsSuccess && PartPreparation is { } preparation ? preparation.Apply(result.Value) : result;
    }

    private void Move()
    {
        if (_preview is null || Scene is null || _settings is null || SelectedIndex < 0)
            return;

        if (!TryReadMm(OffsetMm, out double offset))
        {
            Status = "Bitte eine gültige X-Position in Millimetern eingeben.";
            return;
        }

        int index = SelectedIndex;
        var moved = _preview.Move(Scene, index, offset, _settings);
        if (moved.IsSuccess && PartPreparation is { } preparation)
            moved = preparation.Apply(moved.Value);
        if (!moved.IsSuccess)
        {
            Status = moved.Issues[0].Message;
            return;
        }

        Publish(moved.Value, index);
        ReportPlacement("Teileposition übernommen.");
    }

    private void Publish(NestedBarScene scene, int selectedIndex)
    {
        if (_selectedBarIndex >= 0)
            _barScenes[_selectedBarIndex] = scene;
        _scene = scene;
        _placements = _poolBar is { } bar ? bar.Placements : NestedBarPreview.GetPlacements(scene);
        Cuts = NestedBarPreview.GetCuts(scene);
        _motionSegments = NestedBarPreview.GetMotionSegments(scene);
        _segmentEnds = new double[MotionSegments.Count];
        _segmentTimes = new double[MotionSegments.Count];
        _placementCutEnds = new double[Placements.Count];
        _placementCutPositions = new double[Placements.Count];
        double distance = 0;
        double time = 0;
        _previewStockCenter = scene.Stock.Bounds.Center;
        var separationEnds = new Dictionary<NestedBarCutReference, double>();
        for (int i = 0; i < MotionSegments.Count; i++)
        {
            NestedBarPreviewMotion segment = MotionSegments[i];
            double length = segment.Direction.Length;
            distance += length;
            double angularTravel = Math.Abs(Math.IEEERemainder(
                SpindleAngle(segment.End, _previewStockCenter) - SpindleAngle(segment.Start, _previewStockCenter), 360));
            time += Math.Max(length / (segment.IsRapid ? RapidSpeedMmPerSecond : CutSpeedMmPerSecond),
                angularTravel / RotationDegreesPerSecond);
            _segmentEnds[i] = distance;
            _segmentTimes[i] = time;
            if (!segment.IsRapid)
            {
                _placementCutEnds[segment.PlacementIndex] = distance;
                var placement = Placements[segment.PlacementIndex];
                _placementCutPositions[segment.PlacementIndex] = placement.OffsetMm + placement.LengthMm;
            }
            if (segment.CompletedContour is { } contour)
                separationEnds[contour] = distance;
        }
        if (scene.Plan.CutSequence is not null)
            SetSeparationEnds(separationEnds);
        _cutOrder = Enumerable.Range(0, Placements.Count).OrderBy(i => _placementCutEnds[i]).ToArray();
        _orderedCutEnds = _cutOrder.Select(i => _placementCutEnds[i]).ToArray();
        IsPlaying = false;
        Progress = 0;
        UpdateToolPosition();
        OnPropertyChanged(nameof(MotionSegments));
        OnPropertyChanged(nameof(HasMotion));
        OnPropertyChanged(nameof(Placements));
        OnPropertyChanged(nameof(Scene));
        OnPropertyChanged(nameof(RemnantMm));
        SelectedIndex = selectedIndex;
        OnPropertyChanged(nameof(InteriorCuts));
        OnPropertyChanged(nameof(Cuts));
        UpdateOffset();
        _fit.RaiseCanExecuteChanged();
    }

    private void SetSeparationEnds(IReadOnlyDictionary<NestedBarCutReference, double> ends)
    {
        var byPlacement = Cuts.Where(cut => cut.IsSeparation).ToLookup(cut => cut.Reference.PlacementIndex);
        double previousRear = 0;
        foreach (int i in Enumerable.Range(0, Placements.Count).OrderBy(i => Placements[i].OffsetMm))
        {
            double[] own = byPlacement[i].OrderBy(cut => cut.Reference.ContourIndex).Select(cut => ends[cut.Reference]).ToArray();
            if (own.Length == 0)
                continue;
            _placementCutEnds[i] = Math.Max(own[^1], own.Length == 1 ? previousRear : own[0]);
            previousRear = own[^1];
        }
    }

    private void UpdateToolPosition()
    {
        if (!HasMotion)
        {
            ActiveMotion = null;
            ToolPosition = null;
            IsCutting = false;
            ActiveCutX = null;
            Set(ref _completedCuts, 0, nameof(CompletedCuts));
            return;
        }

        double distance = Progress * _segmentEnds[^1];
        int completed = Array.BinarySearch(_orderedCutEnds, distance + 1e-9);
        if (completed < 0)
            completed = ~completed;
        else
            while (completed < _orderedCutEnds.Length && _orderedCutEnds[completed] <= distance + 1e-9)
                completed++;
        Set(ref _completedCuts, completed, nameof(CompletedCuts));
        int index = FindSegment(_segmentEnds, distance);
        double startDistance = PreviousEnd(_segmentEnds, index);
        double length = _segmentEnds[index] - startDistance;
        NestedBarPreviewMotion segment = MotionSegments[index];
        ActiveMotion = segment;
        ActiveCutX = segment.End.X;
        double fraction = Progress == 1 || length == 0 ? 1 : (distance - startDistance) / length;
        Vector3 position = fraction >= 1 ? segment.End : segment.Start + segment.Direction * fraction;
        double startAngle = SpindleAngle(segment.Start, _previewStockCenter);
        ToolRotationAngle = segment.IsRapid
            ? startAngle + Math.IEEERemainder(SpindleAngle(segment.End, _previewStockCenter) - startAngle, 360) * fraction
            : SpindleAngle(position, _previewStockCenter);
        IsCutting = Progress < 1 && segment.IsCutting;
        ToolPosition = position;
    }

    private static int FindSegment(double[] ends, double value)
    {
        int index = Array.BinarySearch(ends, value);
        return index < 0 ? ~index : Math.Min(index + 1, ends.Length - 1);
    }

    private static double PreviousEnd(double[] ends, int index) => index == 0 ? 0 : ends[index - 1];

    private static double SpindleAngle(Vector3 point, Vector3 center) =>
        Math.Atan2(point.Y - center.Y, point.Z - center.Z) * 180 / Math.PI;

    private void UpdateOffset() =>
        OffsetMm = SelectedIndex < 0 ? "" : Placements[SelectedIndex].OffsetMm.ToString(CultureInfo.CurrentCulture);

    private void Fit()
    {
        if (Scene is not null)
            Camera.Fit(Scene.Bounds);
    }

    private void ReportPlacement(string message) =>
        Status = _unplaced == 0 ? message : $"{message} Nicht platziert: {_unplaced}.";

    private static bool TryReadMm(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) &&
        double.IsFinite(value) && value >= 0;
}
