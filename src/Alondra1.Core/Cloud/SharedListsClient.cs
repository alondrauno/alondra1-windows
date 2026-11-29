using System.Globalization;
using System.Text.Json.Nodes;

namespace Alondra1.Core.Cloud;

// Shared lists (shared lists spec V2.1 §3; alondra1-backend contract/openapi.yaml, tag shared-lists): lists shared
// between registered people, free, outside every space. No space header: access comes from list membership only.

public enum SharedMode { Collaborative, Assigned, Individual }

public enum SharedRole { Owner, Editor, Participant, Viewer }

public enum SharedState { NotStarted, InProgress, Completed }

public sealed record SharedList(string Id, string Name, SharedMode Mode, SharedRole Role, int MemberCount, long Seq);

public sealed record SharedMember(string UserId, string Label, string? Email, SharedRole Role, bool IsMe);

public sealed record SharedListDetail(SharedList List, IReadOnlyList<SharedMember> Members);

public sealed record SharedTask(string Id, int Version, bool Deleted, string Title, string Notes, SharedState? State, string? AssigneeUserId,
    SharedState? MyState, string? ReopenReason);

public sealed record SharedInvite(string Id, string Email, SharedRole Role, DateTimeOffset ExpiresAt);

public sealed record SharedProgress(int Completed, int Total, IReadOnlyList<(string Label, int Completed, int Total)> People);

public sealed record SharedInvitePreview(string ListName, SharedMode Mode, SharedRole Role, string InvitedBy);

public static class SharedLists
{
    public static string Wire(SharedMode m) => m switch { SharedMode.Assigned => "assigned", SharedMode.Individual => "individual", _ => "collaborative" };
    public static string Wire(SharedRole r) => r switch { SharedRole.Owner => "owner", SharedRole.Editor => "editor", SharedRole.Viewer => "viewer", _ => "participant" };
    public static string Wire(SharedState s) => s switch { SharedState.Completed => "completed", SharedState.InProgress => "in_progress", _ => "not_started" };

    public static SharedMode Mode(string? s) => s switch { "assigned" => SharedMode.Assigned, "individual" => SharedMode.Individual, _ => SharedMode.Collaborative };
    public static SharedRole Role(string? s) => s switch { "owner" => SharedRole.Owner, "editor" => SharedRole.Editor, "viewer" => SharedRole.Viewer, _ => SharedRole.Participant };
    public static SharedState? State(string? s) => s switch
    {
        "completed" => SharedState.Completed, "in_progress" => SharedState.InProgress, "not_started" => SharedState.NotStarted, _ => null,
    };

    /// <summary>The words the apps use for the modes (same on every client).</summary>
    public static (string Label, string Help) Describe(SharedMode m) => m switch
    {
        SharedMode.Assigned => ("Assigned", "Each task can be assigned to one person, who ticks it off (household chores)."),
        SharedMode.Individual => ("Each on their own", "Everyone gets their own copy of each task and their own progress (homework, training)."),
        _ => ("Together", "Everyone works on the same tasks: one tick for everybody (a shopping list)."),
    };

    public static string Label(SharedRole r) => r switch
    {
        SharedRole.Owner => "Owner", SharedRole.Editor => "Editor", SharedRole.Viewer => "Viewer", _ => "Participant",
    };

    public static bool CanEdit(SharedRole r) => r is SharedRole.Owner or SharedRole.Editor;

    /// <summary>What a member sees as the task's state: their own in individual mode, the shared one otherwise.</summary>
    public static SharedState StateFor(SharedMode mode, SharedTask t) => (mode == SharedMode.Individual ? t.MyState : t.State) ?? SharedState.NotStarted;

    /// <summary>Whether this member may tick the task (the server decides; this only shapes the UI, §3.2).</summary>
    public static bool CanTick(SharedList list, string? myUserId, SharedTask t) => list.Role != SharedRole.Viewer && list.Mode switch
    {
        SharedMode.Collaborative => true,
        SharedMode.Assigned => CanEdit(list.Role) || (myUserId is not null && t.AssigneeUserId == myUserId),
        _ => t.MyState is not null,
    };
}

