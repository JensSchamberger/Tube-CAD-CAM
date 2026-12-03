using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using TubeCadCam.Application.Ports;
using TubeCadCam.Application.Services;
using TubeCadCam.Cad;

namespace TubeCadCam.Presentation;

public sealed class OrderPoolEntry : ViewModelBase
{
    private readonly TubeModel _model;
    private readonly Action _changed;
    private string _quantity = "1";
    private string _material;

    internal OrderPoolEntry(TubeModel model, Action changed)
    {
        _model = model;
        _material = model.Part.MaterialId;
        _changed = changed;
    }

    public string Name => _model.Part.Name;
    public double LengthMm => _model.Part.LengthMm;
    public string Profile => _model.Part.Profile.ProfileKey;
    internal TubeCadCam.Domain.Profiles.ProfileDefinition StockProfile => _model.Part.Profile;
    public string Quantity { get => _quantity; set { if (Set(ref _quantity, value)) _changed(); } }
    public string Material { get => _material; set { if (Set(ref _material, value)) _changed(); } }

    internal OrderPoolPart ToRequest(int quantity) => new(_model with
    {
        Part = _model.Part with { MaterialId = Material.Trim() },
    }, quantity);

    internal OrderPoolDocumentEntry ToDocument() => new(_model, Material, Quantity);
}

public sealed class OrderPoolViewModel : ViewModelBase
{
    private readonly IStepImporter? _importer;
    private readonly RelayCommand _remove;
    private string _stockLengthMm = "6000";
    private string _kerfMm = "0";
    private string _startTrimMm = "0";
    private string _endTrimMm = "0";
    private string _separationLeadInMm = "0";
    private string _status = "";
    private OrderPoolEntry? _selectedEntry;
    private OrderPoolBar? _selectedBar;
    private IReadOnlyList<OrderPoolBar> _bars = [];
    private bool _wasPlanned;
    private bool _shareMatchingMiters;
    private readonly Dictionary<OrderPoolBar, NestedBarViewModel> _previews = [];
    private readonly Dictionary<int, OrderPoolPreviewEdits> _savedPreviewEdits = [];

    public OrderPoolViewModel(IStepImporter? importer)
    {
        _importer = importer;
        _remove = new RelayCommand(_ => Remove(), _ => SelectedEntry is not null);
        PlanCommand = new RelayCommand(_ => Plan());
    }

    public bool CanImport => _importer is not null;
    public ObservableCollection<OrderPoolEntry> Entries { get; } = [];
    public ObservableCollection<OrderPoolStock> Stock { get; } = [];
    public OrderPoolStock? SelectedStock { get; set; }
    public string StockQuantity { get; set; } = "1";
    public IReadOnlyList<OrderPoolBar> Bars { get => _bars; private set => Set(ref _bars, value); }
    public OrderPoolBar? SelectedBar { get => _selectedBar; set => Set(ref _selectedBar, value); }
    public OrderPoolEntry? SelectedEntry
    {
        get => _selectedEntry;
        set
        {
            if (Set(ref _selectedEntry, value))
                _remove.RaiseCanExecuteChanged();
        }
    }

    public string StockLengthMm { get => _stockLengthMm; set { if (Set(ref _stockLengthMm, value)) Invalidate(); } }
    public string KerfMm { get => _kerfMm; set { if (Set(ref _kerfMm, value)) Invalidate(); } }
    public string StartTrimMm { get => _startTrimMm; set { if (Set(ref _startTrimMm, value)) Invalidate(); } }
    public string EndTrimMm { get => _endTrimMm; set { if (Set(ref _endTrimMm, value)) Invalidate(); } }
    public string SeparationLeadInMm { get => _separationLeadInMm; set { if (Set(ref _separationLeadInMm, value)) Invalidate(); } }
    public bool ShareMatchingMiters { get => _shareMatchingMiters; set { if (Set(ref _shareMatchingMiters, value)) Invalidate(); } }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public ICommand PlanCommand { get; }
    public ICommand RemoveCommand => _remove;

