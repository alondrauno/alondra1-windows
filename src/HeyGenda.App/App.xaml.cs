using System.IO;
using System.Windows;
using HeyGenda.App.ViewModels;
using HeyGenda.Core.Config;

namespace HeyGenda.App;

public partial class App : Application
{
    public static AppServices Services { get; private set; } = null!;
    public static string[] Arguments { get; private set; } = [];

    /// <summary>The app's clock for to-do, notes, tags and the calendar: the system clock, or a fixed moment for snapshots.</summary>
    public static HeyGenda.Core.Ports.IClock Clock { get; private set; } = new HeyGenda.Core.Ports.SystemClock();

    /// <summary>Today in local time by <see cref="Clock"/>.</summary>
    public static DateTime Today => Clock.UtcNow.ToLocalTime().Date;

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
        // An invitation link (Web join page → Open in the Windows app): a running app takes it, so data is never opened twice.
        var invite = e.Args.FirstOrDefault(argument => HeyGenda.Core.Cloud.SharedInviteLink.TokenFrom(argument) is not null);
        if (invite is not null && HeyGenda.Core.LinkForwarding.TryHandOver(invite))
        {
            Shutdown();
            return;
        }

        HeyGenda.Mail.MimeHeaders.EnsureCharsets();
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        DispatcherUnhandledException += (_, args) =>
        {
            try
            {
                var log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), HeyGenda.Core.BuildEnvironment.DataFolder, "logs");
                Directory.CreateDirectory(log);
                File.WriteAllText(Path.Combine(log, "crash.txt"), args.Exception.ToString());
            }
            catch (IOException)
            {
            }

            // Caught here, the app goes on: counted as an unhandled error (with usage statistics on; no message or stack).
            Services?.Track(HeyGenda.Core.Telemetry.UsageEvent.Crashed("unhandled"));
            MessageBox.Show(args.Exception.Message, "Hey Genda", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
            Shutdown();
        };
        var home = Arguments.FirstOrDefault(argument => argument.StartsWith("--home=", StringComparison.Ordinal))?.Substring("--home=".Length);
        var demo = Arguments.Contains("--demo");
        if (Arguments.FirstOrDefault(argument => argument.StartsWith("--demo-accounts=", StringComparison.Ordinal)) is { } many
            && int.TryParse(many["--demo-accounts=".Length..], out var count))
            HeyGenda.Core.Demo.SampleCatalog.AccountCount = Math.Clamp(count, 2, 15);
        if (demo || Arguments.Contains("--perf"))
            home = Path.Combine(Path.GetTempPath(), "heygenda-fixtures", Guid.NewGuid().ToString("N"));
        // Diagnostics for demo runs and for an explicit --home folder (snapshots, marketing captures); a normal start
        // never reads them. --clock=<ISO 8601 moment>: a fixed clock, so dates in snapshots are the same on every run
        // (UI quality gate). Set before the services open the boards, which keep the clock they are given.
        var forceable = demo || Arguments.Any(argument => argument.StartsWith("--home=", StringComparison.Ordinal));
        if (forceable && Arguments.FirstOrDefault(argument => argument.StartsWith("--clock=", StringComparison.Ordinal)) is { } clock
            && DateTimeOffset.TryParse(clock["--clock=".Length..], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var moment))
            Clock = new HeyGenda.Core.Ports.FixedClock(moment);
        // Optional modules for this run only, never saved: sample data shows everything; --features=todo|mail|notes (comma
        // separated) sets them for snapshot runs in an explicit --home folder. A normal start uses the saved choice.
        HeyGenda.Core.Features.FeatureState? sessionFeatures = demo ? new(true, true, HeyGenda.Core.Features.FeatureOrigin.Session) : null;
        if (forceable && Arguments.FirstOrDefault(argument => argument.StartsWith("--features=", StringComparison.Ordinal)) is { } chosenFeatures)
        {
            sessionFeatures = HeyGenda.Core.Features.FeatureFile.ParseModuleList(chosenFeatures["--features=".Length..], HeyGenda.Core.Features.FeatureOrigin.Session);
            if (sessionFeatures is null)
            {
                Shutdown(2);
                return;
            }
        }

        try
        {
            Services = await AppServices.CreateAsync(home, sessionFeatures);
            // A crash that ended the app last time (marker): counted now with its own session and time; then this run's
            // fatal crashes leave a new marker as the process ends (analytics spec §4 app quality).
            var marker = Path.Combine(Services.Home, "crash-marker.json");
            if (HeyGenda.Core.Telemetry.CrashMarker.Take(marker) is { } crashed)
                Services.Usage?.RecordCrash(crashed.At, crashed.SessionId);
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                if (args.IsTerminating && Services.Usage is { Enabled: true } usage)
                    HeyGenda.Core.Telemetry.CrashMarker.Write(marker, DateTimeOffset.UtcNow, usage.CurrentSessionId);
            };
        }
        catch (ConfigFormatException ex)
        {
            MessageBox.Show(ex.Message, "Hey Genda", MessageBoxButton.OK, MessageBoxImage.Warning);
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

        // --theme=light|dark overrides the theme for this session (demo runs and an explicit --home folder only).
        if (forceable && Arguments.FirstOrDefault(argument => argument.StartsWith("--theme=", StringComparison.Ordinal)) is { } theme
            && Enum.TryParse<ThemePreference>(theme["--theme=".Length..], ignoreCase: true, out var forced))
            Services.Config.Appearance.Theme = forced;
        ThemeService.ForceHighContrast = demo && Arguments.Contains("--high-contrast");
        ThemeService.Apply(Services.Config.Appearance);
        ThemeService.Watch(() => Services.Config.Appearance);
        // The message reader's browser profile lives with the app's data (a temporary folder in demo mode).
        HeyGenda.App.Controls.MailBodyView.UserDataFolder = Path.Combine(Services.Home, "webview");
        var window = new MainWindow(new MainViewModel(Services));
        MainWindow = window;
        window.Show();
        if (!forceable)
            HeyGenda.Core.LinkForwarding.Listen(link => Dispatcher.InvokeAsync(() => OpenInviteAsync(link)), _stopLinks.Token);
        if (invite is not null)
            _ = Dispatcher.InvokeAsync(() => OpenInviteAsync(invite), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private readonly CancellationTokenSource _stopLinks = new();

    protected override void OnExit(ExitEventArgs e)
    {
        _stopLinks.Cancel();
        base.OnExit(e);
    }

    /// <summary>Shows a shared-list invitation from a link: the app comes forward and Shared lists opens on it (§3.3).</summary>
    private async Task OpenInviteAsync(string link)
    {
        if (HeyGenda.Core.Cloud.SharedInviteLink.TokenFrom(link) is not { } token || MainWindow is not { DataContext: MainViewModel model } window)
            return;
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
        await HeyGenda.App.Cloud.SharedListsUi.ShowAsync(window, model.Cloud, token);
    }
}
