using System.Text.Json.Nodes;
using Alondra1.Core.Planning;
using Alondra1.Core.Tasks;

namespace Alondra1.Tests;

/// <summary>FEATURES_EXTENSION Part A on Windows: the Plan for me request and preview, and saving a plan as tasks.</summary>
public class PlanningTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);

    private static JsonObject Plan() => (JsonObject)JsonNode.Parse("""
        {"title":"Weekend","description":"Calm","tasks":[
          {"title":"Groceries","description":"Market","suggestedDate":"2026-11-28","estimatedMinutes":45,"priority":"high","subtasks":[{"title":"Bread"},{"title":"Fruit"}]},
          {"title":"Walk","suggestedDate":null,"estimatedMinutes":60},
          {"title":"Call grandma"}]}
        """)!;

    private static async Task<TaskBoard> Board()
    {
        var board = new TaskBoard(new MemoryTaskStore(), new FixedClock(Start), TimeZoneInfo.Utc);
        await board.LoadAsync();
        return board;
    }

    [Fact]
    public void Draft_round_trips_and_drops_blank_rows()
    {
        var d = PlanningModel.DraftOf(Plan());
        Assert.Equal(3, d.Tasks.Count);
        Assert.Equal(new DateOnly(2026, 11, 28), d.Tasks[0].Date);
        Assert.Equal(["Bread", "Fruit"], d.Tasks[0].Subtasks);
        Assert.True(d.Tasks[0].Important);
        Assert.Null(d.Tasks[1].Date);
        d.Tasks[1].Title = " ";
        var back = (JsonArray)PlanningModel.PlanOf(d)["tasks"]!;
        Assert.Equal(["Groceries", "Call grandma"], back.Select(t => t!["title"]!.GetValue<string>()));
    }

    [Fact]
    public void Request_has_fresh_ids_and_the_previous_plan_only_when_revising()
    {
        var d = PlanningModel.DraftOf(Plan());
        var a = PlanningModel.RequestBody(" weekend ", PlanPeriod.Weekend, PlanDetail.Quick, PlanMode.Create, "en-US", "Europe/Berlin", previous: d);
        var b = PlanningModel.RequestBody("weekend", PlanPeriod.Weekend, PlanDetail.Quick, PlanMode.Refine, "en-US", "Europe/Berlin", " cheaper ", d);
        Assert.NotEqual(a["requestId"]!.GetValue<string>(), b["requestId"]!.GetValue<string>());
        Assert.Equal("weekend", a["topic"]!.GetValue<string>());
        Assert.Equal("windows", a["platform"]!.GetValue<string>());
        Assert.Equal("weekend", a["timePeriod"]!.GetValue<string>());
        Assert.Null(a["previousPlan"]);
        Assert.Null(a["instruction"]);
        Assert.Equal("cheaper", b["instruction"]!.GetValue<string>());
        Assert.Equal(3, ((JsonArray)b["previousPlan"]!["tasks"]!).Count);
    }

    [Fact]
    public void Messages_and_usage_have_no_costs()
    {
        Assert.Contains("unavailable", PlanningModel.ErrorMessage("FEATURE_DISABLED", "x"));
        Assert.Equal("You've used this month's plans.", PlanningModel.ErrorMessage("QUOTA_EXCEEDED", "You've used this month's plans."));
        var usage = (JsonObject)JsonNode.Parse("""{"available":true,"quota":{"plan":"free","scope":"user","limit":10,"used":3,"remaining":7,"resets_at":"2026-12-01T00:00:00Z"},"limits":{"per_minute":3,"per_hour":10,"per_utc_day":20}}""")!;
        var lines = PlanningModel.UsageLines(usage, _ => "1 Dec");
        Assert.Equal("3 of 10 plans used this month by you", lines[0]);
        Assert.Equal("7 plans left · resets 1 Dec", lines[1]);
        Assert.DoesNotContain(lines, l => l.Contains('$'));
        usage["available"] = false;
        Assert.Equal(["Plan for me is unavailable right now."], PlanningModel.UsageLines(usage, _ => ""));
    }

    [Fact]
    public async Task Saves_selected_rows_as_one_undoable_change()
    {
        var board = await Board();
        var d = PlanningModel.DraftOf(Plan());
        d.Tasks[2].Include = false;
        var saved = await board.SavePlanAsync("Weekend", null, d.Tasks, includeDates: false, myDay: false);
        Assert.True(saved.NewList);
        var tasks = board.Tasks.Where(t => t.ListId == saved.ListId).OrderBy(t => t.Position).ToList();
        Assert.Equal(["Groceries", "Walk"], tasks.Select(t => t.Title));
        Assert.All(tasks, t => Assert.True(!t.Completed && t.DueDate is null && t.MyDayDate is null && t.Reminders.Count == 0));
        Assert.Equal("Market", tasks[0].Notes);
        Assert.Equal(["Bread", "Fruit"], tasks[0].Subtasks.Select(s => s.Title));
        Assert.Equal("Plan for me", board.UndoDescription);

        await board.UndoAsync();
        Assert.Null(board.FindList(saved.ListId));
        Assert.DoesNotContain(board.Tasks, t => saved.TaskIds.Contains(t.Id));
    }

    [Fact]
    public async Task Adds_after_the_tasks_of_a_list_with_dates_and_My_Day_when_chosen()
    {
        var board = await Board();
        var home = await board.AddListAsync("Home");
        await board.AddTaskAsync(home.Id, "Existing", atTop: false);
        var d = PlanningModel.DraftOf(Plan());
        var saved = await board.SavePlanAsync(null, home.Id, d.Tasks, includeDates: true, myDay: true);
        Assert.False(saved.NewList);
        var inHome = board.Tasks.Where(t => t.ListId == home.Id).OrderBy(t => t.Position).ToList();
        Assert.Equal(["Existing", "Groceries", "Walk", "Call grandma"], inHome.Select(t => t.Title));
        Assert.Equal(new DateOnly(2026, 11, 28), inHome[1].DueDate);
        Assert.Null(inHome[2].DueDate);
        Assert.All(inHome.Skip(1), t => Assert.Equal(board.Today, t.MyDayDate));

        await Assert.ThrowsAsync<ArgumentException>(() => board.SavePlanAsync(null, home.Id, d.Tasks.Select(t => { var c = t.Clone(); c.Include = false; return c; }).ToList(), false, false));
        await Assert.ThrowsAsync<ArgumentException>(() => board.SavePlanAsync(null, "missing", d.Tasks, false, false));
    }

    // Analytics spec §8.1/§8.2: a plan without Plan for me shows the plan banner; the words are the same everywhere.
    [Fact]
    public void PlanGateFollowsTheServer()
    {
        var notEntitled = (JsonObject)JsonNode.Parse("""{"enabled":true,"quota":{"plan":"free","limit":0,"used":0,"remaining":0,"entitled":false}}""")!;
        var entitled = (JsonObject)JsonNode.Parse("""{"enabled":true,"quota":{"plan":"personal","limit":100,"used":0,"remaining":100,"entitled":true}}""")!;
        var older = (JsonObject)JsonNode.Parse("""{"enabled":true,"quota":{"plan":"free","limit":10,"used":0,"remaining":10}}""")!;
        Assert.False(PlanningModel.Entitled(notEntitled));
        Assert.True(PlanningModel.Entitled(entitled));
        Assert.True(PlanningModel.Entitled(older)); // a server without the field: the form stays, the server decides
        Assert.Equal(PlanningModel.GatePlanBody, PlanningModel.ErrorMessage("PLAN_REQUIRED", "x"));
        Assert.EndsWith("/pricing/", PlanningModel.PlansUrl.ToString());
        var usage = (JsonObject)JsonNode.Parse("""{"available":true,"quota":{"plan":"free","scope":"user","limit":0,"used":0,"remaining":0,"resets_at":"2026-12-01T00:00:00Z","entitled":false}}""")!;
        Assert.Equal(["Plan for me is part of Personal and Friends & Family. Your plan doesn't include it."], PlanningModel.UsageLines(usage, _ => ""));
    }
}
