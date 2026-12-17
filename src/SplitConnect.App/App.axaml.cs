using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SplitConnect.App.ViewModels;
using SplitConnect.App.Views;
using SplitConnect.Core.Storage;

namespace SplitConnect.App;

public sealed partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var paths = new PortablePaths();
            var vm = new MainWindowViewModel(paths);
            var window = new MainWindow(vm, paths);

            desktop.MainWindow = window;
            desktop.ShutdownRequested += async (_, _) =>
            {
                await vm.ShutdownAsync();
            };

            // Dengarkan sinyal aktivasi dari instance kedua (single-instance portable)
            Program.RegisterActivationCallback(() =>
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (window.WindowState == Avalonia.Controls.WindowState.Minimized)
                    {
                        window.WindowState = Avalonia.Controls.WindowState.Normal;
                    }
                    window.Activate();
                    window.Topmost = true;
                    window.Topmost = false;
                    vm.ShowToast("SplitConnect is already running in this portable folder.", Core.Models.LogLevelKind.Info);
                });
            });
        }

        base.OnFrameworkInitializationCompleted();
    }
}
