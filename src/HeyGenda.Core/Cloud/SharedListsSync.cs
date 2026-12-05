using System.Globalization;
using System.Net.Http;
using System.Text.Json.Nodes;

namespace HeyGenda.Core.Cloud;

/// <summary>Where this device keeps an account's shared lists: one protected document per account (DPAPI in the app).</summary>
public interface ISharedListsCacheStore
{
    Task<string?> LoadAsync(string accountId, CancellationToken ct);
    Task SaveAsync(string accountId, string document, CancellationToken ct);
    Task DeleteAsync(string accountId, CancellationToken ct);
}

public sealed class MemorySharedListsCacheStore : ISharedListsCacheStore
{
    public Dictionary<string, string> Documents { get; } = [];
    public Task<string?> LoadAsync(string accountId, CancellationToken ct) => Task.FromResult(Documents.GetValueOrDefault(accountId));
    public Task SaveAsync(string accountId, string document, CancellationToken ct) { Documents[accountId] = document; return Task.CompletedTask; }
    public Task DeleteAsync(string accountId, CancellationToken ct) { Documents.Remove(accountId); return Task.CompletedTask; }
}

/// <summary>One shared list as this device has it: the server's copy with queued changes laid over it.</summary>
public sealed record SharedListCopy(SharedListDetail Detail, IReadOnlyList<SharedTask> Tasks, SharedProgress? Progress,
    IReadOnlyList<SharedInvite> Invites, DateTimeOffset SyncedAt, IReadOnlySet<string> PendingTaskIds);

