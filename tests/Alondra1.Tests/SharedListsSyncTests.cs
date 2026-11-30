using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using Alondra1.Core.Cloud;

namespace Alondra1.Tests;

/// <summary>
/// Shared lists offline on Windows (shared lists spec V2.1 §3.5): this device's copy opens offline, queued ticks, tasks
/// and comments are sent in order, refusals are dropped with a notice, and lists the account lost leave the device.
/// </summary>
public class SharedListsSyncTests
{
    private sealed class Server : HttpMessageHandler
    {
        public bool Online { get; set; } = true;
        public bool Member { get; set; } = true;
        public bool Portal { get; set; }
        public HashSet<string> Refuse { get; } = [];
        public List<JsonObject> Tasks { get; } = [];
        public List<JsonObject> Comments { get; } = [];
        public List<string> Calls { get; } = [];
        public long Seq { get; set; } = 1;

        private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
            new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        private static HttpResponseMessage NotFound() => Json(HttpStatusCode.NotFound, """{"error":{"code":"NOT_FOUND","message":"No such shared list or item."}}""");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!Online)
                throw new HttpRequestException("offline");
            var path = request.RequestUri!.PathAndQuery;
            var method = request.Method.Method;
            if (Portal)
                return Json(HttpStatusCode.OK, "{}"); // a Wi-Fi sign-in page or a proxy answering in the server's place
            Calls.Add($"{method} {path}");
            var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken)) as JsonObject;
            if (path == "/v1/shared-lists")
                return Json(HttpStatusCode.OK, Member ? """{"lists":[{"id":"l1","name":"Groceries","mode":"collaborative","role":"editor","member_count":2,"seq":1}]}""" : """{"lists":[]}""");
            if (!Member)
                return NotFound();
            var p = path.Replace("/v1/shared-lists/l1", "", StringComparison.Ordinal);
            if (p == "")
                return Json(HttpStatusCode.OK, """{"id":"l1","name":"Groceries","mode":"collaborative","role":"editor","member_count":2,"seq":1,"members":[{"user_id":"me","label":"you","role":"editor"}]}""");
            if (p.StartsWith("/tasks?after=", StringComparison.Ordinal))
            {
                var after = long.Parse(p.Split('=')[1], System.Globalization.CultureInfo.InvariantCulture);
                var changed = new JsonArray(Tasks.Where(t => long.Parse(t["seq"]!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture) > after).Select(t => (JsonNode)t.DeepClone()).ToArray());
                return Json(HttpStatusCode.OK, new JsonObject { ["tasks"] = changed, ["seq"] = Seq, ["has_more"] = false }.ToJsonString());
            }

            if (p == "/progress")
                return Json(HttpStatusCode.OK, """{"completed":0,"total":0,"participants":[]}""");
            if (p == "/tasks" && method == "POST")
            {
                var t = new JsonObject { ["id"] = body!["id"]!.GetValue<string>(), ["version"] = 1, ["deleted"] = false, ["seq"] = ++Seq, ["state"] = "not_started", ["task"] = body["task"]!.DeepClone() };
                Tasks.Add(t);
                return Json(HttpStatusCode.Created, t.ToJsonString());
            }

            if (p.EndsWith("/state", StringComparison.Ordinal))
            {
                var id = p.Split('/')[2];
                if (Refuse.Contains(id))
                    return Json(HttpStatusCode.Forbidden, """{"error":{"code":"FORBIDDEN","message":"Your role in this list does not allow this."}}""");
                if (Tasks.FirstOrDefault(x => x["id"]!.GetValue<string>() == id) is not { } t)
                    return NotFound();
                t["state"] = body!["state"]!.GetValue<string>();
                t["seq"] = ++Seq;
                return Json(HttpStatusCode.OK, t.ToJsonString());
            }

            if (p.Contains("/comments", StringComparison.Ordinal) && method == "POST")
            {
                var c = new JsonObject { ["id"] = body!["id"]!.GetValue<string>(), ["kind"] = "comment", ["body"] = body["body"]!.GetValue<string>(), ["author"] = "you", ["mine"] = true, ["created_at"] = "2026-11-30T12:00:00Z" };
                Comments.Add(c);
                return Json(HttpStatusCode.Created, c.ToJsonString());
            }

            if (p.Contains("/comments", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, new JsonObject { ["comments"] = new JsonArray(Comments.Select(c => (JsonNode)c.DeepClone()).ToArray()) }.ToJsonString());
            return NotFound();
        }

        public void Add(string id, string title) =>
            Tasks.Add(new JsonObject { ["id"] = id, ["version"] = 1, ["deleted"] = false, ["seq"] = 1, ["state"] = "not_started", ["task"] = new JsonObject { ["title"] = title } });
    }

    private static (SharedListsSync Sync, Server Server, MemorySharedListsCacheStore Store) Make(MemorySharedListsCacheStore? store = null, Server? server = null)
    {
        server ??= new Server();
        store ??= new MemorySharedListsCacheStore();
        var api = new CloudApi(new Uri("http://127.0.0.1:9/"), new MemoryTokens { Access = "a", Refresh = "r" }, server);
        return (new SharedListsSync(api, store, "acct", () => new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero)), server, store);
    }

    private static readonly SharedList Groceries = new("l1", "Groceries", SharedMode.Collaborative, SharedRole.Editor, 2, 1);

    [Fact]
    public async Task TheCopyOpensOfflineAndQueuedChangesAreSentInOrder()
    {
        var (sync, server, store) = Make();
        server.Add("milk", "Milk");
        await sync.RefreshListsAsync(CancellationToken.None);
        await sync.RefreshListAsync("l1", CancellationToken.None);

        // Offline, and the window is opened again from the saved copy (a new instance over the same protected store).
        server.Online = false;
        var (offline, _, _) = Make(store, server);
        Assert.Equal(["Groceries"], (await offline.RefreshListsAsync(CancellationToken.None)).Select(l => l.Name));
        Assert.True(offline.Offline);
        await offline.SetStateAsync("l1", "milk", SharedState.Completed, CancellationToken.None);
        var breadId = await offline.AddTaskAsync("l1", SharedListsClient.TaskBody(Groceries, "Bread", null), CancellationToken.None);
        await offline.AddCommentAsync("l1", "milk", "", "Oat milk please", submission: false, CancellationToken.None);
        Assert.Equal(3, await offline.PendingAsync(CancellationToken.None));

        var copy = (await offline.ListAsync("l1", CancellationToken.None))!;
        Assert.Equal([("Milk", SharedState.Completed), ("Bread", SharedState.NotStarted)], copy.Tasks.Select(t => (t.Title, t.State!.Value)));
        Assert.Equal(new[] { "milk", breadId }.ToHashSet(), copy.PendingTaskIds.ToHashSet());
        Assert.Equal((1, 2), (copy.Progress!.Completed, copy.Progress.Total));
        var thread = (await offline.ThreadAsync("l1", "milk", "", CancellationToken.None))!;
        Assert.True(Assert.Single(thread).Pending);

        // Back online (the window opened again) the queue goes first, in order, then the refreshed copy shows the server's state.
        server.Online = true;
        server.Calls.Clear();
        var (online, server2, _) = Make(store, server);
        var synced = (await online.RefreshListAsync("l1", CancellationToken.None))!;
        Assert.Equal(["PUT /v1/shared-lists/l1/tasks/milk/state", "POST /v1/shared-lists/l1/tasks", "POST /v1/shared-lists/l1/tasks/milk/comments"],
            server2.Calls.Where(c => !c.StartsWith("GET", StringComparison.Ordinal)));
        Assert.Equal(0, await online.PendingAsync(CancellationToken.None));
        Assert.Empty(synced.PendingTaskIds);
        Assert.Equal([("milk", SharedState.Completed), (breadId, SharedState.NotStarted)], synced.Tasks.Select(t => (t.Id, t.State!.Value)));
        Assert.Single(server2.Comments);
    }

    [Fact]
    public async Task OnlyTheLastTickWaitsAndARefusedChangeIsDroppedWithANotice()
    {
        var (sync, server, _) = Make();
        server.Add("bins", "Bins");
        await sync.RefreshListAsync("l1", CancellationToken.None);
        server.Online = false;
        await sync.SetStateAsync("l1", "bins", SharedState.Completed, CancellationToken.None);
        await sync.SetStateAsync("l1", "bins", SharedState.InProgress, CancellationToken.None);
        Assert.Equal(1, await sync.PendingAsync(CancellationToken.None));

        server.Online = true;
        server.Refuse.Add("bins"); // the role changed to viewer meanwhile
        var after = (await sync.RefreshListAsync("l1", CancellationToken.None))!;
        Assert.Equal(0, await sync.PendingAsync(CancellationToken.None));
        Assert.Equal(SharedState.NotStarted, after.Tasks.Single().State);
        Assert.Equal(["Your tick on “Bins” was not applied: Your role in this list does not allow this."], await sync.NoticesAsync(CancellationToken.None));
        await sync.DismissNoticesAsync(CancellationToken.None);
        Assert.Empty(await sync.NoticesAsync(CancellationToken.None));
    }

    [Fact]
    public async Task AListTheAccountLostLeavesTheDevice()
    {
        var (sync, server, store) = Make();
        server.Add("milk", "Milk");
        await sync.RefreshListsAsync(CancellationToken.None);
        await sync.RefreshListAsync("l1", CancellationToken.None);
        await sync.RefreshThreadAsync("l1", "milk", "", CancellationToken.None);
        server.Member = false; // removed from the list
        Assert.Empty(await sync.RefreshListsAsync(CancellationToken.None));
        Assert.Null(await sync.ListAsync("l1", CancellationToken.None));
        Assert.DoesNotContain("Milk", store.Documents["acct"], StringComparison.Ordinal);
        Assert.Null(await sync.RefreshListAsync("l1", CancellationToken.None));
    }

    [Fact]
    public async Task TheChangeCursorBringsOnlyChangesAndRemovesDeletedTasks()
    {
        var (sync, server, _) = Make();
        server.Add("a", "A");
        server.Add("b", "B");
        await sync.RefreshListAsync("l1", CancellationToken.None);
        server.Tasks[1] = new JsonObject { ["id"] = "b", ["version"] = 2, ["deleted"] = true, ["seq"] = ++server.Seq };
        server.Calls.Clear();
        var after = (await sync.RefreshListAsync("l1", CancellationToken.None))!;
        Assert.Contains("GET /v1/shared-lists/l1/tasks?after=1", server.Calls);
        Assert.Equal(["a"], after.Tasks.Select(t => t.Id));
    }

    [Fact]
    public async Task SigningOutDeletesTheCopy()
    {
        var (sync, _, store) = Make();
        await sync.RefreshListsAsync(CancellationToken.None);
        Assert.True(store.Documents.ContainsKey("acct"));
        await sync.DestroyAsync(CancellationToken.None);
        Assert.False(store.Documents.ContainsKey("acct"));
    }

    [Fact]
    public async Task TheProtectedFileIsPerAccountAndUnreadableAsText()
    {
        var dir = Path.Combine(Path.GetTempPath(), "a1-shared-" + Guid.NewGuid().ToString("N"));
        var cache = new Alondra1.Persistence.DpapiSharedListsCache(dir);
        await cache.SaveAsync("acct-1", """{"lists":[{"name":"Secret groceries"}]}""", CancellationToken.None);
        Assert.Equal("""{"lists":[{"name":"Secret groceries"}]}""", await cache.LoadAsync("acct-1", CancellationToken.None));
        Assert.Null(await cache.LoadAsync("acct-2", CancellationToken.None));
        var file = Assert.Single(Directory.GetFiles(dir));
        Assert.DoesNotContain("Secret", Encoding.UTF8.GetString(await File.ReadAllBytesAsync(file)), StringComparison.Ordinal);
        Assert.DoesNotContain("acct-1", Path.GetFileName(file), StringComparison.Ordinal);
        await cache.DeleteAsync("acct-1", CancellationToken.None);
        Assert.Empty(Directory.GetFiles(dir));
        Directory.Delete(dir);
    }

    [Fact]
    public async Task AnAnswerThatIsNotTheServersNeverEmptiesTheCopy()
    {
        var (sync, server, _) = Make();
        server.Add("milk", "Milk");
        await sync.RefreshListsAsync(CancellationToken.None);
        await sync.RefreshListAsync("l1", CancellationToken.None);
        server.Portal = true;
        Assert.Equal(["l1"], (await sync.RefreshListsAsync(CancellationToken.None)).Select(l => l.Id));
        Assert.True(sync.Offline);
        Assert.Equal("Milk", (await sync.RefreshListAsync("l1", CancellationToken.None))!.Tasks.Single().Title);
    }
}
