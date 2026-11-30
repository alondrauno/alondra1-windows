using System.Globalization;
using System.Text.Json.Nodes;
using Alondra1.Core.Tasks;

namespace Alondra1.Core.Cloud;

// Shared lists (shared lists spec V2.1 §3; alondra1-backend contract/openapi.yaml, tag shared-lists): lists shared
// between registered people, free, outside every space. No space header: access comes from list membership only.

public enum SharedMode { Collaborative, Assigned, Individual }

public enum SharedRole { Owner, Editor, Participant, Viewer }

public enum SharedState { NotStarted, InProgress, Completed }

public sealed record SharedList(string Id, string Name, SharedMode Mode, SharedRole Role, int MemberCount, long Seq)
{
    /// <summary>The caller muted this list's emails.</summary>
    public bool Muted { get; init; }
}

/// <summary>Which shared-list emails the account gets (shared lists spec V2.1 §3.7).</summary>
public sealed record SharedEmailPrefs(bool Assigned, bool Feedback, bool Due, string Digest, string TimeZone);

public sealed record SharedMember(string UserId, string Label, string? Email, SharedRole Role, bool IsMe);

public sealed record SharedListDetail(SharedList List, IReadOnlyList<SharedMember> Members);

public sealed record SharedTask(string Id, int Version, bool Deleted, string Title, string Notes, SharedState? State, string? AssigneeUserId,
    SharedState? MyState, string? ReopenReason)
{
    public DateOnly? DueDate { get; init; }

    /// <summary>The repeat rule: the server makes each next instance as a separate task (§3.1); only the newest carries it.</summary>
    public RecurrenceRule? Recurrence { get; init; }

    /// <summary>Set on later instances of a repeating task: the series' first task.</summary>
    public string? SeriesId { get; init; }

    /// <summary>The comments this member can read (their own thread in "each on their own" lists).</summary>
    public int CommentCount { get; init; }

    /// <summary>The instructions as the server sent them, so an edit keeps every field.</summary>
    public JsonObject? Content { get; init; }
}

public enum SharedCommentKind { Comment, Submission, Correction }

/// <summary>A comment on a shared task: text only (§3.4, §3.9). Author is "you", an email, a redacted email or "former member".</summary>
public sealed record SharedComment(string Id, SharedCommentKind Kind, string Body, string Author, bool Mine, DateTimeOffset CreatedAt)
{
    /// <summary>Written on this device and not yet sent (offline).</summary>
    public bool Pending { get; init; }
}

public sealed record SharedInvite(string Id, string Email, SharedRole Role, DateTimeOffset ExpiresAt);

