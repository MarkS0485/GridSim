using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace GridSim.SchemaEditor.Gui;

/// <summary>The application: theme from App.axaml, one main window.</summary>
internal sealed partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;
            if (Program.StartPath is string path) window.OpenAtStart(path);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