/// <summary>
/// Shared lists kept on this device (shared lists spec V2.1 §3.5), the same rules as the Web app (heygenda-web
/// src/store/shared.ts): the lists, their tasks, people, progress and opened comment threads are cached per account so
/// they can be read offline; ticks, new tasks and comments made offline wait in a queue and are sent in order when the
/// server can be reached. The cache holds the server's copy only and queued changes are laid over it when read, so a
/// change the server refuses (access ended, role changed, task deleted) simply disappears, with a notice saying which
/// and why, and is never retried forever. Lists the account can no longer open are removed at the next successful
/// refresh; a device that stays offline keeps its copy until then. Signing out deletes the copy.
/// </summary>
public sealed class SharedListsSync(CloudApi api, ISharedListsCacheStore store, string accountId, Func<DateTimeOffset>? now = null)
{
    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.UtcNow);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private JsonObject? _doc;

    public string AccountId => accountId;

    /// <summary>The last request could not reach the server.</summary>
    public bool Offline { get; private set; }

    public event Action? Changed;

    private static string Id(string id) => Uri.EscapeDataString(id);

    private async Task<JsonObject> DocAsync(CancellationToken ct)
    {
        if (_doc is not null)
            return _doc;
        var text = await store.LoadAsync(accountId, ct).ConfigureAwait(false);
        try
        {
            _doc = text is null ? null : JsonNode.Parse(text) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            _doc = null; // unreadable: start again from the server
        }

        return _doc ??= new JsonObject();
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        await store.SaveAsync(accountId, (await DocAsync(ct).ConfigureAwait(false)).ToJsonString(), ct).ConfigureAwait(false);
        Changed?.Invoke();
    }

    private static JsonObject Obj(JsonObject parent, string key) => parent[key] as JsonObject ?? (JsonObject)(parent[key] = new JsonObject());
    private static JsonArray Arr(JsonObject parent, string key) => parent[key] as JsonArray ?? (JsonArray)(parent[key] = new JsonArray());
    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static bool IsNetwork(Exception e) => e is HttpRequestException || e is CloudApiException { IsNetwork: true } || e is TaskCanceledException;

    /// <summary>Refused for good (no access, not allowed, invalid, conflict): dropped rather than retried.</summary>
    private static bool Refused(Exception e) => e is CloudApiException { IsNetwork: false } c && c.Status is >= 400 and < 500 and not 401 and not 408 and not 429;

    // ---- status ----

    public async Task<int> PendingAsync(CancellationToken ct) => Arr(await DocAsync(ct).ConfigureAwait(false), "queue").Count;

    public async Task<IReadOnlyList<string>> NoticesAsync(CancellationToken ct) =>
        Arr(await DocAsync(ct).ConfigureAwait(false), "notices").Select(Str).OfType<string>().ToList();

    public async Task DismissNoticesAsync(CancellationToken ct)
    {
        (await DocAsync(ct).ConfigureAwait(false))["notices"] = new JsonArray();
        await SaveAsync(ct).ConfigureAwait(false);
    }

    private async Task NoticeAsync(string text, CancellationToken ct)
    {
        var notices = Arr(await DocAsync(ct).ConfigureAwait(false), "notices");
        notices.Add(text);
        while (notices.Count > 20)
            notices.RemoveAt(0);
    }

    // ---- reading ----

    public async Task<IReadOnlyList<SharedList>> ListsAsync(CancellationToken ct) =>
        Arr(await DocAsync(ct).ConfigureAwait(false), "lists").OfType<JsonObject>().Select(SharedListsClient.ParseList).ToList();

    /// <summary>The list as cached with queued changes on top; null when it was never opened on this device.</summary>
    public async Task<SharedListCopy?> ListAsync(string listId, CancellationToken ct)
    {
        var doc = await DocAsync(ct).ConfigureAwait(false);
        if (Obj(doc, "cache")[listId] is not JsonObject cached || cached["detail"] is not JsonObject detailJson)
            return null;
        var detail = SharedListsClient.ParseDetail(detailJson);
        var me = detail.Members.FirstOrDefault(m => m.IsMe);
        var tasks = (cached["tasks"] as JsonArray ?? []).OfType<JsonObject>().Select(SharedListsClient.ParseTask).Where(t => !t.Deleted).ToList();
        var pending = new HashSet<string>();
        foreach (var op in Arr(doc, "queue").OfType<JsonObject>().Where(o => Str(o["list_id"]) == listId))
        {
            var taskId = Str(op["task_id"]) ?? "";
            switch (Str(op["kind"]))
            {
                case "task" when tasks.All(t => t.Id != taskId):
                    var body = op["body"] as JsonObject;
                    var content = body?["task"] as JsonObject;
                    tasks.Add(new SharedTask(taskId, 0, false, Str(content?["title"]) ?? "", Str(content?["notes"]) ?? "", SharedState.NotStarted,
                        Str(body?["assignee_user_id"]), detail.List.Mode == SharedMode.Individual && me?.Role == SharedRole.Participant ? SharedState.NotStarted : null, null)
                    {
                        DueDate = DateOnly.TryParseExact(Str(content?["dueDate"]), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var due) ? due : null,
                        Recurrence = SharedListsClient.ParseRule(content?["recurrence"] as JsonObject),
                        Content = content?.DeepClone() as JsonObject,
                    });
                    pending.Add(taskId);
                    break;
                case "state":
                    var index = tasks.FindIndex(t => t.Id == taskId);
                    if (index < 0)
                        break;
                    var state = SharedLists.State(Str(op["state"])) ?? SharedState.NotStarted;
                    tasks[index] = detail.List.Mode == SharedMode.Individual ? tasks[index] with { MyState = state } : tasks[index] with { State = state };
                    pending.Add(taskId);
                    break;
                case "comment":
                    var at = tasks.FindIndex(t => t.Id == taskId);
                    if (at >= 0)
                        tasks[at] = tasks[at] with { CommentCount = tasks[at].CommentCount + 1 };
                    break;
            }
        }

        var progress = cached["progress"] is JsonObject p ? SharedListsClient.ParseProgress(p) : null;
        // Common lists count tasks, so their progress follows the queued ticks; individual progress is the server's.
        if (detail.List.Mode != SharedMode.Individual)
            progress = new SharedProgress(tasks.Count(t => t.State == SharedState.Completed), tasks.Count, progress?.People ?? []);
        var invites = SharedListsClient.ParseInvites(new JsonObject { ["invites"] = cached["invites"]?.DeepClone() });
        var synced = DateTimeOffset.TryParse(Str(cached["synced_at"]), CultureInfo.InvariantCulture, DateTimeStyles.None, out var s) ? s : DateTimeOffset.MinValue;
        return new SharedListCopy(detail, tasks, progress, invites, synced, pending);
    }

    private static string ThreadKey(string listId, string taskId, string thread) => $"{listId}|{taskId}|{thread}";

    /// <summary>A comment thread as cached plus queued comments (thread: the participant the owner reads, or "").</summary>
    public async Task<IReadOnlyList<SharedComment>?> ThreadAsync(string listId, string taskId, string thread, CancellationToken ct)
    {
        var doc = await DocAsync(ct).ConfigureAwait(false);
        var cached = Obj(doc, "threads")[ThreadKey(listId, taskId, thread)] as JsonArray;
        var queued = Arr(doc, "queue").OfType<JsonObject>()
            .Where(o => Str(o["kind"]) == "comment" && Str(o["list_id"]) == listId && Str(o["task_id"]) == taskId && Str(o["thread"]) == thread)
            .Select(o => new SharedComment(Str(o["body"]?["id"]) ?? "", Str(o["body"]?["kind"]) == "submission" ? SharedCommentKind.Submission : SharedCommentKind.Comment,
                Str(o["body"]?["body"]) ?? "", "you", true, DateTimeOffset.MinValue) { Pending = true }).ToList();
        if (cached is null && queued.Count == 0)
            return null;
        return [.. (cached ?? []).OfType<JsonObject>().Select(SharedListsClient.ParseComment), .. queued];
    }

    // ---- refreshing ----

    /// <summary>Sends queued changes, then refreshes the lists; lists no longer available are removed from this device.</summary>
    public async Task<IReadOnlyList<SharedList>> RefreshListsAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await ReplayCoreAsync(ct).ConfigureAwait(false);
            var doc = await DocAsync(ct).ConfigureAwait(false);
            try
            {
                // An answer without the list (a Wi-Fi sign-in page, a proxy) is not the server's: never prune on it.
                var lists = (await api.CallAsync(HttpMethod.Get, "/v1/shared-lists", cancellationToken: ct).ConfigureAwait(false))["lists"] as JsonArray
                    ?? throw new HttpRequestException("not the shared-list API");
                var ids = lists.OfType<JsonObject>().Select(l => Str(l["id"])).ToHashSet();
                foreach (var old in Arr(doc, "lists").OfType<JsonObject>().ToList())
                {
                    if (Str(old["id"]) is { } id && !ids.Contains(id))
                        await ForgetAsync(id, Str(old["name"]), ct).ConfigureAwait(false);
                }

                doc["lists"] = lists.DeepClone();
                doc["synced_at"] = _now().ToString("O", CultureInfo.InvariantCulture);
                Offline = false;
                await SaveAsync(ct).ConfigureAwait(false);
            }
            catch (Exception e) when (IsNetwork(e) && !ct.IsCancellationRequested)
            {
                Offline = true;
                Changed?.Invoke();
            }

            return await ListsAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Refreshes one list (people, tasks changed since the cached change number, progress, owners' invitations). Returns
    /// null when the account can no longer open it (it is then removed); offline, the cached copy.
    /// </summary>
    public async Task<SharedListCopy?> RefreshListAsync(string listId, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await ReplayCoreAsync(ct).ConfigureAwait(false);
            var doc = await DocAsync(ct).ConfigureAwait(false);
            try
            {
                var cached = Obj(doc, "cache")[listId] as JsonObject;
                var detail = await api.CallAsync(HttpMethod.Get, "/v1/shared-lists/" + Id(listId), cancellationToken: ct).ConfigureAwait(false);
                if (Str(detail["id"]) != listId)
                    throw new HttpRequestException("not the shared-list API");
                var tasks = new Dictionary<string, JsonObject>();
                foreach (var t in (cached?["tasks"] as JsonArray ?? []).OfType<JsonObject>())
                    tasks[Str(t["id"]) ?? ""] = (JsonObject)t.DeepClone();
                var seq = cached?["seq"] is JsonValue sv && sv.TryGetValue<long>(out var cachedSeq) ? cachedSeq : 0;
                for (var guard = 0; guard < 100; guard++)
                {
                    var feed = await api.CallAsync(HttpMethod.Get, $"/v1/shared-lists/{Id(listId)}/tasks?after={seq}", cancellationToken: ct).ConfigureAwait(false);
                    foreach (var t in (feed["tasks"] as JsonArray ?? []).OfType<JsonObject>())
                    {
                        var id = Str(t["id"]) ?? "";
                        if (t["deleted"] is JsonValue d && d.TryGetValue<bool>(out var deleted) && deleted)
                            tasks.Remove(id);
                        else
                            tasks[id] = (JsonObject)t.DeepClone();
                    }

                    seq = feed["seq"] is JsonValue fs && fs.TryGetValue<long>(out var next) ? next : seq;
                    if (feed["has_more"] is not JsonValue more || !more.TryGetValue<bool>(out var hasMore) || !hasMore)
                        break;
                }

                var progress = await api.CallAsync(HttpMethod.Get, $"/v1/shared-lists/{Id(listId)}/progress", cancellationToken: ct).ConfigureAwait(false);
                var invites = Str(detail["role"]) == "owner"
                    ? (await api.CallAsync(HttpMethod.Get, $"/v1/shared-lists/{Id(listId)}/invites", cancellationToken: ct).ConfigureAwait(false))["invites"]?.DeepClone()
                    : new JsonArray();
                var ordered = new JsonArray(tasks.Values.OrderBy(t => t["seq"] is JsonValue v && v.TryGetValue<long>(out var x) ? x : 0).Select(t => (JsonNode)t).ToArray());
                Obj(doc, "cache")[listId] = new JsonObject
                {
                    ["detail"] = detail.DeepClone(), ["tasks"] = ordered, ["seq"] = seq, ["progress"] = progress.DeepClone(), ["invites"] = invites,
                    ["synced_at"] = _now().ToString("O", CultureInfo.InvariantCulture),
                };
                Offline = false;
                await SaveAsync(ct).ConfigureAwait(false);
            }
            catch (CloudApiException e) when (e.Status == 404)
            {
                var name = Arr(doc, "lists").OfType<JsonObject>().FirstOrDefault(l => Str(l["id"]) == listId) is { } l ? Str(l["name"]) : null;
                await ForgetAsync(listId, name, ct).ConfigureAwait(false);
                await SaveAsync(ct).ConfigureAwait(false);
                return null;
            }
            catch (Exception e) when (IsNetwork(e) && !ct.IsCancellationRequested)
            {
                Offline = true;
                Changed?.Invoke();
            }

            return await ListAsync(listId, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<SharedComment>> RefreshThreadAsync(string listId, string taskId, string thread, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await ReplayCoreAsync(ct).ConfigureAwait(false);
            try
            {
                var query = thread.Length > 0 ? "?user_id=" + Id(thread) : "";
                var out_ = await api.CallAsync(HttpMethod.Get, $"/v1/shared-lists/{Id(listId)}/tasks/{Id(taskId)}/comments{query}", cancellationToken: ct).ConfigureAwait(false);
                Obj(await DocAsync(ct).ConfigureAwait(false), "threads")[ThreadKey(listId, taskId, thread)] = out_["comments"]?.DeepClone() ?? new JsonArray();
                Offline = false;
                await SaveAsync(ct).ConfigureAwait(false);
            }
            catch (Exception e) when (IsNetwork(e) && !ct.IsCancellationRequested)
            {
                Offline = true;
                Changed?.Invoke();
            }

            return await ThreadAsync(listId, taskId, thread, ct).ConfigureAwait(false) ?? [];
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Removes a list from this device with its threads and queued changes (with a notice when some were waiting).</summary>
    private async Task ForgetAsync(string listId, string? name, CancellationToken ct)
    {
        var doc = await DocAsync(ct).ConfigureAwait(false);
        var queue = Arr(doc, "queue");
        var dropped = queue.OfType<JsonObject>().Where(o => Str(o["list_id"]) == listId).ToList();
        foreach (var op in dropped)
            queue.Remove(op);
        Obj(doc, "cache").Remove(listId);
        var threads = Obj(doc, "threads");
        foreach (var key in threads.Select(p => p.Key).Where(k => k.StartsWith(listId + "|", StringComparison.Ordinal)).ToList())
            threads.Remove(key);
        foreach (var l in Arr(doc, "lists").OfType<JsonObject>().Where(l => Str(l["id"]) == listId).ToList())
            Arr(doc, "lists").Remove(l);
        if (dropped.Count > 0)
            await NoticeAsync($"You no longer have access to “{name ?? "a shared list"}”; {dropped.Count} {(dropped.Count == 1 ? "change was" : "changes were")} not applied.", ct).ConfigureAwait(false);
    }

    // ---- changes that work offline ----

    private async Task EnqueueAsync(JsonObject op, CancellationToken ct)
    {
        var queue = Arr(await DocAsync(ct).ConfigureAwait(false), "queue");
        // A newer tick of the same task replaces an older one that has not been sent.
        if (Str(op["kind"]) == "state")
        {
            foreach (var old in queue.OfType<JsonObject>().Where(o => Str(o["kind"]) == "state" && Str(o["list_id"]) == Str(op["list_id"]) && Str(o["task_id"]) == Str(op["task_id"])).ToList())
                queue.Remove(old);
        }

        op["id"] = Guid.NewGuid().ToString();
        op["at"] = _now().ToString("O", CultureInfo.InvariantCulture);
        queue.Add(op);
        await SaveAsync(ct).ConfigureAwait(false);
    }

    public async Task SetStateAsync(string listId, string taskId, SharedState state, CancellationToken ct)
    {
        await EnqueueAsync(new JsonObject { ["kind"] = "state", ["list_id"] = listId, ["task_id"] = taskId, ["state"] = SharedLists.Wire(state) }, ct).ConfigureAwait(false);
        await ReplayAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Adds a task (owners and editors); the body as <see cref="SharedListsClient.TaskBody"/> makes it. Returns its id.</summary>
    public async Task<string> AddTaskAsync(string listId, JsonObject body, CancellationToken ct)
    {
        var taskId = Str(body["id"]) ?? Guid.NewGuid().ToString("N");
        body["id"] = taskId;
        await EnqueueAsync(new JsonObject { ["kind"] = "task", ["list_id"] = listId, ["task_id"] = taskId, ["body"] = body }, ct).ConfigureAwait(false);
        await ReplayAsync(ct).ConfigureAwait(false);
        return taskId;
    }

    public async Task AddCommentAsync(string listId, string taskId, string thread, string text, bool submission, CancellationToken ct)
    {
        var body = new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["body"] = text.Trim() };
        if (submission)
            body["kind"] = "submission";
        if (thread.Length > 0)
            body["user_id"] = thread;
        await EnqueueAsync(new JsonObject { ["kind"] = "comment", ["list_id"] = listId, ["task_id"] = taskId, ["thread"] = thread, ["body"] = body }, ct).ConfigureAwait(false);
        await ReplayAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Sends queued changes in order.</summary>
    public async Task ReplayAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await ReplayCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ReplayCoreAsync(CancellationToken ct)
    {
        var doc = await DocAsync(ct).ConfigureAwait(false);
        var queue = Arr(doc, "queue");
        while (queue.FirstOrDefault() is JsonObject op)
        {
            var listId = Str(op["list_id"]) ?? "";
            var taskId = Str(op["task_id"]) ?? "";
            JsonObject? sent = null;
            try
            {
                switch (Str(op["kind"]))
                {
                    case "state":
                        await api.CallAsync(HttpMethod.Put, $"/v1/shared-lists/{Id(listId)}/tasks/{Id(taskId)}/state",
                            new JsonObject { ["state"] = Str(op["state"]) }, cancellationToken: ct).ConfigureAwait(false);
                        break;
                    case "task":
                        await api.CallAsync(HttpMethod.Post, $"/v1/shared-lists/{Id(listId)}/tasks", op["body"]!.DeepClone(), cancellationToken: ct).ConfigureAwait(false);
                        break;
                    default:
                        sent = await api.CallAsync(HttpMethod.Post, $"/v1/shared-lists/{Id(listId)}/tasks/{Id(taskId)}/comments", op["body"]!.DeepClone(), cancellationToken: ct).ConfigureAwait(false);
                        break;
                }

                Offline = false;
            }
            catch (Exception e) when (Refused(e))
            {
                var why = e is CloudApiException { Status: 404 } ? "the list or the task is no longer available to you." : e.Message;
                await NoticeAsync($"{Describe(doc, op)}: {why}", ct).ConfigureAwait(false);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                Offline = IsNetwork(e);
                Changed?.Invoke();
                return; // offline, signed out or the server is busy: keep it for later
            }

            queue.Remove(op);
            // A sent comment joins the cached thread as the server answered it; ticks and tasks come back with the next refresh.
            if (sent is not null && Obj(doc, "threads")[ThreadKey(listId, taskId, Str(op["thread"]) ?? "")] is JsonArray thread)
                thread.Add(sent.DeepClone());
            await SaveAsync(ct).ConfigureAwait(false);
        }
    }

    private static string Describe(JsonObject doc, JsonObject op)
    {
        var listId = Str(op["list_id"]) ?? "";
        var taskId = Str(op["task_id"]) ?? "";
        var title = Str(op["kind"]) == "task"
            ? Str(op["body"]?["task"]?["title"])
            : ((doc["cache"]?[listId]?["tasks"] as JsonArray) ?? []).OfType<JsonObject>().FirstOrDefault(t => Str(t["id"]) == taskId) is { } t ? Str(t["task"]?["title"]) : null;
        title ??= "a task";
        return Str(op["kind"]) switch
        {
            "state" => $"Your tick on “{title}” was not applied",
            "task" => $"“{title}” was not added",
            _ => $"Your comment on “{title}” was not sent",
        };
    }

    /// <summary>Sends what it can, then deletes this device's copy (signing out).</summary>
    public async Task DestroyAsync(CancellationToken ct)
    {
        try
        {
            await ReplayAsync(ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is CloudApiException or HttpRequestException)
        {
            // best effort
        }

        _doc = new JsonObject();
        await store.DeleteAsync(accountId, ct).ConfigureAwait(false);
    }
}
