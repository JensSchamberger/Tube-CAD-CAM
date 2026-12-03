using System.Globalization;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using TubeCadCam.Cad;
using TubeCadCam.Presentation;

namespace TubeCadCam.Host.Wpf;

public partial class MainWindow : Window
{
    private readonly OrderPoolViewModel? _orderPool;
    private TubeModel? _previewDocument;
    private NestedBarViewModel? _preview;
    private NestedBarViewModel? _preparation;
    private NestedBarWindow? _inlinePreparation;
    private bool _cutOrderApproved;

    public MainWindow() : this(null) { }

    public MainWindow(OrderPoolViewModel? orderPool)
    {
        _orderPool = orderPool;
        InitializeComponent();
        DataContextChanged += OnEditorChanged;
    }

    private void OnEditorChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is MainViewModel oldEditor)
            PropertyChangedEventManager.RemoveHandler(oldEditor, OnSelectedFeatureChanged, nameof(MainViewModel.SelectedFeature));
        if (e.NewValue is MainViewModel editor)
            PropertyChangedEventManager.AddHandler(editor, OnSelectedFeatureChanged, nameof(MainViewModel.SelectedFeature));
        DetailPanel.Visibility = Visibility.Collapsed;
    }

    private void OnSelectedFeatureChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is MainViewModel { SelectedFeature: not null })
            ShowDetails(features: true);
    }

    private void OnOpenProfileDetails(object sender, RoutedEventArgs e) => ShowDetails(features: false);
    private void OnOpenFeatureDetails(object sender, RoutedEventArgs e) => ShowDetails(features: true);
    private void OnCloseDetails(object sender, RoutedEventArgs e) => DetailPanel.Visibility = Visibility.Collapsed;

    private void ShowDetails(bool features)
    {
        CloseInlinePreparation();
        Visibility profileVisibility = features ? Visibility.Collapsed : Visibility.Visible;
        LibraryDetails.Visibility = profileVisibility;
        PartDetails.Visibility = profileVisibility;
        ProfileDetails.Visibility = profileVisibility;
        FeatureDetails.Visibility = features ? Visibility.Visible : Visibility.Collapsed;
        DetailPanel.Visibility = Visibility.Visible;
    }

    private async void OnStepImport(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel editor)
            return;

        var picker = new OpenFileDialog { Filter = "STEP-Dateien (*.step;*.stp)|*.step;*.stp", CheckFileExists = true };
        if (picker.ShowDialog(this) != true)
            return;

        try { await editor.OpenPathAsync(picker.FileName); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "STEP Import", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void OnOpenOrderPool(object sender, RoutedEventArgs e)
    {
        if (_orderPool is not null && DataContext is MainViewModel editor)
            new OrderPoolWindow(_orderPool, editor.NestingModel) { Owner = this }.ShowDialog();
    }

    private void OnOpenCutOrder(object sender, RoutedEventArgs e) => OpenPreparation(NestedBarWindow.ContourMode.Off, true, "Schneidreihenfolge am Bauteil");
    private void OnPrepareLead(object sender, RoutedEventArgs e) => OpenPreparation(NestedBarWindow.ContourMode.Separation, false, "Anschnitt am Bauteil");
    private void OnPrepareBridge(object sender, RoutedEventArgs e) => OpenPreparation(NestedBarWindow.ContourMode.Bridge, false, "Steg am Bauteil");
    private void OnPrepareBevel(object sender, RoutedEventArgs e) => OpenPreparation(NestedBarWindow.ContourMode.Bevel, false, "Fase am Bauteil");

    private void OnPlaceCut(object sender, RoutedEventArgs e) => (DataContext as MainViewModel)?.BeginCutPlacement();

    private void OnExecuteFeature(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel editor)
            editor.ExecuteSelectedFeature(!HasInputError(FeatureEditor));
    }

    private static bool HasInputError(DependencyObject element)
    {
        if (Validation.GetHasError(element))
            return true;

        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            if (HasInputError(VisualTreeHelper.GetChild(element, i)))
                return true;
        }
        return false;
    }

    private void OnOpenNesting(object sender, RoutedEventArgs e)
    {
        if (EnsurePartPreviews() && _cutOrderApproved)
            OpenNesting();
        else
            OnOpenCutOrder(sender, e);
    }

    private bool EnsurePartPreviews()
    {
        if (DataContext is not MainViewModel { Model: { } document, NestingModel: { } model })
            return false;
        if (!ReferenceEquals(_previewDocument, document))
        {
            _previewDocument = document;
            _preview = new NestedBarViewModel(model);
            _preparation = new NestedBarViewModel(model);
            _cutOrderApproved = false;
        }
        return true;
    }

    private void OpenPreparation(NestedBarWindow.ContourMode mode, bool cutOrder, string title)
    {
        if (!EnsurePartPreviews() || _preparation is not { } preparation || _preview is not { } preview)
            return;
        CloseInlinePreparation();
        if (!preparation.HasMotion)
            preparation.GenerateCommand.Execute(null);
        if (!cutOrder)
        {
            _cutOrderApproved = false;
            DetailPanel.Visibility = Visibility.Collapsed;
            ModelWorkspace.Visibility = Visibility.Collapsed;
            _inlinePreparation = new NestedBarWindow(preparation);
            InlinePreparationHost.Content = _inlinePreparation.CreateInlinePreparation(mode, title, CloseInlinePreparation);
            InlinePreparationHost.Visibility = Visibility.Visible;
            return;
        }
        var window = new NestedBarWindow(preparation) { Owner = this };
        window.ConfigurePreparation(mode, cutOrder, title);
        if (window.ShowDialog() != true)
            return;

        _cutOrderApproved = true;
        preview.PartPreparation = preparation.CapturePreparation();
        preview.SeparationLeadInMm = preparation.AppliedSeparationLeadInMm.ToString(CultureInfo.CurrentCulture);
        preview.GenerateCommand.Execute(null);
        OpenNesting();
    }

    private void CloseInlinePreparation()
    {
        if (_inlinePreparation is null)
            return;
        InlinePreparationHost.Content = null;
        InlinePreparationHost.Visibility = Visibility.Collapsed;
        ModelWorkspace.Visibility = Visibility.Visible;
        _inlinePreparation.Close();
        _inlinePreparation = null;
    }

    protected override void OnClosed(EventArgs e)
    {
        CloseInlinePreparation();
        base.OnClosed(e);
    }

    private void OpenNesting()
    {
        if (_preview is { } preview)
        {
            var window = new NestedBarWindow(preview) { Owner = this };
            window.LockCutOrder();
            window.ShowDialog();
        }
    }
}
