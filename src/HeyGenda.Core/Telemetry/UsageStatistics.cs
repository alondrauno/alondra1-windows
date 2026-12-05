using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HeyGenda.Core.Ports;

namespace HeyGenda.Core.Telemetry;

/// <summary>Where the choice, the random id and the queue are kept (a file in the app's data folder).</summary>
public interface IUsageStatisticsStore
{
    UsageStatisticsState Load();
    void Save(UsageStatisticsState state);
}

public sealed class UsageStatisticsState
{
    public bool Enabled { get; set; }
    public string? InstallationId { get; set; }
    public List<JsonObject> Queue { get; set; } = [];
}

/// <summary>
/// Sends one batch (POST /v1/telemetry/events). <paramref name="asAccount"/>: with the account's token (events recorded
/// signed in); otherwise without one, also when an account is signed in now (analytics spec §3.2).
/// </summary>
public interface IUsageStatisticsTransport
{
    Task<UsageSendOutcome> SendAsync(JsonObject body, bool asAccount, CancellationToken ct);
}

/// <summary>Accepted, Invalid (refused as invalid: dropped) or Retry (kept for later).</summary>
public enum UsageSendOutcome { Accepted, Invalid, Retry, RateLimited }

/// <summary>One event and its registry values (a subset of heygenda-backend internal/analytics/registry.go).</summary>
public sealed record UsageEvent(string Name, IReadOnlyDictionary<string, object>? Props = null)
{
    public static readonly UsageEvent Enabled = new("telemetry_enabled");
    public static readonly UsageEvent SessionStarted = new("session_started");
    public static readonly UsageEvent TaskCompleted = new("task_completed");
    public static readonly UsageEvent TaskReopened = new("task_reopened");
    public static readonly UsageEvent TaskDeleted = new("task_deleted");
    public static readonly UsageEvent ListCreated = new("list_created");
    public static readonly UsageEvent SharedListJoined = new("shared_list_joined");
    public static readonly UsageEvent RegistrationStarted = new("registration_start");
    /// <summary>A crash (§4 app quality): fatal = the app ended; unhandled = caught by the last-resort handler. No message or stack.</summary>
    public static UsageEvent Crashed(string kind) => new("app_crashed", new Dictionary<string, object> { ["kind"] = kind });
    /// <summary>The explicit conversion (§3.3), recorded signed in: links this installation to the account.</summary>
    public static UsageEvent RegistrationDone(bool newAccount) => new("registration_done", new Dictionary<string, object> { ["kind"] = newAccount ? "new_account" : "existing_account" });

    public static UsageEvent Launched(bool first) => new("app_launched", new Dictionary<string, object> { ["first_launch"] = first });
    /// <summary>view: myday, important, planned, list or other.</summary>
    public static UsageEvent TaskCreated(string view) => new("task_created", new Dictionary<string, object> { ["view"] = view });
    /// <summary>gate: account (guests) or plan (a plan without Plan for me).</summary>
    public static UsageEvent GateShown(string gate) => new("magic_gate_shown", new Dictionary<string, object> { ["gate"] = gate });
    public static UsageEvent GateDismissed(string gate) => new("magic_gate_dismissed", new Dictionary<string, object> { ["gate"] = gate });
    /// <summary>action: sign_in or view_plans.</summary>
    public static UsageEvent GateClicked(string gate, string action) => new("magic_gate_clicked", new Dictionary<string, object> { ["gate"] = gate, ["action"] = action });
    /// <summary>result: saved, discarded or regenerated.</summary>
    public static UsageEvent PlanResult(string result) => new("magic_plan_result", new Dictionary<string, object> { ["result"] = result });
    /// <summary>mode: collaborative, assigned or individual.</summary>
    public static UsageEvent SharedListCreated(string mode) => new("shared_list_created", new Dictionary<string, object> { ["mode"] = mode });
}