public sealed record SharedProgress(int Completed, int Total, IReadOnlyList<(string UserId, string Label, int Completed, int Total)> People);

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
        SharedLists.Role(Str(o["role"])), Int(o["member_count"]), o["seq"] is JsonValue s && s.TryGetValue<long>(out var seq) ? seq : 0)
    {
        Muted = o["muted"] is JsonValue m && m.TryGetValue<bool>(out var muted) && muted,
    };

    private static bool Bool(JsonNode? n, bool fallback) => n is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;

    public async Task<SharedEmailPrefs> EmailPrefsAsync(CancellationToken ct)
    {
        var o = await api.CallAsync(HttpMethod.Get, "/v1/shared-lists/notifications", cancellationToken: ct).ConfigureAwait(false);
        return new SharedEmailPrefs(Bool(o["assigned"], true), Bool(o["feedback"], true), Bool(o["due"], true), Str(o["digest"]) ?? "off", Str(o["time_zone"]) ?? "UTC");
    }

    /// <summary>Saves the preferences with this computer's time zone (as IANA), for the morning due-today email.</summary>
    public Task SetEmailPrefsAsync(SharedEmailPrefs prefs, CancellationToken ct) =>
        api.CallAsync(HttpMethod.Put, "/v1/shared-lists/notifications", new JsonObject
        {
            ["assigned"] = prefs.Assigned, ["feedback"] = prefs.Feedback, ["due"] = prefs.Due, ["digest"] = prefs.Digest, ["time_zone"] = prefs.TimeZone,
        }, cancellationToken: ct);

    /// <summary>This computer's time zone as an IANA name (UTC when Windows cannot name it).</summary>
    public static string LocalTimeZone() =>
        TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id, out var iana) ? iana : TimeZoneInfo.Local.Id.Contains('/', StringComparison.Ordinal) ? TimeZoneInfo.Local.Id : "UTC";

    public Task SetMutedAsync(string listId, bool muted, CancellationToken ct) =>
        api.CallAsync(HttpMethod.Put, "/v1/shared-lists/" + Id(listId) + "/mute", new JsonObject { ["muted"] = muted }, cancellationToken: ct);

    public static SharedTask ParseTask(JsonObject o)
    {
        var task = o["task"] as JsonObject;
        var mine = o["mine"] as JsonObject;
        return new SharedTask(Str(o["id"]) ?? "", Int(o["version"]), o["deleted"] is JsonValue d && d.TryGetValue<bool>(out var del) && del,
            Str(task?["title"]) ?? "", Str(task?["notes"]) ?? "", SharedLists.State(Str(o["state"])), Str(o["assignee_user_id"]),
            mine is null ? null : SharedLists.State(Str(mine["state"])) ?? SharedState.NotStarted, Str(mine?["reason"]) is { Length: > 0 } r ? r : null)
        {
            DueDate = Date(Str(task?["dueDate"])),
            Recurrence = ParseRule(task?["recurrence"] as JsonObject),
            SeriesId = Str(o["series_id"]) is { Length: > 0 } series ? series : null,
            CommentCount = Int(o["comment_count"]),
            Content = task?.DeepClone() as JsonObject,
        };
    }

    private static DateOnly? Date(string? s) =>
        DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>The To-do recurrence rule as the contract writes it (todo-v1 RecurrenceRule).</summary>
    public static RecurrenceRule? ParseRule(JsonObject? r)
    {
        if (r is null || !Enum.TryParse<RecurrenceFrequency>(Str(r["frequency"]), out var frequency))
            return null;
        return new RecurrenceRule
        {
            Frequency = frequency,
            Interval = Math.Max(1, Int(r["interval"])),
            DaysOfWeek = (r["daysOfWeek"] as JsonArray ?? []).Select(x => Enum.TryParse<DayOfWeek>(Str(x), out var day) ? day : (DayOfWeek?)null)
                .OfType<DayOfWeek>().ToList(),
            Until = Date(Str(r["until"])),
            Anchor = Date(Str(r["anchor"])),
        };
    }

    public static SharedComment ParseComment(JsonObject o) => new(Str(o["id"]) ?? "",
        Str(o["kind"]) switch { "submission" => SharedCommentKind.Submission, "correction" => SharedCommentKind.Correction, _ => SharedCommentKind.Comment },
        Str(o["body"]) ?? "", Str(o["author"]) ?? "", o["mine"] is JsonValue m && m.TryGetValue<bool>(out var mine) && mine,
        DateTimeOffset.TryParse(Str(o["created_at"]), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : DateTimeOffset.MinValue);

    public async Task<IReadOnlyList<SharedList>> ListsAsync(CancellationToken ct) =>
        ((await api.CallAsync(HttpMethod.Get, "/v1/shared-lists", cancellationToken: ct).ConfigureAwait(false))["lists"] as JsonArray ?? [])
        .OfType<JsonObject>().Select(ParseList).ToList();

    public async Task<SharedList> CreateAsync(string name, SharedMode mode, CancellationToken ct) =>
        ParseList(await api.CallAsync(HttpMethod.Post, "/v1/shared-lists",
            new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["name"] = name.Trim(), ["mode"] = SharedLists.Wire(mode) }, cancellationToken: ct).ConfigureAwait(false));

    public async Task<SharedListDetail> GetAsync(string listId, CancellationToken ct) =>
        ParseDetail(await api.CallAsync(HttpMethod.Get, "/v1/shared-lists/" + Id(listId), cancellationToken: ct).ConfigureAwait(false));

    public static SharedListDetail ParseDetail(JsonObject o) => new(ParseList(o), (o["members"] as JsonArray ?? []).OfType<JsonObject>().Select(m =>
        new SharedMember(Str(m["user_id"]) ?? "", Str(m["label"]) ?? "", Str(m["email"]), SharedLists.Role(Str(m["role"])), Str(m["label"]) == "you")).ToList());

    public static SharedProgress ParseProgress(JsonObject o) => new(Int(o["completed"]), Int(o["total"]),
        (o["participants"] as JsonArray ?? []).OfType<JsonObject>().Select(p => (Str(p["user_id"]) ?? "", Str(p["label"]) ?? "", Int(p["completed"]), Int(p["total"]))).ToList());

    public static IReadOnlyList<SharedInvite> ParseInvites(JsonObject o) => (o["invites"] as JsonArray ?? []).OfType<JsonObject>().Select(i =>
        new SharedInvite(Str(i["id"]) ?? "", Str(i["email"]) ?? "", SharedLists.Role(Str(i["role"])),
            DateTimeOffset.TryParse(Str(i["expires_at"]), CultureInfo.InvariantCulture, DateTimeStyles.None, out var e) ? e : DateTimeOffset.MinValue)).ToList();

    /// <summary>The body that adds a task: with a due date it may repeat (the server makes each next instance, §3.1).</summary>
    public static JsonObject TaskBody(SharedList list, string title, string? assigneeUserId, DateOnly? dueDate = null, RecurrenceFrequency? repeat = null)
    {
        var content = new JsonObject { ["title"] = title.Trim() };
        if (dueDate is { } due)
        {
            content["dueDate"] = due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (repeat is { } frequency)
                content["recurrence"] = new JsonObject { ["frequency"] = frequency.ToString(), ["interval"] = 1 };
        }

        var body = new JsonObject { ["id"] = Guid.NewGuid().ToString("N"), ["task"] = content };
        if (list.Mode == SharedMode.Assigned && !string.IsNullOrEmpty(assigneeUserId))
            body["assignee_user_id"] = assigneeUserId;
        if (list.Mode == SharedMode.Individual)
            body["publish_to"] = new JsonArray("all");
        return body;
    }

    /// <summary>Live tasks of the list (deleted ones are left out).</summary>
    public async Task<IReadOnlyList<SharedTask>> TasksAsync(string listId, CancellationToken ct) =>
        ((await api.CallAsync(HttpMethod.Get, "/v1/shared-lists/" + Id(listId) + "/tasks", cancellationToken: ct).ConfigureAwait(false))["tasks"] as JsonArray ?? [])
        .OfType<JsonObject>().Select(ParseTask).Where(t => !t.Deleted).ToList();

    /// <summary>Adds a task; with a due date it may repeat (the server makes each next instance, §3.1).</summary>
    public async Task<SharedTask> AddTaskAsync(SharedList list, string title, string? assigneeUserId, CancellationToken ct,
        DateOnly? dueDate = null, RecurrenceFrequency? repeat = null) =>
        ParseTask(await api.CallAsync(HttpMethod.Post, "/v1/shared-lists/" + Id(list.Id) + "/tasks", TaskBody(list, title, assigneeUserId, dueDate, repeat), cancellationToken: ct).ConfigureAwait(false));

    public Task SetStateAsync(string listId, string taskId, SharedState state, CancellationToken ct) =>
        api.CallAsync(HttpMethod.Put, "/v1/shared-lists/" + Id(listId) + "/tasks/" + Id(taskId) + "/state",
            new JsonObject { ["state"] = SharedLists.Wire(state) }, cancellationToken: ct);

    /// <summary>Removes the repeat rule from the newest instance (owners and editors); earlier instances keep their history.</summary>
    public Task StopRepeatingAsync(string listId, SharedTask task, CancellationToken ct)
    {
        var content = task.Content?.DeepClone() as JsonObject ?? new JsonObject { ["title"] = task.Title };
        content.Remove("recurrence");
        return api.CallAsync(HttpMethod.Patch, "/v1/shared-lists/" + Id(listId) + "/tasks/" + Id(task.Id),
            new JsonObject { ["base_version"] = task.Version, ["task"] = content }, cancellationToken: ct);
    }

    private static string CommentsPath(string listId, string taskId) => "/v1/shared-lists/" + Id(listId) + "/tasks/" + Id(taskId) + "/comments";

    /// <summary>One comment thread of a task. In "each on their own" lists the owner names the participant (forUser).</summary>
    public async Task<IReadOnlyList<SharedComment>> CommentsAsync(string listId, string taskId, string? forUser, CancellationToken ct) =>
        ((await api.CallAsync(HttpMethod.Get, CommentsPath(listId, taskId) + (forUser is null ? "" : "?user_id=" + Id(forUser)), cancellationToken: ct)
            .ConfigureAwait(false))["comments"] as JsonArray ?? []).OfType<JsonObject>().Select(ParseComment).ToList();

    /// <summary>Writes a comment (or the participant's submission note). The id is made here, so a retry cannot post it twice.</summary>
    public async Task<SharedComment> AddCommentAsync(string listId, string taskId, string text, bool submission, string? forUser, CancellationToken ct)
    {
        var body = new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["body"] = text.Trim() };
        if (submission)
            body["kind"] = "submission";
        if (forUser is not null)
            body["user_id"] = forUser;
        return ParseComment(await api.CallAsync(HttpMethod.Post, CommentsPath(listId, taskId), body, cancellationToken: ct).ConfigureAwait(false));
    }

    public Task DeleteCommentAsync(string listId, string taskId, string commentId, CancellationToken ct) =>
        api.CallAsync(HttpMethod.Delete, CommentsPath(listId, taskId) + "/" + Id(commentId), cancellationToken: ct);

    /// <summary>Reopens a participant's task with the reason; the server adds it to their thread as a correction request.</summary>
    public Task AskForCorrectionsAsync(string listId, string taskId, string userId, string reason, CancellationToken ct) =>
        api.CallAsync(HttpMethod.Put, "/v1/shared-lists/" + Id(listId) + "/tasks/" + Id(taskId) + "/state",
            new JsonObject { ["state"] = "in_progress", ["user_id"] = userId, ["reason"] = reason.Trim() is var r && r.Length > 500 ? r[..500] : r }, cancellationToken: ct);

    public Task DeleteTaskAsync(string listId, string taskId, CancellationToken ct) =>
        api.CallAsync(HttpMethod.Delete, "/v1/shared-lists/" + Id(listId) + "/tasks/" + Id(taskId), cancellationToken: ct);

    public async Task<SharedProgress> ProgressAsync(string listId, CancellationToken ct) =>
        ParseProgress(await api.CallAsync(HttpMethod.Get, "/v1/shared-lists/" + Id(listId) + "/progress", cancellationToken: ct).ConfigureAwait(false));

    public async Task<IReadOnlyList<SharedInvite>> InvitesAsync(string listId, CancellationToken ct) =>
        ParseInvites(await api.CallAsync(HttpMethod.Get, "/v1/shared-lists/" + Id(listId) + "/invites", cancellationToken: ct).ConfigureAwait(false));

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
