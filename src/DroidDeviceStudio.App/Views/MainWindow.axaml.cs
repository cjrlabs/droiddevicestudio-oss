using Avalonia.Controls;
using Avalonia.Input;
using DroidDeviceStudio.App.ViewModels;

namespace DroidDeviceStudio.App.Views;

public sealed partial class MainWindow : Window
{
    // Previewer only.
    public MainWindow()
    {
        InitializeComponent();
        if (!SystemMotion.AnimationsEnabled)
        {
            PageHost.PageTransition = null;
        }
    }

    public MainWindow(MainWindowViewModel viewModel)
        : this()
    {
        DataContext = viewModel;

        // Start once the window is up: the first frame never waits for a download or adb.
        Opened += async (_, _) =>
        {
            await viewModel.Setup.StartAsync().ConfigureAwait(true);
            await viewModel.Updates.CheckOnStartAsync().ConfigureAwait(true);
        };
    }

    // Tapping a device (also the already selected one) opens its page.
    private void OnDeviceTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.ShowDeviceCommand.Execute(null);
        }
    }
}