/// <summary>
/// Optional usage statistics (analytics spec §3–§6), the same rules as the Web and Android apps: off by default, on only
/// when the person turns them on in Settings; counts of actions with registry values, never content; a random
/// installation id made on opting in and deleted with the queue on opting out; nothing queued before consent; a bounded
/// queue kept for a week, batches of 50, backoff; a batch refused as invalid is dropped, never retried forever.
/// </summary>
public sealed partial class UsageStatistics
{
    private const int MaxQueue = 1000;
    private const int Batch = 50;
    private static readonly TimeSpan SessionIdle = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);

    private readonly IUsageStatisticsStore _store;
    private readonly IUsageStatisticsTransport? _transport;
    private readonly IClock _clock;
    private readonly string _version;
    private readonly bool _schedule;
    private readonly Func<bool> _signedIn;
    private const string AccountFlag = "_account";
    private readonly object _sync = new();
    private readonly SemaphoreSlim _sending = new(1, 1);
    private UsageStatisticsState _state;
    private (string Id, DateTimeOffset At)? _session;
    private bool _timer;
    private TimeSpan _backoff = TimeSpan.Zero;

    /// <param name="schedule">Send on a timer (the app); tests call <see cref="FlushAsync"/> themselves.</param>
    /// <param name="signedIn">Signed in now: recorded events remember it, so what happened before signing in stays a guest's.</param>
    public UsageStatistics(IUsageStatisticsStore store, IUsageStatisticsTransport? transport, IClock clock, string version, bool schedule = true, Func<bool>? signedIn = null)
    {
        _signedIn = signedIn ?? (() => false);
        _store = store;
        _transport = transport;
        _clock = clock;
        _version = SafeVersion(version);
        _schedule = schedule;
        _state = store.Load();
        if (_state.Enabled)
        {
            var cutoff = clock.UtcNow - MaxAge;
            _state.Queue = _state.Queue.Where(e => DateTimeOffset.TryParse(e["occurred_at"]?.GetValue<string>(), out var at) && at > cutoff).ToList();
        }
        else
            _state.Queue = [];
    }

    public bool Enabled { get { lock (_sync) return _state.Enabled; } }

    /// <summary>What is waiting to be sent (tests and diagnostics).</summary>
    public IReadOnlyList<JsonObject> Pending { get { lock (_sync) return _state.Queue.Select(e => (JsonObject)e.DeepClone()).ToList(); } }

    /// <summary>Turns statistics on (a new random installation id) or off (deletes the queue and the id).</summary>
    public void SetEnabled(bool on)
    {
        lock (_sync)
        {
            if (on == _state.Enabled)
                return;
            _state = on ? new UsageStatisticsState { Enabled = true, InstallationId = Guid.NewGuid().ToString() } : new UsageStatisticsState();
            _session = null;
            _store.Save(_state);
        }
        if (on)
        {
            Track(UsageEvent.Enabled);
            Track(UsageEvent.Launched(first: true));
        }
    }

    /// <summary>The current session (written into the crash marker so a fatal crash is counted in its own session).</summary>
    public string? CurrentSessionId { get { lock (_sync) return _state.Enabled ? _session?.Id : null; } }

    /// <summary>
    /// A fatal crash found at start (the marker the crashed process left): recorded with the crashed session and time,
    /// when statistics are on; too old for the server (a week) or without a session, it is not sent.
    /// </summary>
    public void RecordCrash(DateTimeOffset at, string? sessionId)
    {
        lock (_sync)
        {
            if (!_state.Enabled || _state.InstallationId is not { } installation || sessionId is null || _clock.UtcNow - at > MaxAge)
                return;
            var current = _session;
            _session = (sessionId, at);
            Push(installation, UsageEvent.Crashed("fatal"), at);
            _session = current;
        }
        Schedule(TimeSpan.FromSeconds(30));
    }

    /// <summary>Records one event if statistics are on (never otherwise).</summary>
    public void Track(UsageEvent e)
    {
        int count;
        lock (_sync)
        {
            if (!_state.Enabled || _state.InstallationId is not { } installation)
                return;
            var now = _clock.UtcNow;
            if (_session is not { } s || now - s.At >= SessionIdle)
            {
                _session = (Guid.NewGuid().ToString(), now);
                if (e.Name != UsageEvent.SessionStarted.Name)
                    Push(installation, UsageEvent.SessionStarted, now);
            }
            _session = (_session.Value.Id, now);
            Push(installation, e, now);
            count = _state.Queue.Count;
        }
        Schedule(count >= 20 ? TimeSpan.Zero : TimeSpan.FromSeconds(30));
    }

    private void Push(string installation, UsageEvent e, DateTimeOffset now)
    {
        var item = new JsonObject
        {
            ["schema_version"] = 1,
            ["event_id"] = Guid.NewGuid().ToString(),
            ["event_name"] = e.Name,
            ["occurred_at"] = now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture),
            ["installation_id"] = installation,
            ["session_id"] = _session!.Value.Id,
            ["platform"] = "windows",
            ["app_version"] = _version,
        };
        if (e.Props is { Count: > 0 } props)
        {
            var p = new JsonObject();
            foreach (var (key, value) in props)
                p[key] = value switch { bool b => JsonValue.Create(b), int i => JsonValue.Create(i), long l => JsonValue.Create(l), _ => JsonValue.Create(value.ToString()) };
            item["properties"] = p;
        }
        if (_signedIn())
            item[AccountFlag] = true; // local only, removed before sending
        _state.Queue.Add(item);
        if (_state.Queue.Count > MaxQueue)
            _state.Queue.RemoveRange(0, _state.Queue.Count - MaxQueue); // the oldest go first
        _store.Save(_state);
    }

    private void Schedule(TimeSpan delay)
    {
        if (!_schedule || _transport is null)
            return;
        lock (_sync)
        {
            if (_timer || !_state.Enabled)
                return;
            _timer = true;
        }
        var wait = delay > _backoff ? delay : _backoff;
        _ = Task.Run(async () =>
        {
            await Task.Delay(wait).ConfigureAwait(false);
            lock (_sync) _timer = false;
            await FlushAsync().ConfigureAwait(false);
        });
    }

    /// <summary>Sends what is queued, a batch at a time. Failures keep the events for later (bounded); never throws.</summary>
    public async Task FlushAsync(CancellationToken ct = default)
    {
        if (_transport is null)
            return;
        await _sending.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            while (true)
            {
                List<JsonObject> batch;
                bool asAccount;
                lock (_sync)
                {
                    if (!_state.Enabled || _state.Queue.Count == 0)
                        return;
                    // One kind per batch: events recorded as a guest without the account, signed-in ones with it.
                    asAccount = _state.Queue[0].ContainsKey(AccountFlag);
                    var kind = asAccount;
                    batch = _state.Queue.Take(Batch).TakeWhile(e => e.ContainsKey(AccountFlag) == kind).Select(e => (JsonObject)e.DeepClone()).ToList();
                }
                foreach (var e in batch)
                    e.Remove(AccountFlag);
                UsageSendOutcome outcome;
                if (asAccount && !_signedIn())
                    outcome = UsageSendOutcome.Invalid; // signed out since: never relabelled as a guest's; dropped
                else
                {
                    try
                    {
                        outcome = await _transport.SendAsync(new JsonObject { ["events"] = new JsonArray([.. batch]) }, asAccount, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        outcome = UsageSendOutcome.Retry;
                    }
                }
                if (outcome is UsageSendOutcome.Accepted or UsageSendOutcome.Invalid)
                {
                    // Accepted, or refused as invalid: either way these events are done (never retried forever).
                    lock (_sync)
                    {
                        var ids = batch.Select(e => e["event_id"]!.GetValue<string>()).ToHashSet();
                        _state.Queue.RemoveAll(e => ids.Contains(e["event_id"]!.GetValue<string>()));
                        _store.Save(_state);
                    }
                    _backoff = TimeSpan.Zero;
                    continue;
                }
                var next = TimeSpan.FromSeconds(Math.Min(Math.Max(_backoff.TotalSeconds * 2, 30), 30 * 60));
                _backoff = outcome == UsageSendOutcome.RateLimited && next < TimeSpan.FromSeconds(60) ? TimeSpan.FromSeconds(60) : next;
                Schedule(_backoff);
                return;
            }
        }
        finally
        {
            _sending.Release();
        }
    }

    /// <summary>The view a task was added in, as the registry names it.</summary>
    public static string ViewOf(string? smartView) => smartView switch
    {
        "MyDay" => "myday",
        "Important" => "important",
        "Planned" => "planned",
        null => "list",
        _ => "other",
    };

    private static string SafeVersion(string version)
    {
        var v = Unsafe().Replace(version, "-");
        v = v.Length > 32 ? v[..32] : v;
        return v.Length == 0 ? "dev" : v;
    }

    [GeneratedRegex("[^0-9A-Za-z.+-]")]
    private static partial Regex Unsafe();
}

