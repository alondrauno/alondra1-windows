using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using Alondra1.Core.Cloud;

namespace Alondra1.Tests;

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
}
