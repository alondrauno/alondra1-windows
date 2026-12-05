using System.Text.Json;
using System.Text.Json.Nodes;

namespace HeyGenda.Core.Features;

// Todo-first desktop (HEYGenda desktop optional modules spec): To-do is always on; Mail and Notes are optional modules,
// off on a new installation or a new Windows user until chosen in setup or in Settings → Features. The choice is local
// to this Windows user and this installation: it is never synced and never read from the cloud.

/// <summary>The optional desktop modules. To-do is not one of them: nothing can turn it off.</summary>
public enum OptionalModule { Mail, Notes }

/// <summary>Where the current choice came from.</summary>
public enum FeatureOrigin
{
    /// <summary>Nothing was chosen: To-do only.</summary>
    Default,
    /// <summary>Chosen in setup (Choose your features) or with the silent-install /MODULES= option.</summary>
    Installer,
    /// <summary>Decided once for a profile of an earlier version, from what was in use there.</summary>
    Migration,
    /// <summary>Changed in Settings → Features.</summary>
    Settings,
    /// <summary>The saved choice could not be read; To-do only until the user chooses again.</summary>
    Recovered,
    /// <summary>For this run only (sample data and snapshot runs); never saved.</summary>
    Session,
}

/// <summary>Which optional modules are on. To-do has no flag: it is always on.</summary>
public sealed record FeatureState(bool Mail, bool Notes, FeatureOrigin Origin)
{
    public static FeatureState TodoOnly(FeatureOrigin origin = FeatureOrigin.Default) => new(false, false, origin);

    public bool IsOn(OptionalModule module) => module == OptionalModule.Mail ? Mail : Notes;

    public FeatureState With(OptionalModule module, bool on, FeatureOrigin origin) =>
        module == OptionalModule.Mail ? this with { Mail = on, Origin = origin } : this with { Notes = on, Origin = origin };

    /// <summary>The modules as the installer option and the diagnostics flag name them ("todo", "mail", "notes").</summary>
    public string ModuleList => string.Join(",", new[] { "todo", Mail ? "mail" : null, Notes ? "notes" : null }.OfType<string>());
}

/// <summary>What an earlier version left in this profile: used once, when it has no saved choice yet (spec §9).</summary>
/// <param name="ExistingProfile">The data folder held settings or databases before this start.</param>
/// <param name="MailAccounts">Configured mail accounts (a mail account is evidence that Mail is used).</param>
/// <param name="Notes">Standalone notes, including notes in Trash (the count only; no content is read).</param>
public sealed record FeatureEvidence(bool ExistingProfile, int MailAccounts, int Notes);

/// <summary>
/// The file format (features.json and the installer's installer-features.json). Reading is strict: anything that is
/// not a clear choice gives null, so a damaged or unexpected file never turns a module on.
/// </summary>
public static class FeatureFile
{
    public const int SchemaVersion = 1;
    public const string FileName = "features.json";
    public const string InstallerFileName = "installer-features.json";

    /// <summary>A larger file is not a feature choice (and is not read).</summary>
    public const int MaxBytes = 4096;

    public static string Serialize(FeatureState state, DateTimeOffset updated)
    {
        var json = new JsonObject
        {
            ["schemaVersion"] = SchemaVersion,
            ["modules"] = new JsonObject { ["todo"] = true, ["mail"] = state.Mail, ["notes"] = state.Notes },
            ["origin"] = JsonNamingPolicy.CamelCase.ConvertName(state.Origin.ToString()),
            ["updatedUtc"] = updated.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
        };
        return json.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>
    /// The choice in a file, or null when the text is not one. Later schema versions are read for the same keys (an
    /// earlier app after a downgrade keeps the user's choice); a module without a value is off.
    /// </summary>
    public static FeatureState? Parse(string? text, FeatureOrigin fallbackOrigin)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxBytes)
            return null;
        try
        {
            if (JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { MaxDepth = 8 }) is not JsonObject root
                || root["schemaVersion"] is not JsonValue version || !version.TryGetValue<int>(out var schema) || schema < 1
                || root["modules"] is not JsonObject modules)
                return null;
            // A module that is not named is off; a named one needs true or false (null, strings and numbers are not a choice).
            bool? Flag(string key) => !modules.TryGetPropertyValue(key, out var node) ? false
                : node is JsonValue value && value.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? value.GetValue<bool>()
                : null;
            if (Flag("mail") is not { } mail || Flag("notes") is not { } notes || Flag("todo") is null)
                return null;
            var origin = root["origin"] is JsonValue o && o.GetValueKind() == JsonValueKind.String
                && Enum.TryParse<FeatureOrigin>(o.GetValue<string>(), ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
                ? parsed : fallbackOrigin;
            return new FeatureState(mail, notes, origin);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// A module list as the silent-install option /MODULES= and the --features= diagnostics flag give it: "todo",
    /// "mail", "notes", separated by commas; empty means To-do only. Null when a name is unknown.
    /// </summary>
    public static FeatureState? ParseModuleList(string? list, FeatureOrigin origin)
    {
        var mail = false;
        var notes = false;
        foreach (var part in (list ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "todo": break;
                case "mail": mail = true; break;
                case "notes": notes = true; break;
                default: return null;
            }
        }

        return new FeatureState(mail, notes, origin);
    }
}

/// <summary>The result of reading the saved choice.</summary>
/// <param name="State">The saved choice, or null when there is none.</param>
/// <param name="Unreadable">A file was there but gave no valid choice.</param>
/// <param name="SetAside">The unreadable file was moved to features.json.invalid, so a new choice may be saved. False when
/// it could not be read at all (for example locked): it is then left alone and nothing is saved over it.</param>
public sealed record FeatureLoad(FeatureState? State, bool Unreadable, bool SetAside = false);

/// <summary>
/// features.json in the app's data folder (%LOCALAPPDATA%, so per Windows user). Saved atomically (a temporary file
/// replaces the old one) under a lock file, so two app windows starting together never leave a half-written file.
/// </summary>
public sealed class FeatureStore
{
    private readonly string _folder;

