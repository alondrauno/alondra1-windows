using System.IO;
using HeyGenda.App.ViewModels;
using HeyGenda.Core.Config;

namespace HeyGenda.App;

/// <summary>
/// Unattended setup used by the milestone reinstall check (scripts/reinstall-local.ps1):
///   --import-config=&lt;file&gt;     imports a configuration in Replace mode through the same validation and preview as
///                                Settings → Import configuration. Secrets are never imported this way.
///   --import-passwords=&lt;file&gt;  reads mail passwords from a local test file (USER1=… PASSWORD1=… lines, the format of
///                                HEYGENDA_LIVE_MAIL_FILE) and saves them with DPAPI for the accounts whose address matches.
///   --import-todo=&lt;file&gt;       adds tasks and lists from an Hey Genda to-do JSON document (the Tasks → Import format and
///                                validation; new identifiers, nothing existing changes). Tasks without a list go to the
///                                default list. Used for marketing captures in a throwaway --home folder (AL1-SPEC-0014 §9).
///   --report-features         writes the optional modules in effect for this Windows user and where the choice came
///                                from (setup, migration, Settings) to the log. Used by the installer package test.
/// Results go to logs\setup.log. Passwords are never written to config.json, logs, or the console.
/// </summary>
public static class CommandLineSetup
{
    public static bool Requested(string[] args) =>
        args.Any(arg => arg.StartsWith("--import-config=", StringComparison.Ordinal) || arg.StartsWith("--import-passwords=", StringComparison.Ordinal)
            || arg.StartsWith("--import-todo=", StringComparison.Ordinal) || arg == "--report-features");

    /// <summary>Runs the requested steps. Returns 0 on success, 2 for an invalid configuration, 3 for a password problem, 4 for a to-do import problem.</summary>
    public static async Task<int> RunAsync(AppServices services, string[] args)
    {
        var log = new List<string>();
        var code = 0;
        try
        {
            if (Value(args, "--import-config=") is { } configPath)
                code = ImportConfig(services, configPath, log);
            if (code == 0 && Value(args, "--import-passwords=") is { } passwordPath)
                code = await ImportPasswordsAsync(services, passwordPath, log).ConfigureAwait(true);
            if (code == 0 && Value(args, "--import-todo=") is { } todoPath)
                code = await ImportTodoAsync(services, todoPath, log).ConfigureAwait(true);
            if (args.Contains("--report-features"))
                log.Add($"features: {services.Features.State.ModuleList} (origin {services.Features.State.Origin.ToString().ToLowerInvariant()})");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ConfigFormatException)
        {
            log.Add("error: " + ex.Message);
            code = code == 0 ? 2 : code;
        }

        Write(services, log, code);
        return code;
    }

    private static async Task<int> ImportTodoAsync(AppServices services, string path, List<string> log)
    {
        if (services.Tasks is not { } board)
        {
            log.Add("import-todo: the task database is not available");
            return 4;
        }

        var plan = HeyGenda.Core.Tasks.TodoTransfer.PrepareImport(File.ReadAllText(path), board.Snapshot());
        if (!plan.Ok)
        {
            log.Add("import-todo: invalid, nothing changed");
            log.AddRange(plan.Errors.Select(error => "  error: " + error));
            return 4;
        }

        var data = plan.Data!;
        var fallback = data.Lists.FirstOrDefault(list => list.Name == "Imported tasks");
        var home = board.Snapshot().Lists.FirstOrDefault(list => list.IsDefault);
        if (fallback is not null && home is not null)
        {
            foreach (var task in data.Tasks.Where(task => task.ListId == fallback.Id))
                task.ListId = home.Id;
            data.Lists.Remove(fallback);
        }

        await board.ImportAsync(data).ConfigureAwait(true);
        log.Add($"import-todo: added {plan.Summary}");
        return 0;
    }

    private static int ImportConfig(AppServices services, string path, List<string> log)
    {
        var json = File.ReadAllText(path);
        var secrets = ConfigWorkflow.FindSecretMaterial(json);
        if (secrets.Count > 0)
        {
            log.Add("import-config: refused, the file contains secret fields: " + string.Join(", ", secrets));
            return 2;
        }

        var incoming = ConfigWorkflow.Parse(json);
        var plan = ConfigWorkflow.Preview(services.Config, incoming);
        if (!plan.Ok || plan.Replaced is null)
        {
            log.Add("import-config: invalid, nothing changed");
            log.AddRange(plan.Errors.Select(error => "  error: " + error));
            return 2;
        }

        services.ApplyImported(plan.Replaced);
        log.Add($"import-config: replaced; {services.Config.Accounts.Count} account(s)");
        log.AddRange(plan.Additions.Select(item => "  " + item));
        log.AddRange(plan.Changes.Select(item => "  " + item));
        log.AddRange(plan.Warnings.Select(item => "  warning: " + item));
        return 0;
    }

    private static async Task<int> ImportPasswordsAsync(AppServices services, string path, List<string> log)
    {
        var pairs = TestAccountFile.ParsePasswords(File.ReadAllLines(path));
        var saved = 0;
        foreach (var (address, password) in pairs)
        {
            var matches = services.Config.Accounts
                .Where(account => string.Equals(account.Address, address, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(account.Incoming.Username, address, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matches.Count == 0)
            {
                log.Add($"import-passwords: no account for {address}");
                continue;
            }

            foreach (var account in matches)
            {
                var bundle = await services.Secrets.LoadAsync(account.Id, CancellationToken.None).ConfigureAwait(true);
                bundle.Password = password;
                await services.Secrets.SaveAsync(account.Id, bundle, CancellationToken.None).ConfigureAwait(true);
                saved++;
                log.Add($"import-passwords: saved for {account.DisplayName}");
            }
        }

        var missing = services.Config.Accounts.Count(account => account.Kind == AccountKind.Manual
            && !pairs.Any(pair => string.Equals(pair.Address, account.Address, StringComparison.OrdinalIgnoreCase)
                || string.Equals(pair.Address, account.Incoming.Username, StringComparison.OrdinalIgnoreCase)));
        if (missing > 0)
            log.Add($"import-passwords: {missing} manual account(s) have no password in the file");
        return saved > 0 ? 0 : 3;
    }

    private static string? Value(string[] args, string prefix) =>
        args.FirstOrDefault(arg => arg.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..].Trim('"');

    private static void Write(AppServices services, List<string> log, int code)
    {
        try
        {
            var directory = Path.Combine(services.Home, "logs");
            Directory.CreateDirectory(directory);
            File.AppendAllLines(Path.Combine(directory, "setup.log"),
                log.Prepend($"{DateTimeOffset.Now:O} setup").Append($"exit {code}"));
        }
        catch (IOException)
        {
        }
    }
}
