using System.Text.Json.Nodes;

namespace HeyGenda.Core.Planning;

public enum PlanPeriod { Automatic, Today, Tomorrow, Weekend, ThisWeek, None }
public enum PlanDetail { Quick, Balanced, Detailed }
public enum PlanMode { Create, Alternative, Refine }

/// <summary>One editable row of the preview. <see cref="Include"/> is the selection, never a completion state.</summary>
public sealed class PlanDraftTask
{
    public string Key { get; } = Guid.NewGuid().ToString("N");
    public bool Include { get; set; } = true;
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public DateOnly? Date { get; set; }
    public int? Minutes { get; set; }
    public bool Important { get; set; }
    public List<string> Subtasks { get; set; } = [];

    public PlanDraftTask Clone() => new() { Include = Include, Title = Title, Description = Description, Date = Date, Minutes = Minutes, Important = Important, Subtasks = [.. Subtasks] };
}

public sealed class PlanDraft
{
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public List<PlanDraftTask> Tasks { get; set; } = [];

    public IReadOnlyList<PlanDraftTask> Selected => Tasks.Where(t => t.Include && !string.IsNullOrWhiteSpace(t.Title)).ToList();

    public PlanDraft Clone() => new() { Title = Title, Description = Description, Tasks = Tasks.Select(t => t.Clone()).ToList() };
}

/// <summary>
/// Plan for me (FEATURES_EXTENSION Part A): the request for POST /v1/planning/generate, the editable preview and the
/// plain messages, the same as the Web and Android. Nothing here touches the network or the task store.
/// </summary>
public static class PlanningModel
{
    public const int MaxTopic = 2000;

    public static readonly IReadOnlyList<(string Label, string Text)> Examples =
    [
        ("Plan my weekend", "Plan my weekend."),
        ("What to cook", "What should I cook this week?"),
        ("Organize my home", "Help me organize my home."),
        ("Prepare for a trip", "Help me prepare for a trip."),
        ("Plan a date", "Plan a nice date."),
        ("Organize a party", "Help me organize a party."),
        ("Learn something new", "Help me learn something new."),
        ("Relax today", "Help me relax today."),
        ("Surprise me", "Surprise me with a few varied, practical and low-cost things to do."),
    ];

    public static string Label(PlanPeriod p) => p switch
    {
        PlanPeriod.Today => "Today", PlanPeriod.Tomorrow => "Tomorrow", PlanPeriod.Weekend => "This weekend",
        PlanPeriod.ThisWeek => "This week", PlanPeriod.None => "No deadline", _ => "Automatic",
    };

    public static string Wire(PlanPeriod p) => p switch
    {
        PlanPeriod.Today => "today", PlanPeriod.Tomorrow => "tomorrow", PlanPeriod.Weekend => "weekend",
        PlanPeriod.ThisWeek => "this_week", PlanPeriod.None => "none", _ => "automatic",
    };

    public static string Wire(PlanDetail d) => d switch { PlanDetail.Quick => "quick", PlanDetail.Detailed => "detailed", _ => "balanced" };

    public static string Wire(PlanMode m) => m switch { PlanMode.Alternative => "alternative", PlanMode.Refine => "refine", _ => "create" };

    private static string Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    /// <summary>The server's PlanPreview (contract/openapi.yaml) as an editable draft.</summary>
    public static PlanDraft DraftOf(JsonObject plan) => new()
    {
        Title = Str(plan["title"]),
        Description = Str(plan["description"]),
        Tasks = (plan["tasks"] as JsonArray ?? []).OfType<JsonObject>().Select(t => new PlanDraftTask
        {
            Title = Str(t["title"]),
            Description = Str(t["description"]),
            Date = DateOnly.TryParseExact(Str(t["suggestedDate"]), "yyyy-MM-dd", out var d) ? d : null,
            Minutes = t["estimatedMinutes"] is JsonValue m && m.TryGetValue<int>(out var n) ? n : null,
            Important = Str(t["priority"]) == "high",
            Subtasks = (t["subtasks"] as JsonArray ?? []).OfType<JsonObject>().Select(s => Str(s["title"])).Where(s => s.Trim().Length > 0).ToList(),
        }).ToList(),
    };

    /// <summary>The edited draft in the server's shape (sent with "Adjust my plan" and "Try another plan").</summary>
    public static JsonObject PlanOf(PlanDraft draft)
    {
        var tasks = new JsonArray();
        foreach (var t in draft.Tasks.Where(t => !string.IsNullOrWhiteSpace(t.Title)))
        {
            var subtasks = new JsonArray();
            foreach (var s in t.Subtasks.Where(s => s.Trim().Length > 0))
                subtasks.Add(new JsonObject { ["title"] = s.Trim() });
            tasks.Add(new JsonObject
            {
                ["title"] = t.Title.Trim(), ["description"] = t.Description.Trim(),
                ["suggestedDate"] = t.Date?.ToString("yyyy-MM-dd"), ["estimatedMinutes"] = t.Minutes,
                ["priority"] = t.Important ? "high" : "normal", ["subtasks"] = subtasks,
            });
        }
        return new JsonObject { ["title"] = draft.Title.Trim() is { Length: > 0 } title ? title : "Plan", ["description"] = draft.Description.Trim(), ["tasks"] = tasks };
    }

