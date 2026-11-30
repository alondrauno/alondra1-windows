using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using Alondra1.App.Cloud;
using Alondra1.Core.Cloud;
using Alondra1.Core.Ports;
using Alondra1.Core.Telemetry;
using Xunit;

namespace Alondra1.Tests;

/// <summary>Optional usage statistics on Windows (analytics spec §3–§6, ANA-04): the Web and Android rules.</summary>
public sealed class UsageStatisticsTests : IDisposable
{
    private sealed class MovingClock(DateTimeOffset start) : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = start;
    }

    private sealed class FakeTransport : IUsageStatisticsTransport
    {
        public List<JsonObject> Sent { get; } = [];
        public List<bool> AsAccount { get; } = [];
        public UsageSendOutcome Answer { get; set; } = UsageSendOutcome.Accepted;
        public Task<UsageSendOutcome> SendAsync(JsonObject body, bool asAccount, CancellationToken ct)
        {
            Sent.Add(body);
            AsAccount.Add(asAccount);
            return Task.FromResult(Answer);
        }
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "alondra1-usage-" + Guid.NewGuid().ToString("N"));
    private readonly MovingClock _clock = new(new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeTransport _transport = new();

    public UsageStatisticsTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string FilePath => Path.Combine(_dir, "usage-statistics.json");
    private bool _signedIn;
    private UsageStatistics Make() => new(new FileUsageStatisticsStore(FilePath), _transport, _clock, "1.4.0 (dev)", schedule: false, signedIn: () => _signedIn);
    private static List<string> Names(UsageStatistics u) => u.Pending.Select(e => e["event_name"]!.GetValue<string>()).ToList();

    [Fact]
    public void Off_by_default_nothing_is_queued_or_written()
    {
        var u = Make();
        u.Track(UsageEvent.TaskCreated("myday"));
        Assert.Empty(u.Pending);
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void Turning_on_makes_a_random_id_and_records_registry_values_only()
    {
        var u = Make();
        u.SetEnabled(true);
        u.Track(UsageEvent.TaskCreated("list"));
        Assert.Equal(["session_started", "telemetry_enabled", "app_launched", "task_created"], Names(u));
        var e = u.Pending[^1];
        Assert.Equal("windows", e["platform"]!.GetValue<string>());
        Assert.Equal("1.4.0--dev-", e["app_version"]!.GetValue<string>());
        Assert.Equal("list", e["properties"]!["view"]!.GetValue<string>());
        Assert.Equal("2026-11-30T09:00:00Z", e["occurred_at"]!.GetValue<string>());
        Assert.True(Guid.TryParse(e["installation_id"]!.GetValue<string>(), out _));
        Assert.Equal(["schema_version", "event_id", "event_name", "occurred_at", "installation_id", "session_id", "platform", "app_version", "properties"],
            e.Select(p => p.Key).ToArray());
    }

    [Fact]
    public async Task Accepted_and_invalid_batches_are_done_retry_keeps_them()
    {
        var u = Make();
        u.SetEnabled(true);
        _transport.Answer = UsageSendOutcome.Retry;
        await u.FlushAsync();
        Assert.Equal(3, u.Pending.Count);
        _transport.Answer = UsageSendOutcome.Accepted;
        await u.FlushAsync();
        Assert.Empty(u.Pending);
        u.Track(UsageEvent.TaskCompleted);
        _transport.Answer = UsageSendOutcome.Invalid;
        await u.FlushAsync();
        Assert.Empty(u.Pending);
    }

    [Fact]
    public async Task More_than_fifty_go_in_several_batches()
    {
        var u = Make();
        u.SetEnabled(true);
        for (var i = 0; i < 60; i++)
            u.Track(UsageEvent.TaskCompleted);
        await u.FlushAsync();
        Assert.Equal([50, 13], _transport.Sent.Select(b => b["events"]!.AsArray().Count).ToArray());
    }

    [Fact]
    public void Turning_off_deletes_the_queue_the_id_and_the_file()
    {
        var u = Make();
        u.SetEnabled(true);
        Assert.True(File.Exists(FilePath));
        u.SetEnabled(false);
        Assert.Empty(u.Pending);
        Assert.False(File.Exists(FilePath));
        u.Track(UsageEvent.TaskDeleted);
        Assert.Empty(u.Pending);
    }

    [Fact]
    public void A_new_session_after_thirty_idle_minutes()
    {
        var u = Make();
        u.SetEnabled(true);
        _clock.UtcNow += TimeSpan.FromMinutes(10);
        u.Track(UsageEvent.TaskCompleted);
        _clock.UtcNow += TimeSpan.FromMinutes(31);
        u.Track(UsageEvent.TaskCompleted);
        Assert.Equal(2, u.Pending.Select(e => e["session_id"]!.GetValue<string>()).Distinct().Count());
    }

    [Fact]
    public void The_queue_survives_a_restart_but_not_a_week()
    {
        Make().SetEnabled(true);
        Assert.Equal(3, Make().Pending.Count);
        _clock.UtcNow += TimeSpan.FromDays(8);
        Assert.Empty(Make().Pending);
    }

    [Fact]
    public async Task Before_signing_in_stays_a_guests_and_the_sign_in_goes_with_the_account()
    {
        var u = Make();
        u.SetEnabled(true);
        u.Track(UsageEvent.TaskCreated("myday"));
        u.Track(UsageEvent.RegistrationStarted);
        _signedIn = true;
        u.Track(UsageEvent.RegistrationDone(newAccount: true));
        await u.FlushAsync();
        Assert.Equal([false, true], _transport.AsAccount.ToArray());
        string[] Names(JsonObject b) => b["events"]!.AsArray().Select(e => e!["event_name"]!.GetValue<string>()).ToArray();
        Assert.Equal(["session_started", "telemetry_enabled", "app_launched", "task_created", "registration_start"], Names(_transport.Sent[0]));
        Assert.Equal(["registration_done"], Names(_transport.Sent[1]));
        Assert.Equal("new_account", _transport.Sent[1]["events"]![0]!["properties"]!["kind"]!.GetValue<string>());
        Assert.DoesNotContain("\"_account\"", string.Join("", _transport.Sent.Select(b => b.ToJsonString())));
    }

    [Fact]
    public async Task Signed_in_events_are_dropped_after_signing_out_not_relabelled()
    {
        _signedIn = true;
        var u = Make();
        u.SetEnabled(true);
        _signedIn = false;
        await u.FlushAsync();
        Assert.Empty(_transport.Sent);
        Assert.Empty(u.Pending);
    }

    [Fact]
    public void A_fatal_crash_is_counted_at_the_next_start_in_its_own_session_and_time()
    {
        var u = Make();
        Assert.Null(u.CurrentSessionId); // off: nothing to remember
        u.SetEnabled(true);
        var crashedSession = u.CurrentSessionId!;
        var crashedAt = _clock.UtcNow;
        var marker = Path.Combine(_dir, "crash-marker.json");
        CrashMarker.Write(marker, crashedAt, crashedSession);

        _clock.UtcNow += TimeSpan.FromHours(3); // the next start
        var next = Make();
        var found = CrashMarker.Take(marker);
        Assert.False(File.Exists(marker));
        Assert.NotNull(found);
        next.RecordCrash(found.Value.At, found.Value.SessionId);
        var crash = next.Pending.Single(e => e["event_name"]!.GetValue<string>() == "app_crashed");
        Assert.Equal(crashedSession, crash["session_id"]!.GetValue<string>());
        Assert.Equal("2026-11-30T09:00:00Z", crash["occurred_at"]!.GetValue<string>());
        Assert.Equal("fatal", crash["properties"]!["kind"]!.GetValue<string>());
        Assert.Null(CrashMarker.Take(marker));
    }

    [Fact]
    public void A_crash_older_than_a_week_or_while_off_is_not_counted()
    {
        var u = Make();
        u.RecordCrash(_clock.UtcNow, Guid.NewGuid().ToString());
        Assert.Empty(u.Pending);
        u.SetEnabled(true);
        u.RecordCrash(_clock.UtcNow - TimeSpan.FromDays(8), Guid.NewGuid().ToString());
        Assert.DoesNotContain(u.Pending, e => e["event_name"]!.GetValue<string>() == "app_crashed");
    }

    [Theory]
    [InlineData("MyDay", "myday")]
    [InlineData("Planned", "planned")]
    [InlineData(null, "list")]
    [InlineData("All", "other")]
    public void The_view_of_a_new_task(string? smart, string expected) => Assert.Equal(expected, UsageStatistics.ViewOf(smart));

    private sealed class Recorder(HttpStatusCode status) : HttpMessageHandler
    {
        public List<(string Path, string? Auth)> Requests { get; } = [];
        public HttpStatusCode Status { get; set; } = status;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString()));
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent("""{"accepted":1,"duplicates":0,"rejected":[]}""", System.Text.Encoding.UTF8, "application/json") });
        }
    }

    [Fact]
    public async Task Guests_send_without_a_token_accounts_with_theirs_refusals_and_outages_are_told_apart()
    {
        var tokens = new MemoryTokens();
        var server = new Recorder(HttpStatusCode.OK);
        var transport = new CloudUsageTransport(new CloudAccount(new CloudApi(new Uri("http://127.0.0.1:9/"), tokens, server), null!));
        Assert.Equal(UsageSendOutcome.Accepted, await transport.SendAsync(new JsonObject { ["events"] = new JsonArray() }, false, CancellationToken.None));
        Assert.Equal(("/v1/telemetry/events", (string?)null), server.Requests[^1]);
        tokens.Access = "token";
        tokens.Refresh = "refresh";
        await transport.SendAsync(new JsonObject(), true, CancellationToken.None);
        Assert.Equal("Bearer token", server.Requests[^1].Auth);
        await transport.SendAsync(new JsonObject(), false, CancellationToken.None); // recorded as a guest: no token
        Assert.Null(server.Requests[^1].Auth);
        server.Status = HttpStatusCode.BadRequest;
        Assert.Equal(UsageSendOutcome.Invalid, await transport.SendAsync(new JsonObject(), false, CancellationToken.None));
        server.Status = HttpStatusCode.TooManyRequests;
        Assert.Equal(UsageSendOutcome.RateLimited, await transport.SendAsync(new JsonObject(), false, CancellationToken.None));
        server.Status = HttpStatusCode.ServiceUnavailable;
        Assert.Equal(UsageSendOutcome.Retry, await transport.SendAsync(new JsonObject(), false, CancellationToken.None));
    }
}
