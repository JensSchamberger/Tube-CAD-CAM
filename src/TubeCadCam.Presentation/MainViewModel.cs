using System.Collections.ObjectModel;
using System.Globalization;
using TubeCadCam.Application.Ports;
using TubeCadCam.Cad;
using TubeCadCam.Domain;
using TubeCadCam.Domain.Common;
using TubeCadCam.Domain.Profiles;
using TubeCadCam.Geometry;

namespace TubeCadCam.Presentation;

public enum ViewMode { Model3D, Section2D }

/// <summary>
/// The tube editor rebuilds the 3D scene for profile changes and explicitly executed machining edits.
/// Save and load use the versioned model document.
/// </summary>
public sealed class MainViewModel : ViewModelBase
{
    private static readonly IReadOnlyList<FeatureKind> ParametricFeatureKinds = Enum.GetValues<FeatureKind>()
        .Where(kind => kind != FeatureKind.TubePenetration).ToArray();
    private static readonly IReadOnlyList<FeatureKind> StepFeatureKinds =
        [FeatureKind.Hole, FeatureKind.Slot, FeatureKind.EndMiter, FeatureKind.TubePenetration];
    private readonly IModelDocumentStore? _store;
    private readonly IFileDialogService? _dialogs;
    private readonly IStepImporter? _stepImporter;
    private readonly IStepBodyEditor? _stepBodyEditor;
    private Guid _partId = Guid.NewGuid();
    private string _name = "Rohr 1";
    private string _materialId = "S235";
    private double _lengthMm = 1000;
    private TubeModel? _model;
    private ImportedStepBody? _importedBody;
    private TubeScene? _scene;
    private IReadOnlyList<ValidationIssue> _issues = [];
    private FeatureViewModel? _selected;
    private ViewMode _viewMode = ViewMode.Model3D;
    private string _status = "Bereit.";
    private string? _filePath;
    private bool _isDirty;
    private bool _suspend;
    private bool _showFeaturePreview;
    private bool _isPlacingCut;
    private string _topFlangeOffsetText = "";
    private bool _invalidTopFlangeOffset;
    private string _libraryDesignation = string.Empty;
    private FeatureKind _newFeatureKind = FeatureKind.Hole;
    private string _copyCount = "5";
    private string _copySpacing = "100";
    private string _copyAngleSpacing = "60";
    private bool _copyAround;

    public MainViewModel() : this(null, null, null)
    {
    }

    public MainViewModel(IModelDocumentStore? store, IProfileCatalogProvider? catalogs, IFileDialogService? dialogs, IStepImporter? stepImporter = null)
    {
        _store = store;
        _dialogs = dialogs;
        _stepImporter = stepImporter;
        _stepBodyEditor = stepImporter as IStepBodyEditor;
        ProfileEditor = new ProfileEditorViewModel();
        ProfileEditor.ProfileChanged += (_, _) =>
        {
            OnEdited();
            OnPropertyChanged(nameof(CanSetTopFlangeOffset));
        };
        Library = catalogs is null ? null : new ProfileLibraryViewModel(catalogs);
        Camera = new OrbitCamera();
        AddFeatureCommand = new RelayCommand(p => AddFeature((FeatureKind)p!), p => p is FeatureKind kind && FeatureKinds.Contains(kind));
        StageFeatureCommand = new RelayCommand(p => StageFeature((FeatureKind)p!),
            p => p is FeatureKind kind && FeatureKinds.Contains(kind) && !Features.Any(f => f.RequiresExecution && f.ExecutedFeature is null));
        CopyPatternCommand = new RelayCommand(_ => CopySelectedPattern(), _ => SelectedFeature?.CanCopyPattern == true);
        RemoveFeatureCommand = new RelayCommand(_ => RemoveSelectedFeature(), _ => SelectedFeature is not null);
        DuplicateFeatureCommand = new RelayCommand(_ => DuplicateSelectedFeature(), _ => SelectedFeature is not null);
        NewCommand = new RelayCommand(_ => NewDocument());
        SaveCommand = new AsyncRelayCommand(_ => SaveAsync(saveAs: false), ReportError);
        SaveAsCommand = new AsyncRelayCommand(_ => SaveAsync(saveAs: true), ReportError);
        OpenCommand = new AsyncRelayCommand(_ => OpenAsync(), ReportError);
        ApplyLibraryEntryCommand = new RelayCommand(_ => ApplyLibraryEntry(), _ => CanEditProfile && Library?.Selected is not null);
        SaveToLibraryCommand = new AsyncRelayCommand(_ => SaveToLibraryAsync(), ReportError);
        FitViewCommand = new RelayCommand(_ => FitView());
        SetViewCommand = new RelayCommand(p =>
        {
            ViewMode = ViewMode.Model3D;
            Camera.SetPreset((ViewPreset)p!);
        });
        ShowSectionCommand = new RelayCommand(_ => ViewMode = ViewMode.Section2D);
        ToggleViewModeCommand = new RelayCommand(_ => ViewMode = ViewMode == ViewMode.Model3D ? ViewMode.Section2D : ViewMode.Model3D);

        Rebuild();
        FitView();
        _isDirty = false;
    }