    /// <summary>A request with a fresh idempotency key (each intentional request gets its own).</summary>
    public static JsonObject RequestBody(string topic, PlanPeriod period, PlanDetail detail, PlanMode mode, string locale, string timeZone,
        string? instruction = null, PlanDraft? previous = null, string? requestId = null)
    {
        var body = new JsonObject
        {
            ["requestId"] = requestId ?? Guid.NewGuid().ToString(),
            ["topic"] = topic.Trim(), ["locale"] = locale, ["timeZone"] = timeZone,
            ["timePeriod"] = Wire(period), ["detail"] = Wire(detail), ["mode"] = Wire(mode), ["platform"] = "windows",
        };
        if (mode == PlanMode.Refine)
            body["instruction"] = (instruction ?? "").Trim();
        if (mode != PlanMode.Create && previous is not null)
            body["previousPlan"] = PlanOf(previous);
        return body;
    }

    /// <summary>Plain messages for the server's planning errors (the server's own message is used when it is specific).</summary>
    public static string ErrorMessage(string? code, string? fallback) => code switch
    {
        "NETWORK" => "You're offline. Plan for me needs a connection; your text is kept.",
        "FEATURE_DISABLED" => "Plan for me is unavailable right now. Your lists are still available.",
        "RATE_LIMITED" or "ATTEMPT_LIMIT" => string.IsNullOrWhiteSpace(fallback) ? "You've made several plans recently. Try again in a minute." : fallback,
        "CONCURRENCY_LIMIT" => "A plan is already being made. Wait for it to finish.",
        "SERVICE_BUSY" or "BUDGET_EXHAUSTED" => "Planning is temporarily unavailable. Your lists are still available.",
        "PROVIDER_TIMEOUT" => "Planning took too long. Try again; your text is kept.",
        "PROVIDER_UNAVAILABLE" or "INVALID_PROVIDER_OUTPUT" => "The plan could not be made this time. Try again; your text is kept.",
        "ACCOUNT_SUSPENDED" => "Plan for me is turned off for this account. Your lists are still available.",
        "PLAN_REQUIRED" => GatePlanBody,
        _ => string.IsNullOrWhiteSpace(fallback) ? "The plan could not be made. Try again." : fallback,
    };

    // The inline unlock banner (analytics spec §8.2): the same words on every client.
    public const string GateAccountTitle = "Unlock Magic with an Hey Genda account";
    public const string GateAccountBody = "Create an account or sign in, then choose a plan to use AI-powered productivity features. Your existing local tasks, notes and other data stay on your device unless you choose to synchronize them.";
    public const string GatePlanTitle = "Plan for me is part of Personal and Friends & Family";
    public const string GatePlanBody = "Your plan doesn't include AI features. Your tasks and lists are not affected. Payments are not open yet; plans can't be bought in the app.";
    public static Uri PlansUrl => new($"{BuildEnvironment.WebsiteOrigin}/pricing/");

    /// <summary>quota.entitled from GET /v1/planning/quota (or /usage): false only when the server says the plan has no Plan for me.</summary>
    public static bool Entitled(JsonObject response) =>
        response["quota"] is not JsonObject q || q["entitled"] is not JsonValue v || !v.TryGetValue<bool>(out var e) || e;

    /// <summary>The lines of Settings → Usage &amp; limits from GET /v1/planning/usage. Counts only, never costs.</summary>
    public static IReadOnlyList<string> UsageLines(JsonObject usage, Func<string, string> formatDate)
    {
        if (usage["available"] is not JsonValue a || !a.TryGetValue<bool>(out var available) || !available)
            return ["Plan for me is unavailable right now."];
        if (usage["quota"] is not JsonObject q)
            return [];
        if (!Entitled(usage))
            return ["Plan for me is part of Personal and Friends & Family. Your plan doesn't include it."];
        static int N(JsonObject? o, string key) => o?[key] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
        var who = Str(q["scope"]) == "tenant" ? "this space" : "you";
        var remaining = N(q, "remaining");
        var lines = new List<string>
        {
            $"{N(q, "used")} of {N(q, "limit")} plans used this month by {who}",
            $"{remaining} {(remaining == 1 ? "plan" : "plans")} left · resets {formatDate(Str(q["resets_at"]))}",
        };
        if (usage["own"] is JsonObject own && Str(q["scope"]) == "tenant")
            lines.Add($"{N(own, "own_successful_plans_this_month")} made by you");
        if (usage["limits"] is JsonObject limits && N(limits, "per_minute") > 0)
            lines.Add($"Up to {N(limits, "per_minute")} requests a minute, {N(limits, "per_hour")} an hour and {N(limits, "per_utc_day")} a day");
        return lines;
    }
}