/// <summary>A JSON file in the app's data folder (deleted contents when statistics are turned off).</summary>
/// <summary>
/// The fatal-crash marker: written synchronously by the crashing process (time and session only), read and deleted at
/// the next start.
/// </summary>
public static class CrashMarker
{
    public static void Write(string path, DateTimeOffset at, string? sessionId)
    {
        try
        {
            File.WriteAllText(path, new JsonObject { ["at"] = at.ToString("O"), ["session_id"] = sessionId }.ToJsonString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nothing more can be done while crashing.
        }
    }

    /// <summary>The marker left by a crash, deleted once read (null when there is none).</summary>
    public static (DateTimeOffset At, string? SessionId)? Take(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            var o = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            File.Delete(path);
            return o?["at"]?.GetValue<string>() is { } at && DateTimeOffset.TryParse(at, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var when)
                ? (when, o["session_id"]?.GetValue<string>())
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}

public sealed class FileUsageStatisticsStore(string path) : IUsageStatisticsStore
{
    public UsageStatisticsState Load()
    {
        try
        {
            if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject o)
                return new UsageStatisticsState();
            return new UsageStatisticsState
            {
                Enabled = o["enabled"]?.GetValue<bool>() == true,
                InstallationId = o["installation_id"]?.GetValue<string>(),
                Queue = (o["queue"] as JsonArray)?.OfType<JsonObject>().Select(e => (JsonObject)e.DeepClone()).ToList() ?? [],
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return new UsageStatisticsState();
        }
    }

    public void Save(UsageStatisticsState state)
    {
        try
        {
            if (!state.Enabled)
            {
                File.Delete(path);
                return;
            }
            var o = new JsonObject
            {
                ["enabled"] = true,
                ["installation_id"] = state.InstallationId,
                ["queue"] = new JsonArray([.. state.Queue.Select(e => (JsonNode)e.DeepClone())]),
            };
            File.WriteAllText(path, o.ToJsonString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Statistics are optional: a write that fails loses nothing the person made.
        }
    }
}
