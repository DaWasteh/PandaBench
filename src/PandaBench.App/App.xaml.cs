using System.Windows;
using PandaBench.App.Interop;
using PandaBench.App.Themes;
using PandaBench.Core;

namespace PandaBench.App;

public partial class App : Application
{
    private const string AppUserModelId = "PandaBench.ScientificSuite.v1";

    protected override void OnStartup(StartupEventArgs e)
    {
        NativeIconHelper.SetAppUserModelId(AppUserModelId);

        var settingsStore = CreateSettingsStore();
        var settings = settingsStore.Load();
        ThemeManager.ApplyTheme(settings.Theme);

        base.OnStartup(e);

        var window = new MainWindow(settingsStore, settings);
        MainWindow = window;
        window.Show();
    }

    private static AppSettingsStore CreateSettingsStore()
    {
        try
        {
            var paths = BenchmarkPathResolver.Resolve();
            return new AppSettingsStore(paths.SettingsFile);
        }
        catch
        {
            return new AppSettingsStore();
        }
    }
}
