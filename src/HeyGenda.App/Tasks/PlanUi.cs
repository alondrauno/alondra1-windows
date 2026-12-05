using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using HeyGenda.App.ViewModels;
using HeyGenda.Core.Planning;

namespace HeyGenda.App.Tasks;

/// <summary>
/// Plan for me on Windows (FEATURES_EXTENSION Part A §3–§4 and C.3): the dialog from the To-do sidebar, below New list,
/// and Settings → Usage &amp; limits. Nothing is saved until the user saves; generation needs an Hey Genda account.
/// </summary>
public static class PlanUi
{
    private const string NewList = "new";
    private const string MyDay = "myday";

    private static Brush Muted => (Brush)Application.Current.FindResource("MutedBrush");

    private static PlanningClient? Client(MainViewModel model) =>
        model.Cloud.Account is { } account ? new PlanningClient(account, model.Cloud.Engine) : null;

    private static TextBlock Text(string text, double size = 13, bool muted = false, bool wrap = true)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, Margin = new Thickness(0, 0, 0, 8) };
        if (muted)
            block.Foreground = Muted;
        return block;
    }

    /// <summary>An expander header that follows the theme (the default header text is not themed).</summary>
    private static TextBlock Header(string text, bool muted = false)
    {
        var block = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        block.SetResourceReference(TextBlock.ForegroundProperty, muted ? "MutedBrush" : "TextBrush");
        return block;
    }

    private static StackPanel Row(params UIElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        foreach (var c in children)
            row.Children.Add(c);
        return row;
    }

    /// <summary>Opens Plan for me. <paramref name="demo"/> (snapshots only) starts on a preview without any network call.</summary>
    public static void Show(Window owner, MainViewModel model, PlanDraft? demo = null)
    {
        var todo = model.Todo;
        var client = Client(model);
        var window = Dialogs.Create("Plan for me", owner, 720, 760);
        var panel = Dialogs.Panel(window);
        var footer = Dialogs.Footer(window);
        // The unlock banner with usage statistics on (analytics spec §8.2): shown once per window and gate, a choice,
        // or closed without one.
        string? shownGate = null;
        var chose = false;
        void GateShown(string gate)
        {
            if (shownGate == gate)
                return;
            if (shownGate is not null && !chose)
                model.Track(HeyGenda.Core.Telemetry.UsageEvent.GateDismissed(shownGate));
            shownGate = gate;
            chose = false;
            model.Track(HeyGenda.Core.Telemetry.UsageEvent.GateShown(gate));
        }
        Action PlansChosen(string gate) => () => { chose = true; model.Track(HeyGenda.Core.Telemetry.UsageEvent.GateClicked(gate, "view_plans")); };
        window.Closed += (_, _) => { if (shownGate is not null && !chose) model.Track(HeyGenda.Core.Telemetry.UsageEvent.GateDismissed(shownGate)); };

        var topic = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90, MaxLength = PlanningModel.MaxTopic + 1, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetName(topic, "What do you want to plan?");
        var period = new ComboBox { ItemsSource = Enum.GetValues<PlanPeriod>().Select(PlanningModel.Label).ToList(), SelectedIndex = 0, Width = 180 };
        AutomationProperties.SetName(period, "Time");
        var detail = new ComboBox { ItemsSource = new[] { "Quick", "Balanced", "Detailed" }, SelectedIndex = 1, Width = 180 };
        AutomationProperties.SetName(detail, "Detail");

        PlanDraft? draft = demo;
        PlanDraft? previous = null;
        var edited = false;
        var working = false;
        var generation = 0;
        CancellationTokenSource? cts = null;
        string? failure = null;
        PlanningException? failed = null;
        var signedIn = false;
        var planGate = false; // the space's plan has no Plan for me (analytics spec §8.1)
        var destination = NewList;
        var includeDates = false;
        string? tagId = null;
        // Built once: its controls keep their parent across re-renders.
        var options = new Expander { Header = Header("Options"), Margin = new Thickness(0, 0, 0, 8) };
        var optionPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        optionPanel.Children.Add(Dialogs.Row("Time", period));
        optionPanel.Children.Add(Dialogs.Row("Detail", detail));
        options.Content = optionPanel;
        Button? createButton = null;
        TextBlock? tooLongText = null;
        TextBlock? placeholder = null;
        topic.TextChanged += (_, _) =>
        {
            if (createButton is not null)
                createButton.IsEnabled = signedIn && !planGate && topic.Text.Trim().Length > 0 && topic.Text.Length <= PlanningModel.MaxTopic;
            if (placeholder is not null)
                placeholder.Visibility = topic.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (tooLongText is not null)
                tooLongText.Visibility = topic.Text.Length > PlanningModel.MaxTopic ? Visibility.Visible : Visibility.Collapsed;
        };

        void Render()
        {
            panel.Children.Clear();
            footer.Children.Clear();
            createButton = null;
            window.Title = draft is null ? "Plan for me" : "Your plan";
            if (draft is null)
                RenderInput();
            else
                RenderPreview(draft);
        }

        UIElement? Failure()
        {
            if (failure is null)
                return null;
            var box = new StackPanel { Margin = new Thickness(0, 4, 0, 8) };
            var message = failed is { Code: "CLARIFICATION_REQUIRED", Question: { } q } ? $"One more detail: {q} Add it to your text and try again." : failure;
            var text = Text(message);
            text.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Assertive);
            box.Children.Add(text);
            if (failed?.Code == "QUOTA_EXCEEDED")
            {
                if (DateTimeOffset.TryParse(failed.ResetsAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
                    box.Children.Add(Text("More plans are available on " + at.ToLocalTime().ToString("f", CultureInfo.CurrentCulture) + ".", muted: true));
                box.Children.Add(Dialogs.ButtonRow(Dialogs.Button("Usage & limits", () => { window.Close(); Dialogs.ShowSettings(owner, model, UsageSection); })));
            }
            return box;
        }

        void RenderInput()
        {
            panel.Children.Add(Dialogs.Title("Plan for me"));
            panel.Children.Add(Text("Tell us what you have in mind.", muted: true));
            // The placeholder is drawn over the box, as in the search box; the box keeps its accessible name.
            if (topic.Parent is Panel oldHost)
                oldHost.Children.Remove(topic);
            var host = new Grid();
            host.Children.Add(topic);
            var hint = new TextBlock { Text = "I want to...", IsHitTestVisible = false, Margin = new Thickness(14, 10, 0, 0), Foreground = Muted, Visibility = topic.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed };
            host.Children.Add(hint);
            placeholder = hint;
            panel.Children.Add(host);
            var tooLong = Text($"Keep it under {PlanningModel.MaxTopic} characters.");
            tooLong.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            tooLong.Visibility = topic.Text.Length > PlanningModel.MaxTopic ? Visibility.Visible : Visibility.Collapsed;
            panel.Children.Add(tooLong);
            tooLongText = tooLong;
            panel.Children.Add(Dialogs.Subtitle("Looking for inspiration?"));
            var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            var showAll = false;
            void FillChips()
            {
                chips.Children.Clear();
                foreach (var (label, text) in showAll ? PlanningModel.Examples : PlanningModel.Examples.Take(6))
                {
                    var chip = new Button { Content = label, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 3, 10, 3), IsEnabled = !working };
                    chip.Click += (_, _) => { topic.Text = text; topic.Focus(); topic.CaretIndex = topic.Text.Length; };
                    chips.Children.Add(chip);
                }
                if (!showAll)
                {
                    var more = new Button { Content = "More ideas", Style = (Style)Application.Current.FindResource("QuietButton"), Margin = new Thickness(0, 0, 6, 6) };
                    more.Click += (_, _) => { showAll = true; FillChips(); };
                    chips.Children.Add(more);
                }
            }
            FillChips();
            panel.Children.Add(chips);
            panel.Children.Add(options);
            panel.Children.Add(Text("AI-assisted suggestions. You're always in control. What you type here is sent to the Hey Genda planning service and its AI provider (Azure OpenAI) to make the plan; nothing else from your account is sent. Don't enter confidential information.", 12, muted: true));
            if (!signedIn)
            {
                GateShown("account");
                panel.Children.Add(Gate(PlanningModel.GateAccountTitle, PlanningModel.GateAccountBody + " Sign in or create an account in Settings → Cloud.", PlansChosen("account")));
            }
            else if (planGate)
            {
                GateShown("plan");
                panel.Children.Add(Gate(PlanningModel.GatePlanTitle, PlanningModel.GatePlanBody, PlansChosen("plan")));
            }
            if (Failure() is { } f)
                panel.Children.Add(f);

            if (working)
            {
                var progress = new ProgressBar { IsIndeterminate = true, Height = 4, Margin = new Thickness(0, 4, 0, 8) };
                panel.Children.Add(progress);
                Dialogs.Hint(window, "Putting your plan together…");
                footer.Children.Add(Dialogs.Button("Cancel", () => { generation++; cts?.Cancel(); working = false; Dialogs.Hint(window, ""); Render(); }));
            }
            else
            {
                var create = Dialogs.Primary("Create my plan", () => Generate(PlanMode.Create, null));
                create.IsEnabled = signedIn && !planGate && topic.Text.Trim().Length > 0 && topic.Text.Length <= PlanningModel.MaxTopic;
                AutomationProperties.SetAutomationId(create, "CreatePlan");
                createButton = create;
                footer.Children.Add(Dialogs.Button("Not now", window.Close));
                footer.Children.Add(create);
            }
        }

        void RenderPreview(PlanDraft d)
        {
            if (previous is { } p)
                panel.Children.Add(Row(Text("This is a new plan.", muted: true), Dialogs.Button("Go back to the previous plan", () => { draft = p; previous = null; Render(); })));
            var title = new TextBox { Text = d.Title, MaxLength = 120 };
            title.TextChanged += (_, _) => { d.Title = title.Text; edited = true; };
            panel.Children.Add(Dialogs.Labeled("List name", title));
            if (d.Description.Length > 0)
                panel.Children.Add(Text(d.Description, muted: true));

            var count = Text("", muted: true);
            AutomationProperties.SetLiveSetting(count, AutomationLiveSetting.Polite);
            void Count() => count.Text = $"{d.Selected.Count} of {d.Tasks.Count} tasks selected";
            Count();
            count.VerticalAlignment = VerticalAlignment.Center;
            count.Margin = new Thickness(0, 0, 12, 0);
            panel.Children.Add(Row(count,
                Dialogs.Button("Select all", () => { d.Tasks.ForEach(t => t.Include = true); edited = true; Render(); }),
                Dialogs.Button("Select none", () => { d.Tasks.ForEach(t => t.Include = false); edited = true; Render(); })));

            for (var i = 0; i < d.Tasks.Count; i++)
            {
                var index = i;
                var t = d.Tasks[i];
                var card = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 6) };
                card.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
                var body = new StackPanel();
                var head = new DockPanel();
                var include = new CheckBox { IsChecked = t.Include, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                AutomationProperties.SetName(include, "Include " + t.Title);
                include.Click += (_, _) => { t.Include = include.IsChecked == true; edited = true; Count(); };
                DockPanel.SetDock(include, Dock.Left);
                head.Children.Add(include);
                var actions = new StackPanel { Orientation = Orientation.Horizontal };
                DockPanel.SetDock(actions, Dock.Right);
                var up = new Button { Content = "↑", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(4, 0, 0, 0), IsEnabled = index > 0, ToolTip = "Move up" };
                AutomationProperties.SetName(up, "Move " + t.Title + " up");
                up.Click += (_, _) => { d.Tasks.RemoveAt(index); d.Tasks.Insert(index - 1, t); edited = true; Render(); };
                var down = new Button { Content = "↓", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(4, 0, 0, 0), IsEnabled = index < d.Tasks.Count - 1, ToolTip = "Move down" };
                AutomationProperties.SetName(down, "Move " + t.Title + " down");
                down.Click += (_, _) => { d.Tasks.RemoveAt(index); d.Tasks.Insert(index + 1, t); edited = true; Render(); };
                var remove = new Button { Content = "Remove", Margin = new Thickness(4, 0, 0, 0) };
                AutomationProperties.SetName(remove, "Remove " + t.Title);
                remove.Click += (_, _) => { d.Tasks.Remove(t); edited = true; Render(); };
                actions.Children.Add(up);
                actions.Children.Add(down);
                actions.Children.Add(remove);
                head.Children.Add(actions);
                var name = new TextBox { Text = t.Title, MaxLength = 200, VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(name, $"Task {index + 1}");
                name.TextChanged += (_, _) => { t.Title = name.Text; edited = true; Count(); };
                head.Children.Add(name);
                body.Children.Add(head);

                var meta = string.Join(" · ", new[]
                {
                    t.Date?.ToString("D", CultureInfo.CurrentCulture),
                    t.Minutes is { } m ? $"{m} min" : null,
                    t.Subtasks.Count > 0 ? $"{t.Subtasks.Count} steps" : null,
                    t.Important ? "Important" : null,
                }.Where(x => x is not null));
                var more = new Expander { Header = Header(meta.Length > 0 ? meta : "Details", muted: true), Margin = new Thickness(26, 4, 0, 0) };
                AutomationProperties.SetName(more, "Details of " + t.Title);
                var details = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
                var notes = new TextBox { Text = t.Description, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 48 };
                notes.TextChanged += (_, _) => { t.Description = notes.Text; edited = true; };
                details.Children.Add(Dialogs.Labeled("Details", notes));
                var date = new DatePicker { SelectedDate = t.Date?.ToDateTime(TimeOnly.MinValue), Width = 200, HorizontalAlignment = HorizontalAlignment.Left };
                date.SelectedDateChanged += (_, _) => { t.Date = date.SelectedDate is { } v ? DateOnly.FromDateTime(v) : null; edited = true; };
                details.Children.Add(Dialogs.Labeled("Suggested date", date));
                var important = Dialogs.Check("Important", t.Important);
                important.Click += (_, _) => { t.Important = important.IsChecked == true; edited = true; };
                details.Children.Add(important);
                details.Children.Add(Dialogs.Subtitle("Steps"));
                for (var j = 0; j < t.Subtasks.Count; j++)
                {
                    var stepIndex = j;
                    var step = new TextBox { Text = t.Subtasks[j], Width = 420 };
                    AutomationProperties.SetName(step, $"Step {j + 1} of {t.Title}");
                    step.TextChanged += (_, _) => { t.Subtasks[stepIndex] = step.Text; edited = true; };
                    var drop = new Button { Content = "Remove", Margin = new Thickness(6, 0, 0, 0) };
                    AutomationProperties.SetName(drop, $"Remove step {j + 1}");
                    drop.Click += (_, _) => { t.Subtasks.RemoveAt(stepIndex); edited = true; Render(); };
                    details.Children.Add(Row(step, drop));
                }
                if (t.Subtasks.Count < 10)
                    details.Children.Add(Dialogs.ButtonRow(Dialogs.Button("Add step", () => { t.Subtasks.Add(""); edited = true; Render(); })));
                more.Content = details;
                body.Children.Add(more);
                card.Child = body;
                panel.Children.Add(card);
            }
            panel.Children.Add(Dialogs.ButtonRow(Dialogs.Button("+ Add a task", () => { d.Tasks.Add(new PlanDraftTask()); edited = true; Render(); })));

            panel.Children.Add(Dialogs.Subtitle("Adjust my plan"));
            var instruction = new TextBox { MaxLength = 2000, Width = 460, HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(instruction, "How should the plan change?");
            panel.Children.Add(instruction);
            panel.Children.Add(Text("Your instruction and the plan as edited above are sent to make a new version; this plan stays until you go on.", 12, muted: true));
            var adjust = Dialogs.Button("Adjust my plan", () => Generate(PlanMode.Refine, instruction.Text));
            adjust.IsEnabled = false;
            instruction.TextChanged += (_, _) => adjust.IsEnabled = instruction.Text.Trim().Length > 0 && !working;
            var another = Dialogs.Button("Try another plan", () => Generate(PlanMode.Alternative, null));
            another.IsEnabled = !working;
            panel.Children.Add(Dialogs.ButtonRow(adjust, another));
            if (working)
                panel.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 4, Margin = new Thickness(0, 4, 0, 8) });

            panel.Children.Add(Dialogs.Subtitle("Save"));
            var lists = todo.PlanDestinations();
            var choices = new List<(string Id, string Name)> { (NewList, "A new list"), (MyDay, "My Day") };
            choices.AddRange(lists);
            var target = new ComboBox { ItemsSource = choices.Select(c => c.Name).ToList(), SelectedIndex = Math.Max(0, choices.FindIndex(c => c.Id == destination)), Width = 260 };
            AutomationProperties.SetName(target, "Save to");
            panel.Children.Add(Dialogs.Row("Save to", target));
            var tags = model.TagBoard?.Tags ?? [];
            if (tags.Count > 0)
            {
                var tagChoices = new List<(string? Id, string Name)> { (null, "No tag") };
                tagChoices.AddRange(tags.Select(x => ((string?)x.Id, "#" + x.Name)));
                var tag = new ComboBox { ItemsSource = tagChoices.Select(c => c.Name).ToList(), SelectedIndex = Math.Max(0, tagChoices.FindIndex(c => c.Id == tagId)), Width = 260 };
                AutomationProperties.SetName(tag, "Tag (optional)");
                tag.SelectionChanged += (_, _) => tagId = tagChoices.ElementAtOrDefault(tag.SelectedIndex).Id;
                panel.Children.Add(Dialogs.Row("Tag", tag));
            }
            var dates = Dialogs.Check("Include suggested due dates", includeDates);
            dates.Click += (_, _) => includeDates = dates.IsChecked == true;
            panel.Children.Add(dates);
            if (Failure() is { } f)
                panel.Children.Add(f);

            var save = Dialogs.Primary(destination == NewList ? "Save as a list" : "Add to my list", async () =>
            {
                failure = null;
                failed = null;
                var myDay = destination == MyDay;
                try
                {
                    await todo.SavePlanAsync(d, destination == NewList ? d.Title : null, destination is NewList or MyDay ? null : destination, includeDates, myDay, tagId);
                    model.Track(HeyGenda.Core.Telemetry.UsageEvent.PlanResult("saved"));
                    edited = false;
                    window.Close();
                }
                catch (ArgumentException ex)
                {
                    failure = ex.Message;
                    Render();
                }
            });
            target.SelectionChanged += (_, _) =>
            {
                destination = choices.ElementAtOrDefault(target.SelectedIndex).Id ?? NewList;
                save.Content = destination == NewList ? "Save as a list" : "Add to my list";
            };
            save.IsEnabled = !working;
            footer.Children.Add(Dialogs.Button("Not now", window.Close));
            footer.Children.Add(save);
        }

        async void Generate(PlanMode mode, string? instruction)
        {
            if (client is null || working)
                return;
            var mine = ++generation;
            working = true;
            failure = null;
            failed = null;
            cts = new CancellationTokenSource();
            Render();
            var body = PlanningModel.RequestBody(topic.Text.Trim().Length > 0 ? topic.Text : draft?.Title ?? "", (PlanPeriod)Math.Max(0, period.SelectedIndex),
                (PlanDetail)Math.Max(0, detail.SelectedIndex), mode, CultureInfo.CurrentUICulture.Name is { Length: > 0 } n ? n : "en",
                TimeZoneInfo.Local.HasIanaId ? TimeZoneInfo.Local.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id, out var iana) ? iana : "UTC",
                instruction, draft);
            try
            {
                var plan = await client.GenerateAsync(body, cts.Token);
                if (mine != generation)
                    return;
                if (draft is not null && mode != PlanMode.Create)
                    previous = draft;
                if (draft is not null)
                    model.Track(HeyGenda.Core.Telemetry.UsageEvent.PlanResult("regenerated"));
                draft = PlanningModel.DraftOf(plan);
                edited = false;
            }
            catch (PlanningException ex) when (ex.Code == "PLAN_REQUIRED")
            {
                if (mine != generation)
                    return;
                planGate = true;
            }
            catch (PlanningException ex)
            {
                if (mine != generation)
                    return;
                failed = ex;
                failure = PlanningModel.ErrorMessage(ex.Code, ex.Message);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception) when (mine == generation)
            {
                failure = "The plan could not be made. Try again.";
            }
            finally
            {
                if (mine == generation)
                {
                    working = false;
                    Dialogs.Hint(window, "");
                }
            }
            if (mine == generation && window.IsLoaded)
                Render();
        }

        window.Closing += (_, e) =>
        {
            if (draft is not null && edited)
            {
                if (Dialogs.Alert(window, "Close without saving? Your edits to this plan are discarded.", "Plan for me", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
                {
                    e.Cancel = true;
                    return;
                }
                model.Track(HeyGenda.Core.Telemetry.UsageEvent.PlanResult("discarded"));
            }
            generation++;
            cts?.Cancel();
        };
        window.Loaded += async (_, _) =>
        {
            signedIn = demo is not null || (client is not null && await client.IsSignedInAsync(CancellationToken.None));
            if (signedIn && demo is null && client is not null)
            {
                try { planGate = !PlanningModel.Entitled(await client.QuotaAsync(CancellationToken.None)); }
                catch (Exception) { /* offline or unavailable: the form stays; generate reports any problem */ }
            }
            Render();
            if (draft is null)
                topic.Focus();
        };
        Render();
        window.ShowDialog();
    }

    /// <summary>The inline unlock banner in the feature surface (analytics spec §8.2), never a start-up pop-up.</summary>
    private static Border Gate(string title, string body, Action onPlans)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        var plans = Dialogs.Button("View plans", () =>
        {
            onPlans();
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(PlanningModel.PlansUrl.ToString()) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { /* no browser */ }
        });
        plans.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(plans);
        var border = new Border { Child = panel, Padding = new Thickness(12), Margin = new Thickness(0, 4, 0, 8), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
        border.SetResourceReference(Border.BackgroundProperty, "SubtleBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        AutomationProperties.SetName(border, title);
        return border;
    }

    /// <summary>The position of Usage &amp; limits in Settings (see Dialogs.ShowSettings).</summary>
    public const string UsageSection = "Usage & limits";

    /// <summary>Settings → Usage &amp; limits: the account's Plan for me allowance (counts only, never costs).</summary>
    public static StackPanel UsagePage(MainViewModel model)
    {
        var page = new StackPanel();
        page.Children.Add(Dialogs.Title("Usage & limits"));
        page.Children.Add(Dialogs.Subtitle("Plan for me", first: true));
        var body = new StackPanel();
        page.Children.Add(body);
        var client = Client(model);
        page.Loaded += async (_, _) =>
        {
            body.Children.Clear();
            if (client is null || !await client.IsSignedInAsync(CancellationToken.None))
            {
                body.Children.Add(Text("Sign in to see your Plan for me allowance.", muted: true));
                return;
            }
            body.Children.Add(Text("Loading…", muted: true));
            try
            {
                var usage = await client.UsageAsync(CancellationToken.None);
                body.Children.Clear();
                if (usage["quota"] is JsonObject q && q["limit"]?.GetValue<int>() is > 0 and var limit && usage["available"]?.GetValue<bool>() == true)
                {
                    var bar = new ProgressBar { Maximum = limit, Value = q["used"]?.GetValue<int>() ?? 0, Height = 8, Width = 320, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) };
                    AutomationProperties.SetName(bar, "Plans used this month");
                    body.Children.Add(bar);
                }
                foreach (var line in PlanningModel.UsageLines(usage, iso => DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at.ToLocalTime().ToString("d", CultureInfo.CurrentCulture) : iso))
                    body.Children.Add(Text(line));
            }
            catch (PlanningException ex)
            {
                body.Children.Clear();
                body.Children.Add(Text(ex.Code == "NETWORK" ? "You're offline; usage shows when you're back online." : "Usage is unavailable right now.", muted: true));
            }
        };
        return page;
    }

    /// <summary>Demo only (--dialog=plan snapshots): a preview as the service would return it. No personal data.</summary>
    public static PlanDraft SampleDraft() => PlanningModel.DraftOf((JsonObject)JsonNode.Parse("""
        {"title":"Calm weekend","description":"Rest, a few errands and something nice to look forward to.","tasks":[
          {"title":"Farmers market","description":"Fruit, bread and flowers","estimatedMinutes":60,"priority":"normal","subtasks":[{"title":"Bring bags"},{"title":"Check opening hours"}]},
          {"title":"Long walk in the park","estimatedMinutes":90},
          {"title":"Cook something new","description":"Pick a recipe on Friday","estimatedMinutes":75,"priority":"high"},
          {"title":"Movie night","estimatedMinutes":120}]}
        """)!);
}