public sealed class SharedListsClient(CloudApi api)
{
    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    private static int Int(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;
    private static string Id(string id) => Uri.EscapeDataString(id);

    public static SharedList ParseList(JsonObject o) => new(Str(o["id"]) ?? "", Str(o["name"]) ?? "", SharedLists.Mode(Str(o["mode"])),
        SharedLists.Role(Str(o["role"])), Int(o["member_count"]), o["seq"] is JsonValue s && s.TryGetValue<long>(out var seq) ? seq : 0);

    public static SharedTask ParseTask(JsonObject o)
    {
        var task = o["task"] as JsonObject;
        var mine = o["mine"] as JsonObject;
        return new SharedTask(Str(o["id"]) ?? "", Int(o["version"]), o["deleted"] is JsonValue d && d.TryGetValue<bool>(out var del) && del,
            Str(task?["title"]) ?? "", Str(task?["notes"]) ?? "", SharedLists.State(Str(o["state"])), Str(o["assignee_user_id"]),
            mine is null ? null : SharedLists.State(Str(mine["state"])) ?? SharedState.NotStarted, Str(mine?["reason"]) is { Length: > 0 } r ? r : null);
    }

    public async Task<IReadOnlyList<SharedList>> ListsAsync(CancellationToken ct) =>
        ((await api.CallAsync(HttpMethod.Get, "/v1/shared-lists", cancellationToken: ct).ConfigureAwait(false))["lists"] as JsonArray ?? [])
        .OfType<JsonObject>().Select(ParseList).ToList();

    public async Task<SharedList> CreateAsync(string name, SharedMode mode, CancellationToken ct) =>
        ParseList(await api.CallAsync(HttpMethod.Post, "/v1/shared-lists",
            new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["name"] = name.Trim(), ["mode"] = SharedLists.Wire(mode) }, cancellationToken: ct).ConfigureAwait(false));

    public async Task<SharedListDetail> GetAsync(string listId, CancellationToken ct)
    {
        var o = await api.CallAsync(HttpMethod.Get, "/v1/shared-lists/" + Id(listId), cancellationToken: ct).ConfigureAwait(false);
        var members = (o["members"] as JsonArray ?? []).OfType<JsonObject>().Select(m =>
            new SharedMember(Str(m["user_id"]) ?? "", Str(m["label"]) ?? "", Str(m["email"]), SharedLists.Role(Str(m["role"])), Str(m["label"]) == "you")).ToList();
        return new SharedListDetail(ParseList(o), members);
    }

    /// <summary>Live tasks of the list (deleted ones are left out).</summary>
    public async Task<IReadOnlyList<SharedTask>> TasksAsync(string listId, CancellationToken ct) =>
        ((await api.CallAsync(HttpMethod.Get, "/v1/shared-lists/" + Id(listId) + "/tasks", cancellationToken: ct).ConfigureAwait(false))["tasks"] as JsonArray ?? [])
        .OfType<JsonObject>().Select(ParseTask).Where(t => !t.Deleted).ToList();

    public async Task<SharedTask> AddTaskAsync(SharedList list, string title, string? assigneeUserId, CancellationToken ct)
    {
        var body = new JsonObject { ["id"] = Guid.NewGuid().ToString("N"), ["task"] = new JsonObject { ["title"] = title.Trim() } };
        if (list.Mode == SharedMode.Assigned && !string.IsNullOrEmpty(assigneeUserId))
            body["assignee_user_id"] = assigneeUserId;
        if (list.Mode == SharedMode.Individual)
            body["publish_to"] = new JsonArray("all");
        return ParseTask(await api.CallAsync(HttpMethod.Post, "/v1/shared-lists/" + Id(list.Id) + "/tasks", body, cancellationToken: ct).ConfigureAwait(false));
    }

    public Task SetStateAsync(string listId, string taskId, SharedState state, CancellationToken ct) =>
        api.CallAsync(HttpMethod.Put, "/v1/shared-lists/" + Id(listId) + "/tasks/" + Id(taskId) + "/state",
            new JsonObject { ["state"] = SharedLists.Wire(state) }, cancellationToken: ct);

