using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TubeCadCam.Cad;
using TubeCadCam.Domain;
using TubeCadCam.Domain.Profiles;
using TubeCadCam.Host.Wpf;
using TubeCadCam.Presentation;

namespace TubeCadCam.Host.Wpf.Tests;

public sealed class OrderPoolWindowTests
{
    [Fact]
    public void Pool_window_adds_current_part_and_opens_mixed_bar_preview()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var pool = new OrderPoolViewModel(null);
                var profile = new RoundTubeProfile(40, 2);
                pool.Add(Model("Importiertes Teil", 350, profile));
                var window = new OrderPoolWindow(pool, Model("Aktuelles Teil", 200, profile));
                try
                {
                    window.Show();
                    var add = Assert.IsType<Button>(window.FindName("AddCurrentButton"));
                    Assert.True(add.IsEnabled);
                    add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var table = Assert.IsType<DataGrid>(window.FindName("PartTable"));
                    Assert.Equal(2, table.Items.Count);
                    pool.PlanCommand.Execute(null);
                    Assert.Equal(2, Assert.Single(pool.Bars).Placements.Count);

                    var preview = Assert.IsType<NestedBarViewModel>(pool.OpenPreview());
                    Assert.NotNull(preview.Scene);
                    Assert.True(preview.HasMotion);
                    Assert.Equal(new[] { "Importiertes Teil", "Aktuelles Teil" }, preview.Placements.Select(part => part.PartId));
                }
                finally
                {
                    window.Close();
                }
            }
            catch (Exception exception)
            {
                error = exception;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
            ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static TubeModel Model(string name, double length, ProfileDefinition profile) =>
        new(new TubePart(Guid.NewGuid(), name, "S235", profile, length), []);
}