    public OrderPoolDocument CreateDocument()
    {
        var edits = new Dictionary<int, OrderPoolPreviewEdits>(_savedPreviewEdits);
        foreach (var (bar, preview) in _previews)
        {
            if (preview.HasManualEdits && preview.Scene is { } scene)
                edits[bar.Number] = OrderPoolPreviewEdits.Capture(bar.Number, scene);
        }
        return new(Entries.Select(entry => entry.ToDocument()).ToArray(), StockLengthMm, KerfMm,
            StartTrimMm, EndTrimMm, SeparationLeadInMm, _wasPlanned, Stock.ToArray(), edits.Values.ToArray(), ShareMatchingMiters);
    }

    public OrderPoolDocument? CreateRemnantDocument()
    {
        var remnants = Bars.Select(bar => bar.ReusableRemnant).OfType<OrderPoolStock>().ToArray();
        return remnants.Length == 0 ? null : CreateDocument() with
        {
            Entries = [], WasPlanned = false, Stock = remnants, PreviewEdits = null,
        };
    }

    public void AddStock()
    {
        if (SelectedEntry is not { } entry || string.IsNullOrWhiteSpace(entry.Material) ||
            string.Equals(entry.Material.Trim(), OrderPoolNesting.UnknownMaterial, StringComparison.OrdinalIgnoreCase) ||
            !TryReadMm(StockLengthMm, out double length) || length <= 0 ||
            !int.TryParse(StockQuantity, out int quantity) || quantity is < 1 or > OrderPoolNesting.MaximumQuantity)
        {
            Status = "Bauteil mit bekanntem Material auswählen und Stangenlänge sowie Bestandsmenge prüfen.";
            return;
        }
        Stock.Add(new(entry.StockProfile, entry.Material.Trim(), length, quantity));
        Invalidate();
    }

    public void RemoveStock()
    {
        if (SelectedStock is { } item && Stock.Remove(item))
            Invalidate();
    }

    public void LoadDocument(OrderPoolDocument document)
    {
        Invalidate();
        Entries.Clear();
        Stock.Clear();
        foreach (var stock in document.Stock ?? [])
            Stock.Add(stock);
        StockLengthMm = document.StockLengthMm;
        KerfMm = document.KerfMm;
        StartTrimMm = document.StartTrimMm;
        EndTrimMm = document.EndTrimMm;
        SeparationLeadInMm = document.SeparationLeadInMm;
        ShareMatchingMiters = document.ShareMatchingMiters;
        foreach (var item in document.Entries)
            Entries.Add(new OrderPoolEntry(item.Model, Invalidate) { Material = item.Material, Quantity = item.Quantity });
        SelectedEntry = Entries.FirstOrDefault();
        Status = "Auftrag geöffnet.";
        if (document.WasPlanned)
        {
            Plan();
            if (_wasPlanned)
            {
                foreach (var edits in document.PreviewEdits ?? [])
                    _savedPreviewEdits[edits.BarNumber] = edits;
            }
        }
    }

    public void Add(TubeModel model)
    {
        var entry = new OrderPoolEntry(model, Invalidate);
        Entries.Add(entry);
        SelectedEntry = entry;
        Invalidate();
    }

    public async Task ImportAsync(IEnumerable<string> paths)
    {
        if (_importer is null)
            return;

        int added = 0;
        var notices = new List<string>();
        foreach (string path in paths)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            try
            {
                await using var stream = File.OpenRead(path);
                var result = await _importer.ImportPartsAsync(stream);
                notices.AddRange(result.Issues.Select(issue => $"{name}: {issue.Message}"));
                if (!result.IsSuccess)
                    continue;
                for (int i = 0; i < result.Value.Count; i++)
                {
                    TubeModel model = result.Value[i];
                    string partName = result.Value.Count == 1 ? name : $"{name} – Teil {i + 1}";
                    Add(model with { Part = model.Part with { Name = partName } });
                    added++;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                notices.Add($"{name}: {exception.Message}");
            }
        }
        Status = notices.Count == 0 ? $"{added} STEP-Teile hinzugefügt." :
            $"{added} STEP-Teile hinzugefügt. {string.Join(" ", notices)}";
    }

