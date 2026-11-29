using System.IO;
using System.Windows;
using Alondra1.App.ViewModels;
using Alondra1.Core.Config;

namespace Alondra1.App;

public partial class App : Application
{
    public static AppServices Services { get; private set; } = null!;
    public static string[] Arguments { get; private set; } = [];

    private async void OnStartup(object sender, StartupEventArgs e)
    {
        // Attachment search (Mail UI spec §8.3): this process only reads one PDF or Office file's text and exits. It
        // opens no window, services or settings; the app runs it with a time limit and stops it if it takes too long.
        if (e.Args is [AttachmentTextProcess.Flag, var kind, var file])
        {
            Shutdown(await AttachmentTextProcess.RunChildAsync(kind, file));
            return;
        }

        Arguments = e.Args;
        Alondra1.Mail.MimeHeaders.EnsureCharsets();
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        DispatcherUnhandledException += (_, args) =>
        {
            try
            {
                var log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Alondra1.Core.BuildEnvironment.DataFolder, "logs");
                Directory.CreateDirectory(log);
                File.WriteAllText(Path.Combine(log, "crash.txt"), args.Exception.ToString());
            }
            catch (IOException)
            {
            }

            MessageBox.Show(args.Exception.Message, "Alondra1", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
            Shutdown();
        };
        var home = Arguments.FirstOrDefault(argument => argument.StartsWith("--home=", StringComparison.Ordinal))?.Substring("--home=".Length);
        var demo = Arguments.Contains("--demo");
        if (Arguments.FirstOrDefault(argument => argument.StartsWith("--demo-accounts=", StringComparison.Ordinal)) is { } many
            && int.TryParse(many["--demo-accounts=".Length..], out var count))
            Alondra1.Core.Demo.SampleCatalog.AccountCount = Math.Clamp(count, 2, 15);
        if (demo || Arguments.Contains("--perf"))
            home = Path.Combine(Path.GetTempPath(), "alondra1-fixtures", Guid.NewGuid().ToString("N"));
        try
        {
            Services = await AppServices.CreateAsync(home);
        }
        catch (ConfigFormatException ex)
        {
            MessageBox.Show(ex.Message, "Alondra1", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown();
            return;
        }

        Services.Config.DemoMode = demo;
        // Unattended setup (milestone reinstall check). With --exit and nothing else to show, the app stops here.
        if (!demo && CommandLineSetup.Requested(Arguments))
        {
            var code = await CommandLineSetup.RunAsync(Services, Arguments);
            var showWindow = Arguments.Any(argument => argument is "--sync" or "--perf" || argument.StartsWith("--snapshot=", StringComparison.Ordinal));
            if (code != 0 || (Arguments.Contains("--exit") && !showWindow))
            {
                Shutdown(code);
                return;
            }
        }

        // Diagnostics for demo runs and for an explicit --home folder (snapshots, marketing captures): --theme=light|dark
        // overrides the theme for this session; a normal start never reads it.
        var forceable = demo || Arguments.Any(argument => argument.StartsWith("--home=", StringComparison.Ordinal));
        if (forceable && Arguments.FirstOrDefault(argument => argument.StartsWith("--theme=", StringComparison.Ordinal)) is { } theme
            && Enum.TryParse<ThemePreference>(theme["--theme=".Length..], ignoreCase: true, out var forced))
            Services.Config.Appearance.Theme = forced;
        ThemeService.ForceHighContrast = demo && Arguments.Contains("--high-contrast");
        ThemeService.Apply(Services.Config.Appearance);
        ThemeService.Watch(() => Services.Config.Appearance);
        // The message reader's browser profile lives with the app's data (a temporary folder in demo mode).
        Alondra1.App.Controls.MailBodyView.UserDataFolder = Path.Combine(Services.Home, "webview");
        var window = new MainWindow(new MainViewModel(Services));
        MainWindow = window;
        window.Show();
    }
}