    public Task DeleteTaskAsync(string listId, string taskId, CancellationToken ct) =>
        api.CallAsync(HttpMethod.Delete, "/v1/shared-lists/" + Id(listId) + "/tasks/" + Id(taskId), cancellationToken: ct);

    public async Task<SharedProgress> ProgressAsync(string listId, CancellationToken ct)
    {
        var o = await api.CallAsync(HttpMethod.Get, "/v1/shared-lists/" + Id(listId) + "/progress", cancellationToken: ct).ConfigureAwait(false);
        return new SharedProgress(Int(o["completed"]), Int(o["total"]),
            (o["participants"] as JsonArray ?? []).OfType<JsonObject>().Select(p => (Str(p["label"]) ?? "", Int(p["completed"]), Int(p["total"]))).ToList());
    }

    public async Task<IReadOnlyList<SharedInvite>> InvitesAsync(string listId, CancellationToken ct) =>
        ((await api.CallAsync(HttpMethod.Get, "/v1/shared-lists/" + Id(listId) + "/invites", cancellationToken: ct).ConfigureAwait(false))["invites"] as JsonArray ?? [])
        .OfType<JsonObject>().Select(i => new SharedInvite(Str(i["id"]) ?? "", Str(i["email"]) ?? "", SharedLists.Role(Str(i["role"])),
            DateTimeOffset.TryParse(Str(i["expires_at"]), CultureInfo.InvariantCulture, DateTimeStyles.None, out var e) ? e : DateTimeOffset.MinValue)).ToList();

    public Task InviteAsync(string listId, string email, SharedRole role, CancellationToken ct) =>
        api.CallAsync(HttpMethod.Post, "/v1/shared-lists/" + Id(listId) + "/invites",
            new JsonObject { ["email"] = email.Trim(), ["role"] = SharedLists.Wire(role) }, cancellationToken: ct);

    public Task RevokeInviteAsync(string listId, string inviteId, CancellationToken ct) =>
        api.CallAsync(HttpMethod.Delete, "/v1/shared-lists/" + Id(listId) + "/invites/" + Id(inviteId), cancellationToken: ct);

    /// <summary>Removes a member (owner) or, with the caller's own id, leaves the list.</summary>
    public Task RemoveMemberAsync(string listId, string userId, CancellationToken ct) =>
        api.CallAsync(HttpMethod.Delete, "/v1/shared-lists/" + Id(listId) + "/members/" + Id(userId), cancellationToken: ct);

    public Task DeleteAsync(string listId, CancellationToken ct) =>
        api.CallAsync(HttpMethod.Delete, "/v1/shared-lists/" + Id(listId), cancellationToken: ct);

    /// <summary>The invitation code from the email (a1l_…), or the whole link: the code is the part after #.</summary>
    public static string TokenFrom(string pasted)
    {
        var s = pasted.Trim();
        var hash = s.LastIndexOf('#');
        return hash >= 0 ? s[(hash + 1)..].Trim() : s;
    }

    public async Task<SharedInvitePreview> PreviewAsync(string token, CancellationToken ct)
    {
        var o = await api.CallAsync(HttpMethod.Post, "/v1/shared-list-invites/preview", new JsonObject { ["token"] = token }, cancellationToken: ct).ConfigureAwait(false);
        return new SharedInvitePreview(Str(o["list_name"]) ?? "", SharedLists.Mode(Str(o["mode"])), SharedLists.Role(Str(o["role"])), Str(o["invited_by"]) ?? "");
    }

    public async Task<SharedList> AcceptAsync(string token, CancellationToken ct) =>
        ParseList(await api.CallAsync(HttpMethod.Post, "/v1/shared-list-invites/accept", new JsonObject { ["token"] = token }, cancellationToken: ct).ConfigureAwait(false));

    public Task DeclineAsync(string token, CancellationToken ct) =>
        api.CallAsync(HttpMethod.Post, "/v1/shared-list-invites/decline", new JsonObject { ["token"] = token }, cancellationToken: ct);
}
