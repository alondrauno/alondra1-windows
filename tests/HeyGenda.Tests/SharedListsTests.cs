using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using HeyGenda.Core.Cloud;
using HeyGenda.Core.Tasks;

namespace HeyGenda.Tests;

/// <summary>Shared lists on Windows (shared lists spec V2.1 §3.7): the API client and the per-mode tick rules.</summary>
public class SharedListsTests
{
    private sealed class Server : HttpMessageHandler
    {
        public List<(string Method, string Path, JsonObject? Body, bool Tenant)> Requests { get; } = [];
        public Func<string, string, string> Answer { get; set; } = (_, _) => "{}";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken)) as JsonObject;
            var path = request.RequestUri!.PathAndQuery;
            Requests.Add((request.Method.Method, path, body, request.Headers.Contains("X-Tenant-ID")));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Answer(request.Method.Method, path), Encoding.UTF8, "application/json") };
        }
    }

    private static (SharedListsClient Client, Server Server) Make()
    {
        var server = new Server();
        var api = new CloudApi(new Uri("http://127.0.0.1:9/"), new MemoryTokens { Access = "a", Refresh = "r" }, server);
        return (new SharedListsClient(api), server);
    }

    [Fact]
    public async Task ParsesListsTasksAndMembers()
    {
        var (client, server) = Make();
        server.Answer = (_, path) => path switch
        {
            "/v1/shared-lists" => """{"lists":[{"id":"l1","name":"Homework","mode":"individual","role":"participant","member_count":4,"seq":7}]}""",
            "/v1/shared-lists/l1" => """{"id":"l1","name":"Homework","mode":"individual","role":"participant","member_count":4,"seq":7,"members":[{"user_id":"t","label":"t***@example.com","role":"owner"},{"user_id":"me","label":"you","email":"me@example.com","role":"participant"}]}""",
            "/v1/shared-lists/l1/tasks" => """{"tasks":[{"id":"a","version":1,"seq":2,"deleted":false,"task":{"title":"Exercise 1"},"state":"not_started","mine":{"state":"in_progress","reason":"Show your working"}},{"id":"b","version":2,"seq":3,"deleted":true}],"seq":3,"has_more":false}""",
            _ => "{}",
        };
        var list = Assert.Single(await client.ListsAsync(CancellationToken.None));
        Assert.Equal(new SharedList("l1", "Homework", SharedMode.Individual, SharedRole.Participant, 4, 7), list);
        var detail = await client.GetAsync("l1", CancellationToken.None);
        Assert.True(detail.Members.Single(m => m.UserId == "me").IsMe);
        Assert.Null(detail.Members.Single(m => m.UserId == "t").Email);
        var task = Assert.Single(await client.TasksAsync("l1", CancellationToken.None)); // the tombstone is left out
        Assert.Equal(SharedState.InProgress, SharedLists.StateFor(SharedMode.Individual, task));
        Assert.Equal("Show your working", task.ReopenReason);
        // Shared lists never send a space header: access is by list membership only.
        Assert.All(server.Requests, r => Assert.False(r.Tenant));
    }

    [Fact]
    public async Task SendsTheModeSpecificFields()
    {
        var (client, server) = Make();
        server.Answer = (_, _) => """{"id":"x","version":1,"seq":1,"deleted":false,"task":{"title":"Milk"},"state":"not_started"}""";
        var together = new SharedList("l", "G", SharedMode.Collaborative, SharedRole.Owner, 1, 1);
        var assigned = together with { Mode = SharedMode.Assigned };
        var individual = together with { Mode = SharedMode.Individual };
        await client.AddTaskAsync(together, " Milk ", "u2", CancellationToken.None);
        await client.AddTaskAsync(assigned, "Bins", "u2", CancellationToken.None);
        await client.AddTaskAsync(individual, "Exercise", null, CancellationToken.None);
        await client.SetStateAsync("l", "x", SharedState.Completed, CancellationToken.None);
        await client.InviteAsync("l", " friend@example.com ", SharedRole.Viewer, CancellationToken.None);
        Assert.Equal("Milk", server.Requests[0].Body!["task"]!["title"]!.GetValue<string>());
        Assert.Null(server.Requests[0].Body!["assignee_user_id"]);
        Assert.Equal("u2", server.Requests[1].Body!["assignee_user_id"]!.GetValue<string>());
        Assert.Equal("all", server.Requests[2].Body!["publish_to"]![0]!.GetValue<string>());
        Assert.Equal(("PUT", "/v1/shared-lists/l/tasks/x/state", "completed"), (server.Requests[3].Method, server.Requests[3].Path, server.Requests[3].Body!["state"]!.GetValue<string>()));
        Assert.Equal("friend@example.com", server.Requests[4].Body!["email"]!.GetValue<string>());
        Assert.Equal("viewer", server.Requests[4].Body!["role"]!.GetValue<string>());
        // Every created task gets its own id, so a retried request cannot create a second task.
        Assert.NotEqual(server.Requests[0].Body!["id"]!.GetValue<string>(), server.Requests[1].Body!["id"]!.GetValue<string>());
    }

    [Fact]
    public void TickRulesFollowThePermissionTable()
    {
        var task = new SharedTask("t", 1, false, "Bins", "", SharedState.NotStarted, "ana", null, null);
        var list = new SharedList("l", "Chores", SharedMode.Assigned, SharedRole.Participant, 3, 1);
        Assert.True(SharedLists.CanTick(list, "ana", task));
        Assert.False(SharedLists.CanTick(list, "ben", task));
        Assert.True(SharedLists.CanTick(list with { Role = SharedRole.Editor }, "ben", task));
        Assert.False(SharedLists.CanTick(list with { Mode = SharedMode.Collaborative, Role = SharedRole.Viewer }, "ana", task));
        Assert.True(SharedLists.CanTick(list with { Mode = SharedMode.Collaborative }, "ben", task));
        // Individual mode: only tasks published to me.
        Assert.False(SharedLists.CanTick(list with { Mode = SharedMode.Individual }, "ana", task));
        Assert.True(SharedLists.CanTick(list with { Mode = SharedMode.Individual }, "ana", task with { MyState = SharedState.NotStarted }));
    }

    [Theory]
    [InlineData("a1l_abc", "a1l_abc")]
    [InlineData("  https://app.alondra1.dev/shared/join#a1l_abc  ", "a1l_abc")]
    public void TakesTheCodeFromALinkOrTheCode(string pasted, string token) => Assert.Equal(token, SharedListsClient.TokenFrom(pasted));

    [Fact]
    public async Task RepeatsAndCommentsFollowTheContract()
    {
        var (client, server) = Make();
        server.Answer = (method, path) => (method, path) switch
        {
            ("GET", "/v1/shared-lists/l/tasks") => """{"tasks":[{"id":"run-20261207","version":1,"seq":5,"deleted":false,"series_id":"run","comment_count":2,"task":{"title":"Run","dueDate":"2026-12-07","recurrence":{"frequency":"Weekly","interval":1,"daysOfWeek":["Monday"]}},"state":"not_started"}],"seq":5,"has_more":false}""",
            ("GET", _) => """{"comments":[{"id":"c1","task_id":"t","kind":"submission","body":"Done","author":"you","mine":true,"created_at":"2026-11-30T09:00:00Z"},{"id":"c2","task_id":"t","kind":"correction","body":"Add a conclusion","author":"coach@example.com","mine":false,"created_at":"2026-11-30T10:00:00Z"}]}""",
            ("POST", _) when path.EndsWith("/comments", StringComparison.Ordinal) => """{"id":"c3","task_id":"t","kind":"comment","body":"Hi","author":"you","mine":true,"created_at":"2026-11-30T11:00:00Z"}""",
            _ => """{"id":"x","version":1,"seq":1,"deleted":false,"task":{"title":"Run"},"state":"not_started"}""",
        };
        var list = new SharedList("l", "Training", SharedMode.Individual, SharedRole.Owner, 3, 1);

        // A task with a due date may repeat; without one, the repeat is not sent (the server would refuse it).
        await client.AddTaskAsync(list, "Run", null, CancellationToken.None, new DateOnly(2026, 12, 7), RecurrenceFrequency.Weekly);
        await client.AddTaskAsync(list, "Read", null, CancellationToken.None, null, RecurrenceFrequency.Weekly);
        var sent = server.Requests[0].Body!["task"]!.AsObject();
        Assert.Equal("2026-12-07", sent["dueDate"]!.GetValue<string>());
        Assert.Equal("Weekly", sent["recurrence"]!["frequency"]!.GetValue<string>());
        Assert.Null(server.Requests[1].Body!["task"]!["recurrence"]);

        var task = Assert.Single(await client.TasksAsync("l", CancellationToken.None));
        Assert.Equal((new DateOnly(2026, 12, 7), "run", 2), (task.DueDate!.Value, task.SeriesId!, task.CommentCount));
        Assert.Equal("Weekly on Mon", Recurrence.Describe(task.Recurrence));

        // Stop repeating sends the same instructions without the rule, against the current version.
        await client.StopRepeatingAsync("l", task, CancellationToken.None);
        var patch = server.Requests[^1];
        Assert.Equal(("PATCH", "/v1/shared-lists/l/tasks/run-20261207"), (patch.Method, patch.Path));
        Assert.Equal(1, patch.Body!["base_version"]!.GetValue<int>());
        Assert.Equal("2026-12-07", patch.Body!["task"]!["dueDate"]!.GetValue<string>());
        Assert.Null(patch.Body!["task"]!["recurrence"]);
        Assert.NotNull(task.Content!["recurrence"]); // the task itself is unchanged

        // Comments: the owner names the participant's thread; kinds and authors are parsed.
        var thread = await client.CommentsAsync("l", "t", "u-ana", CancellationToken.None);
        Assert.Equal("/v1/shared-lists/l/tasks/t/comments?user_id=u-ana", server.Requests[^1].Path);
        Assert.Equal([SharedCommentKind.Submission, SharedCommentKind.Correction], thread.Select(c => c.Kind));
        Assert.True(thread[0].Mine);

        await client.AddCommentAsync("l", "t", " Hi ", submission: false, forUser: "u-ana", CancellationToken.None);
        await client.AddCommentAsync("l", "t", "Done", submission: true, forUser: null, CancellationToken.None);
        var first = server.Requests[^2].Body!;
        var second = server.Requests[^1].Body!;
        Assert.Equal(("Hi", "u-ana"), (first["body"]!.GetValue<string>(), first["user_id"]!.GetValue<string>()));
        Assert.Null(first["kind"]);
        Assert.Equal("submission", second["kind"]!.GetValue<string>());
        Assert.Null(second["user_id"]);
        Assert.NotEqual(first["id"]!.GetValue<string>(), second["id"]!.GetValue<string>());

        await client.AskForCorrectionsAsync("l", "t", "u-ana", new string('x', 600), CancellationToken.None);
        var ask = server.Requests[^1];
        Assert.Equal(("PUT", "/v1/shared-lists/l/tasks/t/state"), (ask.Method, ask.Path));
        Assert.Equal(("in_progress", "u-ana", 500), (ask.Body!["state"]!.GetValue<string>(), ask.Body!["user_id"]!.GetValue<string>(), ask.Body!["reason"]!.GetValue<string>().Length));

        await client.DeleteCommentAsync("l", "t", "c1", CancellationToken.None);
        Assert.Equal(("DELETE", "/v1/shared-lists/l/tasks/t/comments/c1"), (server.Requests[^1].Method, server.Requests[^1].Path));
        Assert.All(server.Requests, r => Assert.False(r.Tenant));
    }

    [Fact]
    public async Task EmailSettingsAndMutingFollowTheContract()
    {
        var (client, server) = Make();
        server.Answer = (method, path) => (method, path) switch
        {
            ("GET", "/v1/shared-lists/notifications") => """{"assigned":true,"feedback":false,"due":true,"digest":"weekly","time_zone":"Europe/Berlin"}""",
            ("GET", "/v1/shared-lists") => """{"lists":[{"id":"l","name":"Chores","mode":"assigned","role":"participant","member_count":2,"seq":1,"muted":true}]}""",
            _ => "{}",
        };
        Assert.Equal(new SharedEmailPrefs(true, false, true, "weekly", "Europe/Berlin"), await client.EmailPrefsAsync(CancellationToken.None));
        await client.SetEmailPrefsAsync(new SharedEmailPrefs(false, true, true, "daily", "Asia/Tokyo"), CancellationToken.None);
        var put = server.Requests[^1];
        Assert.Equal(("PUT", "/v1/shared-lists/notifications"), (put.Method, put.Path));
        Assert.Equal((false, "daily", "Asia/Tokyo"), (put.Body!["assigned"]!.GetValue<bool>(), put.Body!["digest"]!.GetValue<string>(), put.Body!["time_zone"]!.GetValue<string>()));
        Assert.True(Assert.Single(await client.ListsAsync(CancellationToken.None)).Muted);
        await client.SetMutedAsync("l", true, CancellationToken.None);
        Assert.Equal(("PUT", "/v1/shared-lists/l/mute", true), (server.Requests[^1].Method, server.Requests[^1].Path, server.Requests[^1].Body!["muted"]!.GetValue<bool>()));
        // This computer's zone as an IANA name, as the server expects.
        Assert.Matches("^[A-Za-z_+-]+(/[A-Za-z0-9_+-]+)*$", SharedListsClient.LocalTimeZone());
    }
}
