using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using Microsoft.Win32;
using TubeCadCam.Cad;
using TubeCadCam.Infrastructure;
using TubeCadCam.Presentation;

namespace TubeCadCam.Host.Wpf;

public partial class OrderPoolWindow : Window
{
    private readonly OrderPoolViewModel _viewModel;
    private readonly TubeModel? _currentModel;
    private bool _fileOperation;
    private string? _orderPath;
    private const string OrderFilter = "Rohr-Auftrag (*.tubeorder)|*.tubeorder";

    public OrderPoolWindow(OrderPoolViewModel viewModel, TubeModel? currentModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _currentModel = currentModel;
        string languageTag = CultureInfo.CurrentCulture.IetfLanguageTag;
        if (!string.IsNullOrEmpty(languageTag))
            Language = XmlLanguage.GetLanguage(languageTag);
        DataContext = viewModel;
        AddCurrentButton.IsEnabled = currentModel is not null;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_fileOperation)
            e.Cancel = true;
        base.OnClosing(e);
    }

    private async void OnImport(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "STEP-Dateien (*.step;*.stp)|*.step;*.stp",
            Multiselect = true,
        };
        if (dialog.ShowDialog(this) != true)
            return;

        await RunFileOperationAsync(() => _viewModel.ImportAsync(dialog.FileNames));
    }

    private async void OnOpenOrder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = OrderFilter };
        if (dialog.ShowDialog(this) != true)
            return;

        await RunFileOperationAsync(async () =>
        {
            var result = await JsonOrderPoolStore.LoadAsync(dialog.FileName);
            if (!result.IsSuccess)
            {
                MessageBox.Show(this, result.Issues[0].Message, "Auftrag öffnen");
                return;
            }
            if (_viewModel.Entries.Count > 0 && MessageBox.Show(this,
                "Den aktuellen Auftrag durch die ausgewählte Datei ersetzen? Ungespeicherte Eingaben gehen verloren.",
                "Auftrag öffnen", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            _viewModel.LoadDocument(result.Value);
            _orderPath = dialog.FileName;
        });
    }

    private async void OnSaveOrder(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = OrderFilter, DefaultExt = ".tubeorder", FileName = _orderPath ?? "" };
        if (dialog.ShowDialog(this) != true)
            return;

        await RunFileOperationAsync(async () =>
        {
            var result = await JsonOrderPoolStore.SaveAsync(dialog.FileName, _viewModel.CreateDocument());
            if (!result.IsSuccess)
                MessageBox.Show(this, result.Issues[0].Message, "Auftrag speichern");
            else
                _orderPath = dialog.FileName;
        });
    }

    private void OnAddStock(object sender, RoutedEventArgs e) => _viewModel.AddStock();

    private void OnRemoveStock(object sender, RoutedEventArgs e) => _viewModel.RemoveStock();

    private async void OnSaveRemnants(object sender, RoutedEventArgs e)
    {
        var document = _viewModel.CreateRemnantDocument();
        if (document is null)
        {
            MessageBox.Show(this, "Keine geplanten Reststücke mit bekanntem Material vorhanden.", "Planreststücke speichern");
            return;
        }
        var dialog = new SaveFileDialog { Filter = OrderFilter, DefaultExt = ".tubeorder", FileName = "Folgeauftrag" };
        if (dialog.ShowDialog(this) != true)
            return;

        await RunFileOperationAsync(async () =>
        {
            var result = await JsonOrderPoolStore.SaveAsync(dialog.FileName, document);
            if (!result.IsSuccess)
                MessageBox.Show(this, result.Issues[0].Message, "Planreststücke speichern");
        });
    }

    private async Task RunFileOperationAsync(Func<Task> operation)
    {
        _fileOperation = true;
        Actions.IsEnabled = false;
        try { await operation(); }
        finally
        {
            _fileOperation = false;
            Actions.IsEnabled = true;
        }
    }

    private void OnAddCurrent(object sender, RoutedEventArgs e)
    {
        if (_currentModel is not null)
            _viewModel.Add(_currentModel);
    }

    private void OnPreview(object sender, RoutedEventArgs e)
    {
        if (_viewModel.OpenPreview() is { } preview)
            new NestedBarWindow(preview) { Owner = this }.ShowDialog();
    }
}
