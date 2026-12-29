using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Toy3D.Editor;

public sealed partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Carry smoke test and rendering failures through Avalonia's normal shutdown.
            desktop.Exit += (_, e) =>
            {
                if (Environment.ExitCode != 0) e.ApplicationExitCode = Environment.ExitCode;
            };
            desktop.MainWindow = new MainWindow();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