    public ProfileEditorViewModel ProfileEditor { get; }
    public ProfileLibraryViewModel? Library { get; }
    public OrbitCamera Camera { get; }
    public bool CanEditStep => _stepBodyEditor is not null &&
        _importedBody is { CoordinateTransform.IsAxisConfirmed: true } body &&
        !string.IsNullOrWhiteSpace(body.StepSource);
    public bool CanEditProfile => _importedBody is null;
    public IReadOnlyList<FeatureKind> FeatureKinds => _importedBody is null ? ParametricFeatureKinds : CanEditStep ? StepFeatureKinds : [];
    public ObservableCollection<FeatureViewModel> Features { get; } = [];

    public System.Windows.Input.ICommand AddFeatureCommand { get; }
    public System.Windows.Input.ICommand StageFeatureCommand { get; }
    public System.Windows.Input.ICommand CopyPatternCommand { get; }
    public System.Windows.Input.ICommand RemoveFeatureCommand { get; }
    public System.Windows.Input.ICommand DuplicateFeatureCommand { get; }
    public System.Windows.Input.ICommand NewCommand { get; }
    public System.Windows.Input.ICommand SaveCommand { get; }
    public System.Windows.Input.ICommand SaveAsCommand { get; }
    public System.Windows.Input.ICommand OpenCommand { get; }
    public System.Windows.Input.ICommand ApplyLibraryEntryCommand { get; }
    public System.Windows.Input.ICommand SaveToLibraryCommand { get; }
    public System.Windows.Input.ICommand FitViewCommand { get; }
    public System.Windows.Input.ICommand SetViewCommand { get; }
    public System.Windows.Input.ICommand ShowSectionCommand { get; }
    public System.Windows.Input.ICommand ToggleViewModeCommand { get; }

    public string Title => "Tube CAD/CAM" + (_filePath is null ? string.Empty : " – " + Path.GetFileName(_filePath)) + (_isDirty ? " *" : string.Empty);

    public string Name { get => _name; set { if (Set(ref _name, value)) { OnEdited(); } } }
    public string MaterialId { get => _materialId; set { if (Set(ref _materialId, value)) { OnEdited(); } } }
    public double LengthMm { get => _lengthMm; set { if (Set(ref _lengthMm, value)) { OnEdited(); } } }
    public FeatureKind NewFeatureKind { get => _newFeatureKind; set => Set(ref _newFeatureKind, value); }
    public string LibraryDesignation { get => _libraryDesignation; set => Set(ref _libraryDesignation, value); }
    public string CopyCount { get => _copyCount; set => Set(ref _copyCount, value); }
    public string CopySpacing { get => _copySpacing; set => Set(ref _copySpacing, value); }
    public string CopyAngleSpacing { get => _copyAngleSpacing; set => Set(ref _copyAngleSpacing, value); }
    public bool CopyAround
    {
        get => _copyAround;
        set
        {
            if (Set(ref _copyAround, value)) OnPropertyChanged(nameof(CopyDirectionIndex));
        }
    }
    public IReadOnlyList<string> CopyDirections { get; } = ["Entlang der Rohrachse", "Rundum (360°)"];
    public int CopyDirectionIndex
    {
        get => CopyAround ? 1 : 0;
        set
        {
            if (value is 0 or 1)
                CopyAround = value == 1;
        }
    }