    public NestedBarViewModel? OpenPreview()
    {
        if (SelectedBar is not { } bar)
            return null;
        if (_previews.TryGetValue(bar, out NestedBarViewModel? existing))
            return existing;

        var scene = bar.BuildScene();
        if (!scene.IsSuccess)
        {
            Status = scene.Issues[0].Message;
            return null;
        }
        var previewScene = scene.Value;
        if (_savedPreviewEdits.TryGetValue(bar.Number, out var saved))
        {
            if (saved.Restore(previewScene) is not { } restored)
            {
                Status = $"Die gespeicherten Änderungen für Rohstange {bar.Number} passen nicht zur berechneten Belegung.";
                return null;
            }
            previewScene = restored;
        }
        var preview = new NestedBarViewModel(bar, previewScene);
        _previews.Add(bar, preview);
        return preview;
    }

    private void Remove()
    {
        if (SelectedEntry is not { } entry)
            return;
        Entries.Remove(entry);
        SelectedEntry = Entries.FirstOrDefault();
        Invalidate();
    }

    private void Invalidate()
    {
        _wasPlanned = false;
        _savedPreviewEdits.Clear();
        if (Bars.Count == 0)
            return;
        SelectedBar = null;
        _previews.Clear();
        Bars = [];
        Status = "Bitte Nesting erneut berechnen.";
    }

    private void Plan()
    {
        if (!TryReadMm(StockLengthMm, out double stock) || !TryReadMm(KerfMm, out double kerf) ||
            !TryReadMm(StartTrimMm, out double start) || !TryReadMm(EndTrimMm, out double end) ||
            !TryReadMm(SeparationLeadInMm, out double leadIn))
        {
            Status = "Rohstangenlänge, Schnittspalt und Beschnitte prüfen.";
            return;
        }

        var parts = new List<OrderPoolPart>();
        foreach (OrderPoolEntry entry in Entries)
        {
            if (!int.TryParse(entry.Quantity, NumberStyles.Integer, CultureInfo.CurrentCulture, out int quantity) ||
                quantity < 1 || string.IsNullOrWhiteSpace(entry.Material))
            {
                Status = $"Stückzahl und Material für „{entry.Name}“ prüfen.";
                return;
            }
            parts.Add(entry.ToRequest(quantity));
        }

        var result = OrderPoolNesting.Plan(parts, stock, new(kerf, start, end, leadIn) { ShareMatchingMiters = ShareMatchingMiters },
            Stock.Count == 0 ? null : Stock.ToArray());
        if (!result.IsSuccess)
        {
            Status = result.Issues[0].Message;
            return;
        }
        if (!_wasPlanned)
        {
            _previews.Clear();
            Bars = result.Value.Bars;
        }
        _wasPlanned = true;
        SelectedBar = Bars.FirstOrDefault();
        string unplaced = result.Value.Unplaced.Count == 0 ? "" : " Nicht platziert: " +
            string.Join(", ", result.Value.Unplaced.Select(part => $"{part.Quantity} × {part.Name}")) + ".";
        string unknown = Entries.Any(entry => string.Equals(entry.Material.Trim(), OrderPoolNesting.UnknownMaterial,
            StringComparison.OrdinalIgnoreCase)) ? " Für gemeinsame Belegung bitte das Material der STEP-Teile eintragen." : "";
        string miterNotice = ShareMatchingMiters && leadIn > 0 ? " Gehrungssparschnitt ist mit Plasma-Anschnitt deaktiviert." : "";
        Status = $"{Bars.Count} Rohstangen berechnet.{unplaced}{unknown}{miterNotice}";
    }

    private static bool TryReadMm(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) && double.IsFinite(value);
}