    public FeatureStore(string folder) => _folder = folder;

    public string FilePath => Path.Combine(_folder, FeatureFile.FileName);
    public string InstallerPath => Path.Combine(_folder, FeatureFile.InstallerFileName);
    public string InvalidPath => FilePath + ".invalid";

    public FeatureLoad Load()
    {
        string text;
        try
        {
            var info = new FileInfo(FilePath);
            if (!info.Exists)
                return new(null, false);
            text = info.Length > FeatureFile.MaxBytes ? "" : File.ReadAllText(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(null, true);
        }

        if (FeatureFile.Parse(text, FeatureOrigin.Settings) is { } state)
            return new(state, false);
        return new(null, true, Keep(FilePath, InvalidPath));
    }

    /// <summary>The choice setup left for this user, removed once read. Null when there is none or it is invalid.</summary>
    public FeatureState? TakeInstallerChoice(out bool invalid)
    {
        invalid = false;
        if (!File.Exists(InstallerPath))
            return null;
        FeatureState? state = null;
        try
        {
            var info = new FileInfo(InstallerPath);
            state = info.Length > FeatureFile.MaxBytes ? null : FeatureFile.Parse(File.ReadAllText(InstallerPath), FeatureOrigin.Installer);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        invalid = state is null;
        try
        {
            File.Delete(InstallerPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return state is null ? null : state with { Origin = FeatureOrigin.Installer };
    }

    /// <summary>Saves the choice. False when it could not be written (the previous file is then unchanged).</summary>
    public bool Save(FeatureState state, DateTimeOffset now)
    {
        var temp = Path.Combine(_folder, $"{FeatureFile.FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(_folder);
            using var gate = Lock();
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(FeatureFile.Serialize(state, now));
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, FilePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
            }

            return false;
        }
    }

    private FileStream Lock()
    {
        var path = Path.Combine(_folder, "features.lock");
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            // Another start holds the lock, or its lock file is being removed (access denied until it is gone).
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 40)
            {
                Thread.Sleep(50);
            }
        }
    }

    private static bool Keep(string path, string copy)
    {
        try
        {
            File.Move(path, copy, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>Decides the modules at startup, before any navigation or optional service exists (spec MOD-01, MOD-02, §9).</summary>
public static class FeatureBootstrap
{
    /// <summary>
    /// 1. A saved choice wins, also over a setup choice (an update, repair or reinstall never reapplies defaults or setup).
    /// 2. A saved file that cannot be read: To-do only, the file kept, the user asked again in Settings → Features.
    ///    A file that cannot be opened at all is left alone: To-do only for this run, and the next start reads it again.
    /// 3. A setup choice for this user (a new installation): exactly the chosen modules.
    /// 4. Otherwise, once: modules with evidence of use in an earlier version stay on, everything else is off. A new
    ///    profile has no evidence, so it gets To-do only. The result is saved, so this never runs twice.
    /// </summary>
    public static FeatureState Resolve(FeatureStore store, Func<FeatureEvidence> evidence, DateTimeOffset now)
    {
        var saved = store.Load();
        var installer = store.TakeInstallerChoice(out _);
        if (saved.State is { } state)
            return state;
        if (saved.Unreadable && !saved.SetAside)
            return FeatureState.TodoOnly(FeatureOrigin.Recovered);
        FeatureState chosen;
        if (saved.Unreadable)
            chosen = FeatureState.TodoOnly(FeatureOrigin.Recovered);
        else if (installer is not null)
            chosen = installer;
        else
        {
            var found = evidence();
            var mail = found.MailAccounts > 0;
            var notes = found.Notes > 0;
            chosen = new FeatureState(mail, notes, found.ExistingProfile || mail || notes ? FeatureOrigin.Migration : FeatureOrigin.Default);
        }

        store.Save(chosen, now);
        return chosen;
    }
}

/// <summary>The modules in effect while the app runs. Changes are saved first and applied only when saved.</summary>
public sealed class FeatureService
{
    private readonly FeatureStore? _store;
    private readonly Func<DateTimeOffset> _now;

    /// <param name="store">Null for a run that must not save (sample data and snapshot runs).</param>
    public FeatureService(FeatureState initial, FeatureStore? store, Func<DateTimeOffset> now)
    {
        State = initial;
        _store = store;
        _now = now;
    }

    public FeatureState State { get; private set; }
    public bool Mail => State.Mail;
    public bool Notes => State.Notes;

    /// <summary>The choice could not be read at startup and To-do only is in effect (Settings → Features says so).</summary>
    public bool Recovered => State.Origin == FeatureOrigin.Recovered;

    /// <summary>Raised after a module was turned on or off.</summary>
    public event Action<OptionalModule, bool>? Changed;

    /// <summary>Turns a module on or off for this Windows user. False when the choice could not be saved (nothing changed).</summary>
    public bool Set(OptionalModule module, bool on)
    {
        if (State.IsOn(module) == on && State.Origin != FeatureOrigin.Recovered)
            return true;
        var next = State.With(module, on, _store is null ? FeatureOrigin.Session : FeatureOrigin.Settings);
        if (_store is not null && !_store.Save(next, _now()))
            return false;
        var changed = State.IsOn(module) != on;
        State = next;
        if (changed)
            Changed?.Invoke(module, on);
        return true;
    }
}