    public TubeModel? Model { get => _model; private set => Set(ref _model, value); }
    public TubeScene? Scene { get => _scene; private set => Set(ref _scene, value); }
    public IReadOnlyList<ValidationIssue> Issues { get => _issues; private set => Set(ref _issues, value); }
    public bool HasErrors => Issues.Any(i => i.Severity == IssueSeverity.Error);
    public bool CanOpenNesting => Model is not null && Scene is not null && !HasErrors;
    public TubeModel? NestingModel
    {
        get
        {
            if (!CanOpenNesting || Model is not { } model)
                return null;
            if (model is { ImportedBody: { } body, Features.Count: > 0 } && Scene is { } scene)
            {
                return model with
                {
                    Features = [],
                    ImportedBody = body with
                    {
                        Mesh = scene.Body,
                        VolumeMm3 = scene.Body.SignedVolume(),
                        InteriorContours = scene.InteriorContours,
                        EndContours = scene.EndContours,
                    },
                };
            }
            return model;
        }
    }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public bool IsDirty => _isDirty;
    public string? FilePath => _filePath;

    /// <summary>Shows the transparent cutter preview of all features (the selected feature is always previewed).</summary>
    public bool ShowFeaturePreview { get => _showFeaturePreview; set => Set(ref _showFeaturePreview, value); }
    public bool CanPlaceCut => _importedBody is null && SelectedFeature is { RequiresExecution: true, Kind:
        FeatureKind.Hole or FeatureKind.RectangularCutout or FeatureKind.Slot or FeatureKind.ContourCutout or FeatureKind.EndNotch };
    public bool IsPlacingCut { get => _isPlacingCut; private set => Set(ref _isPlacingCut, value); }
    private SectionSurface? FlangeSurface
    {
        get
        {
            if (SelectedFeature is not { Kind: FeatureKind.Hole, RequiresExecution: true })
                return null;
            if (_importedBody is { Section.Voids.Count: 0 } imported)
                return new SectionSurface(imported.Section.Outer);
            return _importedBody is null && ProfileEditor.Definition is HProfile or IProfile &&
                Scene is { } scene ? new SectionSurface(scene.Section.Outer) : null;
        }
    }
    public bool CanSetTopFlangeOffset => FlangeSurface?.TopFlangeBounds() is not null;
    public string TopFlangeOffsetText
    {
        get => _topFlangeOffsetText;
        set
        {
            if (!Set(ref _topFlangeOffsetText, value) || SelectedFeature is not { } feature || FlangeSurface is not { } surface)
                return;
            if (string.IsNullOrWhiteSpace(value))
            {
                _invalidTopFlangeOffset = false;
                feature.FacePlacement = null;
                return;
            }
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out double offset) ||
                surface.TopFlangeAt(offset) is not { } face || surface.LocateFace(face) is not { } hit)
            {
                _invalidTopFlangeOffset = true;
                Status = "Der Abstand muss innerhalb des oberen Flanschs liegen.";
                RefreshSelectedFeaturePreview();
                return;
            }
            _invalidTopFlangeOffset = false;
            feature.Parameters.Single(parameter => parameter.Name == "Angle").Value = PositionAngle(hit.Position);
            feature.FacePlacement = face;
            RefreshSelectedFeaturePreview();
            Status = "Position am oberen Flansch gewählt. Mit Ausführen übernehmen.";
        }
    }

    public ViewMode ViewMode
    {
        get => _viewMode;
        set
        {
            if (Set(ref _viewMode, value))
            {
                OnPropertyChanged(nameof(Is3D));
                OnPropertyChanged(nameof(Is2D));
            }
        }
    }

    public bool Is3D => ViewMode == ViewMode.Model3D;
    public bool Is2D => ViewMode == ViewMode.Section2D;

    public FeatureViewModel? SelectedFeature
    {
        get => _selected;
        set
        {
            FeatureViewModel? old = _selected;
            if (Set(ref _selected, value))
            {
                IsPlacingCut = false;
                OnPropertyChanged(nameof(CanPlaceCut));
                OnPropertyChanged(nameof(CanSetTopFlangeOffset));
                UpdateTopFlangeOffset();
                if (old is not null) { old.IsSelected = false; }
                if (value is not null) { value.IsSelected = true; }
                RefreshSelectedFeaturePreview();
                (RemoveFeatureCommand as RelayCommand)?.RaiseCanExecuteChanged();
                (DuplicateFeatureCommand as RelayCommand)?.RaiseCanExecuteChanged();
                ((RelayCommand)CopyPatternCommand).RaiseCanExecuteChanged();
            }
        }
    }

    public FeatureShape? SelectedFeaturePreview
    {
        get
        {
            if (_invalidTopFlangeOffset || SelectedFeature is not { RequiresExecution: true } selected ||
                (selected.ExecutedFeature is not null && !selected.HasEditedInputs) ||
                Model is not { } model || Scene is not { } scene || selected.Build().Feature is not { } candidate)
                return null;

            return TubeSceneBuilder.BuildWallPreview(model.Part, scene.Section, candidate);
        }
    }

    private void RefreshSelectedFeaturePreview() => OnPropertyChanged(nameof(SelectedFeaturePreview));

    public void BeginCutPlacement()
    {
        if (!CanPlaceCut)
            return;
        ViewMode = ViewMode.Model3D;
        IsPlacingCut = true;
        Status = SelectedFeature?.Kind == FeatureKind.EndNotch
            ? "Profilfläche für die Ausklinkung anklicken. Das Bauteilende stellst du im Feld Rohrende ein."
            : "Position des Ausschnitts auf der gewünschten Profilfläche anklicken.";
    }

    public bool PlaceSelectedCut(Vector3 position)
    {
        if (!CanPlaceCut || SelectedFeature is not { } feature || Scene is not { } scene)
            return false;

        var transverse = new Vector2(position.Y, position.Z);
        double angle = PositionAngle(transverse);
        var surface = new SectionSurface(scene.Section.Outer);
        bool open = Model is { Part.Profile.IsClosedSection: false };
        ProfileFacePlacement? face = open ? surface.PickFace(transverse, 0.05) : null;
        if (!double.IsFinite(position.X) || position.X < 0 || position.X > LengthMm ||
            (open ? face is null : surface.Locate(angle) is not { } hit || hit.Position.DistanceTo(transverse) > 0.05))
        {
            Status = "Bitte auf eine Längsfläche des Profils klicken.";
            return false;
        }

        if (feature.Parameters.FirstOrDefault(parameter => parameter.Name == "AxialPosition") is { } axial)
            axial.Value = position.X;
        feature.Parameters.Single(parameter => parameter.Name == "Angle").Value = angle;
        feature.FacePlacement = face;
        UpdateTopFlangeOffset();
        IsPlacingCut = false;
        Status = "Profilfläche und Position gewählt. Mit Ausführen übernehmen.";
        return true;
    }

    private static double PositionAngle(Vector2 point) =>
        (Math.Atan2(point.Y, point.X) * 180 / Math.PI + 360) % 360;

    private void UpdateTopFlangeOffset()
    {
        _invalidTopFlangeOffset = false;
        _topFlangeOffsetText = SelectedFeature?.FacePlacement is { } face && FlangeSurface is { } surface &&
            surface.TopFlangeBounds() is { } flange && surface.LocateFace(face) is { Normal.Y: > 0.99 } hit &&
            surface.TopFlangeAt(hit.Position.X - flange.Left) is not null
            ? (hit.Position.X - flange.Left).ToString("0.###", CultureInfo.CurrentCulture) : "";
        OnPropertyChanged(nameof(TopFlangeOffsetText));
    }

    /// <summary>Called by the 3D view when the user clicks a feature (or empty space with null).</summary>
    public void SelectFeature(Guid? id) => SelectedFeature = id is null ? null : Features.FirstOrDefault(f => f.Id == id);

    // ---- feature editing ----

    public FeatureViewModel AddFeature(FeatureKind kind)
    {
        var vm = new FeatureViewModel(kind, Guid.NewGuid(), FeatureDescriptors.Defaults(kind, LengthMm), TubeEnd.Start,
            FeatureDescriptors.DefaultContourText, OnEdited);
        Features.Add(vm);
        Renumber();
        SelectedFeature = vm;
        OnEdited();
        return vm;
    }

    private void StageFeature(FeatureKind kind)
    {
        if (!StageFeatureCommand.CanExecute(kind))
            return;

        var defaults = FeatureDescriptors.Defaults(kind, LengthMm);
        if (kind == FeatureKind.Hole)
        {
            double? webAngle = ProfileEditor.Definition is IProfile ? 180 :
                _importedBody is { Section.Voids.Count: 0 } imported
                    ? new SectionSurface(imported.Section.Outer).CenteredWebAngle()
                    : null;
            if (webAngle is { } angle)
                defaults = defaults.Select(parameter => parameter.Name == "Angle" ? ("Angle", angle) : parameter).ToArray();
        }
        var feature = new FeatureViewModel(kind, Guid.NewGuid(), defaults, TubeEnd.Start,
            FeatureDescriptors.DefaultContourText, RefreshSelectedFeaturePreview) { RequiresExecution = true };
        if (Model is { ImportedBody: null, Part.Profile.IsClosedSection: false } && Scene is { } scene &&
            feature.Build().Feature is IWallCut cut)
        {
            var bounds = cut.Outline(48, 8).Bounds;
            var surface = new SectionSurface(scene.Section.Outer);
            double webThickness = ProfileEditor.Definition switch
            {
                HProfile h => h.WebThicknessMm,
                IProfile i => i.WebThicknessMm,
                _ => 0,
            };
            double overhang = surface.TopFlangeBounds() is { } flange
                ? (flange.Right - flange.Left - webThickness) / 2 : 0;
            ProfileFacePlacement? defaultFace = kind == FeatureKind.Hole && webThickness > 0 && overhang > bounds.Width
                ? surface.TopFlangeAt(overhang / 2)
                : surface.DefaultFace(bounds.Min.Y, bounds.Max.Y);
            if (defaultFace is { } face && surface.LocateFace(face) is { } location)
            {
                feature.Parameters.Single(parameter => parameter.Name == "Angle").Value = PositionAngle(location.Position);
                feature.FacePlacement = face;
            }
        }
        Features.Add(feature);
        Renumber();
        SelectedFeature = feature;
        ViewMode = ViewMode.Model3D;
        RefreshStageCommands();
        Status = "Bearbeitung einstellen und mit Ausführen übernehmen.";
        if (CanPlaceCut && Model is { Part.Profile.IsClosedSection: false })
            BeginCutPlacement();
    }

    public void RemoveSelectedFeature()
    {
        if (SelectedFeature is null) { return; }
        bool wasUnexecuted = SelectedFeature.RequiresExecution && SelectedFeature.ExecutedFeature is null;
        int idx = Features.IndexOf(SelectedFeature);
        Features.Remove(SelectedFeature);
        Renumber();
        SelectedFeature = Features.Count == 0 ? null : Features[Math.Min(idx, Features.Count - 1)];
        if (!wasUnexecuted)
            OnEdited();
        RefreshStageCommands();
    }

    public void ExecuteSelectedFeature(bool inputsValid)
    {
        if (SelectedFeature is not { } selected)
            return;

        if (!inputsValid)
        {
            Status = "Ausführen fehlgeschlagen. Bitte die markierten Eingabefelder prüfen.";
            return;
        }
        if (_invalidTopFlangeOffset)
        {
            Status = "Bitte den Abstand ab linker Flanschkante prüfen.";
            return;
        }

        if (selected.RequiresExecution)
        {
            var (candidate, problems) = selected.Build();
            if (candidate is null)
            {
                Status = problems.FirstOrDefault()?.Message ?? "Die Bearbeitung ist ungültig.";
                return;
            }

            TubeFeature? previous = selected.ExecutedFeature;
            selected.ExecutedFeature = candidate;
            Rebuild();
            if (Scene is null || HasErrors || Scene.SkippedFeatures.Contains(selected.Id))
            {
                string problem = selected.FailureText ?? Issues.FirstOrDefault(issue => issue.Severity == IssueSeverity.Error)?.Message
                    ?? "Die Bearbeitung konnte nicht in den Körper übernommen werden.";
                selected.ExecutedFeature = previous;
                Rebuild();
                Status = problem;
                return;
            }

            selected.NotifyExecuted();
            RefreshSelectedFeaturePreview();
            MarkDirty();
            RefreshStageCommands();
        }
        else
        {
            Rebuild();
        }
        if (Scene is null || HasErrors || Scene.SkippedFeatures.Contains(selected.Id))
        {
            Status = selected.FailureText ?? "Ausführen fehlgeschlagen. Bitte die Meldungen unter Validierung prüfen.";
            return;
        }
        Status = $"{selected.ListLabel} ausgeführt.";
        IsPlacingCut = false;
    }

    public void DuplicateSelectedFeature()
    {
        if (SelectedFeature is null) { return; }
        var src = SelectedFeature;
        var copy = new FeatureViewModel(src.Kind, Guid.NewGuid(), src.Parameters.Select(p => (p.Name, p.Value)),
            src.End, src.ContourText, OnEdited, src.ThroughBody) { FacePlacement = src.FacePlacement };
        Features.Add(copy);
        Renumber();
        SelectedFeature = copy;
        OnEdited();
    }

    private void CopySelectedPattern()
    {
        if (SelectedFeature is not { CanCopyPattern: true } selected)
            return;

        string spacingText = CopyAround ? CopyAngleSpacing : CopySpacing;
        if (!int.TryParse(CopyCount, out int count) || count is < 1 or > 100 ||
            !double.TryParse(spacingText, NumberStyles.Float, CultureInfo.CurrentCulture, out double spacing) ||
            !double.IsFinite(spacing) || spacing <= 0 ||
            (CopyAround && (spacing > 360 || Enumerable.Range(1, count).Any(i => Math.Abs(i * spacing % 360) < 1e-8))))
        {
            Status = "Bitte 1 bis 100 Kopien und einen gültigen Abstand ohne Umlauf-Duplikat eingeben.";
            return;
        }

        TubeFeature? source = selected.RequiresExecution ? selected.ExecutedFeature : selected.Build().Feature;
        if (source is null)
            return;

        var copies = new List<FeatureViewModel>();
        string coordinate = CopyAround ? "Angle" : "AxialPosition";
        var parameters = FeatureDescriptors.Describe(source);
        bool throughBody = source is IWallCut { ThroughBody: true } or TubePenetrationFeature { ThroughBody: true };
        string contour = source is ContourCutoutFeature custom ? PointListParser.Format(custom.ContourOutline) : selected.ContourText;
        for (int i = 1; i <= count; i++)
        {
            double offset = i * spacing;
            var values = parameters.Select(p => p.Name != coordinate ? p :
                (p.Name, CopyAround ? (p.Value + offset) % 360 : p.Value + offset));
            var copy = new FeatureViewModel(selected.Kind, Guid.NewGuid(), values, selected.End, contour, RefreshSelectedFeaturePreview, throughBody)
            {
                RequiresExecution = true,
                FacePlacement = CopyAround ? null : source.FacePlacement,
            };
            copy.ExecutedFeature = copy.Build().Feature;
            copy.NotifyExecuted();
            copies.Add(copy);
            Features.Add(copy);
        }

        Rebuild();
        if (Scene is null || HasErrors || copies.Any(copy => copy.ExecutedFeature is null || Scene.SkippedFeatures.Contains(copy.Id)))
        {
            string problem = Issues.FirstOrDefault(issue => issue.Severity == IssueSeverity.Error)?.Message
                ?? "Mindestens eine Kopie konnte nicht übernommen werden.";
            foreach (FeatureViewModel copy in copies)
                Features.Remove(copy);
            Rebuild();
            Status = $"Kopieren fehlgeschlagen: {problem}";
            return;
        }

        Renumber();
        MarkDirty();
        Status = $"{count} Kopien eingefügt.";
    }

    private void RefreshStageCommands()
    {
        ((RelayCommand)StageFeatureCommand).RaiseCanExecuteChanged();
        ((RelayCommand)CopyPatternCommand).RaiseCanExecuteChanged();
    }

    private void Renumber()
    {
        for (int i = 0; i < Features.Count; i++)
        {
            Features[i].DisplayName = $"{i + 1}. {FeatureDescriptors.Label(Features[i].Kind)}";
        }
    }

    // ---- model build ----

    private void OnEdited()
    {
        if (_suspend) { return; }
        MarkDirty();
        Rebuild();
    }

    private void MarkDirty()
    {
        _isDirty = true;
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(Title));
    }

    private void Rebuild()
    {
        var issues = new List<ValidationIssue>();
        ProfileDefinition? profile = ProfileEditor.Definition;
        if (profile is null || !ProfileEditor.IsValid)
        {
            issues.AddRange(ProfileEditor.Issues);
            Model = null;
            Scene = null;
            Issues = issues;
            OnPropertyChanged(nameof(HasErrors));
            OnPropertyChanged(nameof(CanOpenNesting));
            return;
        }

        var features = new List<TubeFeature>();
        foreach (FeatureViewModel f in Features)
        {
            if (f.RequiresExecution)
            {
                if (f.ExecutedFeature is { } executed)
                    features.Add(executed);
                continue;
            }
            (TubeFeature? feature, IReadOnlyList<ValidationIssue> fi) = f.Build();
            issues.AddRange(fi);
            if (feature is not null) { features.Add(feature); }
        }

        var model = new TubeModel(new TubePart(_partId, _name, _materialId, profile, _lengthMm), features) { ImportedBody = _importedBody };
        issues.AddRange(model.Validate());
        Model = model;
        Result<TubeScene> scene = model.ImportedBody is not null && model.Features.Count > 0 &&
            _stepBodyEditor is not null && !issues.Any(issue => issue.Severity == IssueSeverity.Error)
            ? _stepBodyEditor.BuildEditedScene(model)
            : TubeSceneBuilder.Build(model);
        Scene = scene.IsSuccess ? scene.Value : null;
        if (!scene.IsSuccess)
        {
            issues.AddRange(scene.Issues);
        }

        // Features that could not be subtracted are reported explicitly; they are not part of the 3D body.
        IReadOnlyList<FeatureFailure> failures = Scene?.Failures ?? [];
        foreach (FeatureViewModel fv in Features)
        {
            FeatureFailure? failure = failures.FirstOrDefault(x => x.FeatureId == fv.Id);
            fv.SetFailure(failure);
            if (failure is not null)
            {
                issues.Add(new ValidationIssue(failure.Code, $"{fv.DisplayName}: nicht im 3D-Körper enthalten – {failure.Message}"));
            }
        }

        Issues = issues;
        OnPropertyChanged(nameof(HasErrors));
        OnPropertyChanged(nameof(CanOpenNesting));
    }

    // ---- document handling ----

    public void NewDocument()
    {
        _importedBody = null;
        _suspend = true;
        try
        {
            _partId = Guid.NewGuid();
            Name = "Rohr 1";
            MaterialId = "S235";
            LengthMm = 1000;
            ProfileEditor.Load(new RoundTubeProfile(60, 3));
            Features.Clear();
            SelectedFeature = null;
            _filePath = null;
        }
        finally { _suspend = false; }

        RefreshFeatureKinds();
        Rebuild();
        SetViewCommand.Execute(ViewPreset.Isometric);
        FitView();
        MarkClean("Neues Modell.");
    }

    public void LoadModel(TubeModel model, string? path)
    {
        _suspend = true;
        try
        {
            _importedBody = model.ImportedBody;
            _partId = model.Part.Id;
            Name = model.Part.Name;
            MaterialId = model.Part.MaterialId;
            LengthMm = model.Part.LengthMm;
            ProfileEditor.Load(model.Part.Profile);
            Features.Clear();
            foreach (TubeFeature f in model.Features)
            {
                Features.Add(FeatureViewModel.FromFeature(f, RefreshSelectedFeaturePreview, requiresExecution: true));
            }

            Renumber();
            SelectedFeature = null;
            _filePath = path;
        }
        finally { _suspend = false; }

        RefreshFeatureKinds();
        Rebuild();
        SetViewCommand.Execute(ViewPreset.Isometric);
        FitView();
        MarkClean(path is null ? "Modell geladen." : $"Geladen: {path}");
    }

    private void RefreshFeatureKinds()
    {
        OnPropertyChanged(nameof(CanEditProfile));
        ((RelayCommand)ApplyLibraryEntryCommand).RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(FeatureKinds));
        if (_importedBody is not null)
            NewFeatureKind = FeatureKind.Hole;
        ((RelayCommand)AddFeatureCommand).RaiseCanExecuteChanged();
        RefreshStageCommands();
    }

    private void MarkClean(string status)
    {
        _isDirty = false;
        Status = status;
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(Title));
    }

    public async Task SaveAsync(bool saveAs, CancellationToken ct = default)
    {
        if (_store is null || _dialogs is null) { Status = "Speichern ist nicht verfügbar (kein Dokumentenspeicher)."; return; }
        if (Model is null) { Status = "Speichern nicht möglich: das Profil ist ungültig."; return; }
        string? path = saveAs || _filePath is null ? _dialogs.PickFileToSave(string.IsNullOrWhiteSpace(Name) ? "rohr" : Name) : _filePath;
        if (path is null) { return; }
        Result r = await _store.SaveAsync(path, Model, ct);
        if (!r.IsSuccess) { Status = "Speichern fehlgeschlagen: " + r.Issues[0].Message; return; }
        _filePath = path;
        MarkClean(HasErrors ? $"Gespeichert (mit Validierungsfehlern): {path}" : $"Gespeichert: {path}");
    }

    public async Task OpenAsync(CancellationToken ct = default)
    {
        if (_store is null || _dialogs is null) { Status = "Öffnen ist nicht verfügbar (kein Dokumentenspeicher)."; return; }
        string? path = _dialogs.PickFileToOpen();
        if (path is null) { return; }
        await OpenPathAsync(path, ct);
    }

    public async Task OpenPathAsync(string path, CancellationToken ct = default)
    {
        if (string.Equals(Path.GetExtension(path), ".step", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetExtension(path), ".stp", StringComparison.OrdinalIgnoreCase))
        {
            if (_stepImporter is null) { Status = "STEP-Import ist nicht verfügbar."; return; }
            await using var stream = File.OpenRead(path);
            Result<TubeModel> imported = await _stepImporter.ImportAsync(stream, ct);
            if (!imported.IsSuccess) { Status = "STEP-Import fehlgeschlagen: " + imported.Issues[0].Message; return; }
            LoadModel(imported.Value, null);
            Name = Path.GetFileNameWithoutExtension(path);
            _isDirty = true;
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(Title));
            string warnings = imported.Issues.Count == 0
                ? ""
                : string.Join(" ", imported.Issues.Select(issue => issue.Message)) + " ";
            string editing = CanEditStep ? "Bearbeitungen wie Bohrung, Langloch, Gehrung und Rohrdurchführung sind verfügbar. " : "";
            Status = $"STEP importiert. {warnings}{editing}Bitte Material prüfen und als Modell speichern.";
            return;
        }
        if (_store is null) { return; }
        Result<TubeModel> r = await _store.LoadAsync(path, ct);
        if (!r.IsSuccess) { Status = "Öffnen fehlgeschlagen: " + r.Issues[0].Message; return; }
        LoadModel(r.Value, path);
    }

    // ---- library ----

    public void ApplyLibraryEntry()
    {
        if (!CanEditProfile || Library?.Selected is not { } item) { return; }
        ProfileEditor.Load(item.Entry.Profile);
        Status = $"Profil '{item.Entry.Designation}' übernommen" + (item.Entry.Verified ? "." : " (nicht verifiziert).");
    }

    public async Task SaveToLibraryAsync()
    {
        if (Library is null) { Status = "Keine Bibliothek verfügbar."; return; }
        if (ProfileEditor.Definition is null || !ProfileEditor.IsValid) { Status = "Nur gültige Profile können gespeichert werden."; return; }
        if (string.IsNullOrWhiteSpace(LibraryDesignation)) { Status = "Bitte eine Bezeichnung für das Bibliotheksprofil eingeben."; return; }
        Result r = await Library.AddUserEntryAsync(LibraryDesignation, ProfileEditor.Definition);
        Status = r.IsSuccess ? $"Profil '{LibraryDesignation.Trim()}' in der Benutzerbibliothek gespeichert." : "Bibliothek: " + r.Issues[0].Message;
    }

    public void FitView()
    {
        if (Scene is not null) { Camera.Fit(Scene.Bounds); }
    }

    private void ReportError(Exception ex) => Status = "Fehler: " + ex.Message;
}
