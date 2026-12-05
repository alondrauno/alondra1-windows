using System.Globalization;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using HeyGenda.Core.Cloud;
using HeyGenda.Core.Tasks;

namespace HeyGenda.App.Cloud;

/// <summary>
/// Shared lists on Windows (shared lists spec V2.1 §3.7, first version): the person's shared lists, New shared list,
/// Join with a code from the invitation email, and the selected list with ticks, progress, people and invitations.
/// Works online; the server decides every permission, the window only hides what a role cannot do. Shared tasks have
/// no attachments, and nothing from the person's own lists is uploaded.
/// </summary>
internal static class SharedListsUi
{
    private static Brush Muted => (Brush)Application.Current.FindResource("MutedBrush");

    private static TextBlock Text(string text, bool muted = false, double size = 13, bool bold = false)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size, Margin = new Thickness(0, 0, 0, 6) };
        if (muted)
            t.Foreground = Muted;
        if (bold)
            t.FontWeight = FontWeights.SemiBold;
        return t;
    }

    private static string Message(Exception e) => e switch
    {
        CloudApiException { Code: "NETWORK" } => "This needs a connection. Try again when you're online.",
        CloudApiException c => c.Message,
        HttpRequestException => "This needs a connection. Try again when you're online.",
        _ => "Something went wrong. Try again.",
    };

    /// <param name="inviteToken">From an invitation link: the window opens on that invitation (shown, never joined by itself).</param>
    public static async Task ShowAsync(Window owner, CloudController cloud, string? inviteToken = null)
    {
        if (cloud.Account is not { } account || !await account.IsSignedInAsync(CancellationToken.None))
        {
            Dialogs.Alert(owner, inviteToken is null
                ? "Shared lists need an Hey Genda account. Sign in or create one in Settings → Cloud. Joining and sharing are free."
                : "To join this shared list, sign in with the email address the invitation was sent to (Settings → Cloud), then open the link again. Joining is free.",
                "Shared lists");
            return;
        }

        var client = new SharedListsClient(account.Api);
        // This device's copy (§3.5): read first, refreshed when the server can be reached; ticks, new tasks and comments
        // made offline wait in its queue. Keyed by the account, so another account never sees it.
        var user = await account.UserIdAsync(CancellationToken.None) ?? await account.EmailAsync(CancellationToken.None) ?? "account";
        var sync = new SharedListsSync(account.Api, cloud.SharedListsCache ?? new MemorySharedListsCacheStore(), user);
        var pendingIds = (IReadOnlySet<string>)new HashSet<string>();
        var syncedAt = DateTimeOffset.MinValue;
        var waiting = 0;
        IReadOnlyList<string> notices = [];
        var window = Dialogs.Create("Shared lists", owner, 820, 680);
        var panel = Dialogs.Panel(window);
        var footer = Dialogs.Footer(window);
        footer.Children.Add(Dialogs.Button("Close", window.Close));

        IReadOnlyList<SharedList> lists = [];
        SharedList? current = null;
        SharedListDetail? detail = null;
        IReadOnlyList<SharedTask> tasks = [];
        SharedProgress? progress = null;
        IReadOnlyList<SharedInvite> invites = [];
        string? error = null;
        string? notice = null;
        var creating = false;
        var joining = false;
        var emailSettings = false;
        SharedEmailPrefs? emailPrefs = null;
        SharedInvitePreview? preview = null;
        string? openTask = null; // the task whose details and comments are shown
        string? thread = null; // "each on their own": the participant whose thread the owner reads
        IReadOnlyList<SharedComment> comments = [];
        var joinCode = new TextBox();
        AutomationProperties.SetName(joinCode, "Invitation code or link");
        if (inviteToken is not null)
        {
            joining = true;
            joinCode.Text = inviteToken;
        }

        async Task Run(Func<Task> action, string? done = null)
        {
            error = null;
            notice = null;
            try
            {
                await action();
                notice = done;
            }
            catch (Exception ex) when (ex is CloudApiException or HttpRequestException)
            {
                error = Message(ex);
            }

            await Reload();
        }

        async Task Reload()
        {
            try
            {
                lists = await sync.RefreshListsAsync(CancellationToken.None);
                var wanted = current;
                current = current is null ? null : lists.FirstOrDefault(l => l.Id == current.Id);
                if (wanted is not null && current is null)
                    notice = $"“{wanted.Name}” is no longer available to you; it was removed from this device.";
                if (current is not null && await sync.RefreshListAsync(current.Id, CancellationToken.None) is { } copy)
                {
                    Show(copy);
                    if (openTask is not null && tasks.All(t => t.Id != openTask))
                        openTask = null;
                    comments = openTask is not null && HasThread(current, tasks.First(t => t.Id == openTask))
                        ? await sync.RefreshThreadAsync(current.Id, openTask, ThreadUser(current) ?? "", CancellationToken.None)
                        : [];
                }
                else if (current is not null)
                {
                    notice = $"“{current.Name}” is no longer available to you; it was removed from this device.";
                    current = null;
                }

                waiting = await sync.PendingAsync(CancellationToken.None);
                notices = await sync.NoticesAsync(CancellationToken.None);
            }
            catch (Exception ex) when (ex is CloudApiException or HttpRequestException)
            {
                error = Message(ex);
            }

            Render();
        }

        void Show(SharedListCopy copy)
        {
            detail = copy.Detail;
            tasks = copy.Tasks;
            progress = copy.Progress;
            invites = copy.Invites;
            pendingIds = copy.PendingTaskIds;
            syncedAt = copy.SyncedAt;
        }

        // Who reads every participant's thread: the owner, and editors the server shows other people's progress to.
        bool SeesAll(SharedList list) => list.Role == SharedRole.Owner ||
            (list.Role == SharedRole.Editor && progress is { } p && p.People.Any(x => x.Label != "you"));

        string? ThreadUser(SharedList list) => list.Mode == SharedMode.Individual && SeesAll(list) ? thread : null;

        bool HasThread(SharedList list, SharedTask t) => list.Mode != SharedMode.Individual
            || (list.Role == SharedRole.Participant && t.MyState is not null) || (SeesAll(list) && thread is not null);

        void Render()
        {
            panel.Children.Clear();
            panel.Children.Add(Text("Lists you share with other people. Joining and sharing are free; your own lists stay private.", muted: true));
            if (error is not null)
            {
                var e = Text(error);
                e.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
                AutomationProperties.SetLiveSetting(e, AutomationLiveSetting.Assertive);
                panel.Children.Add(e);
            }

            if (notice is not null)
                panel.Children.Add(Text(notice));

            // The lists, then New and Join.
            var picker = new ComboBox { MinWidth = 320, Margin = new Thickness(0, 0, 8, 0) };
            AutomationProperties.SetName(picker, "Shared list");
            foreach (var l in lists)
                picker.Items.Add($"{l.Name}  ·  {SharedLists.Describe(l.Mode).Label}  ·  {SharedLists.Label(l.Role)}");
            picker.SelectedIndex = current is null ? -1 : lists.ToList().FindIndex(l => l.Id == current.Id);
            picker.SelectionChanged += async (_, _) =>
            {
                if (picker.SelectedIndex < 0 || picker.SelectedIndex >= lists.Count || lists[picker.SelectedIndex].Id == current?.Id)
                    return;
                current = lists[picker.SelectedIndex];
                creating = joining = emailSettings = false;
                await Reload();
            };
            var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 8) };
            if (lists.Count > 0)
                top.Children.Add(picker);
            top.Children.Add(Dialogs.Button("New shared list", () => { creating = true; joining = false; emailSettings = false; Render(); }));
            top.Children.Add(Dialogs.Button("Join with a code", () => { joining = true; creating = false; emailSettings = false; Render(); }));
            top.Children.Add(Dialogs.Button("Email settings", async () =>
            {
                creating = joining = false;
                emailSettings = true;
                try
                {
                    error = null;
                    emailPrefs = await client.EmailPrefsAsync(CancellationToken.None);
                }
                catch (Exception ex) when (ex is CloudApiException or HttpRequestException)
                {
                    error = Message(ex);
                    emailSettings = false;
                }

                Render();
            }));
            panel.Children.Add(top);
            if (lists.Count == 0 && !creating && !joining)
                panel.Children.Add(Text("You have no shared lists yet. Create one, or join with the code from an invitation email.", muted: true));

            if (emailSettings && emailPrefs is not null)
                RenderEmailSettings(emailPrefs);
            else if (creating)
                RenderCreate();
            else if (joining)
                RenderJoin();
            else if (current is not null && detail is not null)
                RenderList(current, detail);
        }

        // Which shared-list emails this account gets (§3.7): only about what concerns the person, at most one every
        // 10 minutes; lists everyone ticks together send none per change.
        void RenderEmailSettings(SharedEmailPrefs prefs)
        {
            panel.Children.Add(Dialogs.Subtitle("Shared list emails"));
            panel.Children.Add(Text("Emails go only to the person a change concerns, at most one every 10 minutes. Lists everyone ticks together send none.", muted: true));
            CheckBox Box(string label, bool value)
            {
                var box = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(0, 2, 0, 4) };
                panel.Children.Add(box);
                return box;
            }

            var assigned = Box("Email me when a task is assigned or given to me", prefs.Assigned);
            var feedback = Box("Email me when there is feedback for me, or a submission note on my list", prefs.Feedback);
            var due = Box("Email me in the morning when a task of mine is due today", prefs.Due);
            var digest = new ComboBox { MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Left };
            var periods = new[] { ("off", "Never"), ("daily", "Daily"), ("weekly", "Weekly") };
            foreach (var (_, label) in periods)
                digest.Items.Add(label);
            digest.SelectedIndex = Math.Max(0, Array.FindIndex(periods, p => p.Item1 == prefs.Digest));
            panel.Children.Add(Dialogs.Labeled("Summary of completed tasks in lists I manage", digest));
            panel.Children.Add(Dialogs.ButtonRow(
                Dialogs.Primary("Save", async () =>
                {
                    var next = new SharedEmailPrefs(assigned.IsChecked == true, feedback.IsChecked == true, due.IsChecked == true,
                        periods[Math.Max(0, digest.SelectedIndex)].Item1, SharedListsClient.LocalTimeZone());
                    await Run(() => client.SetEmailPrefsAsync(next, CancellationToken.None), "Email settings saved.");
                    if (error is null)
                        emailSettings = false;
                    Render();
                }),
                Dialogs.Button("Cancel", () => { emailSettings = false; Render(); })));
        }

        void RenderCreate()
        {
            panel.Children.Add(Dialogs.Subtitle("New shared list"));
            panel.Children.Add(Text("A new, empty list that you can share. Your other lists stay private; nothing else is uploaded.", muted: true));
            var name = new TextBox { MaxLength = 100 };
            panel.Children.Add(Dialogs.Labeled("Name", name));
            var choice = SharedMode.Collaborative;
            foreach (var mode in new[] { SharedMode.Collaborative, SharedMode.Assigned, SharedMode.Individual })
            {
                var (label, help) = SharedLists.Describe(mode);
                var radio = new RadioButton
                {
                    GroupName = "mode", IsChecked = mode == SharedMode.Collaborative, Margin = new Thickness(0, 0, 0, 6),
                    Content = new StackPanel { Children = { Text(label, bold: true), Text(help, muted: true) } },
                };
                AutomationProperties.SetName(radio, label);
                radio.Checked += (_, _) => choice = mode;
                panel.Children.Add(radio);
            }

            panel.Children.Add(Text("This can't be changed later.", muted: true));
            panel.Children.Add(Dialogs.ButtonRow(
                Dialogs.Primary("Create", async () =>
                {
                    if (string.IsNullOrWhiteSpace(name.Text))
                        return;
                    SharedList? made = null;
                    await Run(async () => made = await client.CreateAsync(name.Text, choice, CancellationToken.None));
                    if (made is not null)
                    {
                        cloud.Track(HeyGenda.Core.Telemetry.UsageEvent.SharedListCreated(SharedLists.Wire(choice)));
                        creating = false;
                        current = made;
                        await Reload();
                    }
                }),
                Dialogs.Button("Cancel", () => { creating = false; Render(); })));
            name.Focus();
        }

        void RenderJoin()
        {
            panel.Children.Add(Dialogs.Subtitle("Join a shared list"));
            panel.Children.Add(Text("Paste the code or the link from the invitation email. Sign in with the address it was sent to.", muted: true));
            panel.Children.Add(Dialogs.Labeled("Invitation code or link", joinCode));
            if (preview is { } p)
            {
                var (label, help) = SharedLists.Describe(p.Mode);
                panel.Children.Add(Text($"{p.ListName}  ·  {label}", bold: true));
                panel.Children.Add(Text(help, muted: true));
                panel.Children.Add(Text($"{p.InvitedBy} invited you as {SharedLists.Label(p.Role).ToLower(CultureInfo.CurrentCulture)}. " +
                    "They will see your email address; you'll see this list and nothing else of theirs."));
                panel.Children.Add(Dialogs.ButtonRow(
                    Dialogs.Primary("Join the list", async () =>
                    {
                        SharedList? joined = null;
                        await Run(async () => joined = await client.AcceptAsync(SharedListsClient.TokenFrom(joinCode.Text), CancellationToken.None));
                        if (joined is not null)
                        {
                            cloud.Track(HeyGenda.Core.Telemetry.UsageEvent.SharedListJoined);
                            joining = false;
                            preview = null;
                            joinCode.Text = "";
                            current = joined;
                            await Reload();
                        }
                    }),
                    Dialogs.Button("Decline", async () =>
                    {
                        await Run(() => client.DeclineAsync(SharedListsClient.TokenFrom(joinCode.Text), CancellationToken.None), "Invitation declined.");
                        joining = false;
                        preview = null;
                        joinCode.Text = "";
                        Render();
                    })));
            }
            else
            {
                panel.Children.Add(Dialogs.ButtonRow(
                    Dialogs.Primary("Show the invitation", async () =>
                    {
                        if (string.IsNullOrWhiteSpace(joinCode.Text))
                            return;
                        try
                        {
                            error = null;
                            preview = await client.PreviewAsync(SharedListsClient.TokenFrom(joinCode.Text), CancellationToken.None);
                        }
                        catch (Exception ex) when (ex is CloudApiException or HttpRequestException)
                        {
                            error = Message(ex);
                        }

                        Render();
                    }),
                    Dialogs.Button("Cancel", () => { joining = false; Render(); })));
            }
        }

        void RenderList(SharedList list, SharedListDetail d)
        {
            var me = d.Members.FirstOrDefault(m => m.IsMe);
            var (modeLabel, modeHelp) = SharedLists.Describe(list.Mode);
            panel.Children.Add(Dialogs.Title(list.Name));
            var others = list.MemberCount - 1;
            panel.Children.Add(Text($"{modeLabel} · you are {SharedLists.Label(list.Role).ToLower(CultureInfo.CurrentCulture)} · " +
                (others <= 0 ? "shared with nobody yet" : $"shared with {others} {(others == 1 ? "person" : "people")}") + ". " + modeHelp, muted: true));
            if (progress is { Total: > 0 } pr)
            {
                var bar = new ProgressBar { Maximum = pr.Total, Value = pr.Completed, Height = 6, Width = 240, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 4) };
                AutomationProperties.SetName(bar, $"{pr.Completed} of {pr.Total} done");
                panel.Children.Add(bar);
                panel.Children.Add(Text($"{pr.Completed} of {pr.Total} done", muted: true));
            }

            if (sync.Offline || waiting > 0)
            {
                var when = syncedAt > DateTimeOffset.MinValue ? $" from {syncedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}" : "";
                var line = (sync.Offline ? $"Offline. Showing this device's copy{when}. " : "") +
                    (waiting > 0 ? $"{waiting} {(waiting == 1 ? "change waits" : "changes wait")} to be sent" + (sync.Offline ? "; they are sent when you're back online." : ".") : "");
                var status = Text(line);
                AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
                panel.Children.Add(status);
            }

            if (notices.Count > 0)
            {
                foreach (var n in notices)
                {
                    var refusedChange = Text(n);
                    refusedChange.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
                    panel.Children.Add(refusedChange);
                }

                panel.Children.Add(Dialogs.Button("Dismiss", async () => { await sync.DismissNoticesAsync(CancellationToken.None); notices = []; Render(); }));
            }

            if (SharedLists.CanEdit(list.Role))
            {
                var title = new TextBox { MaxLength = 500, MinWidth = 360, Margin = new Thickness(0, 0, 8, 0) };
                AutomationProperties.SetName(title, "Add a shared task");
                var assign = new ComboBox { MinWidth = 160, Margin = new Thickness(0, 0, 8, 0), Visibility = list.Mode == SharedMode.Assigned ? Visibility.Visible : Visibility.Collapsed };
                AutomationProperties.SetName(assign, "Assign to");
                var people = d.Members.Where(m => m.Role != SharedRole.Viewer).ToList();
                assign.Items.Add("Not assigned");
                foreach (var m in people)
                    assign.Items.Add(m.Label);
                assign.SelectedIndex = 0;
                var due = new DatePicker { Width = 140, Margin = new Thickness(0, 0, 8, 0) };
                AutomationProperties.SetName(due, "Due date");
                var repeat = new ComboBox { MinWidth = 130, Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
                AutomationProperties.SetName(repeat, "Repeat");
                repeat.Items.Add("Doesn't repeat");
                foreach (var f in Enum.GetValues<RecurrenceFrequency>())
                    repeat.Items.Add(f.ToString());
                repeat.SelectedIndex = 0;
                repeat.ToolTip = "Pick a due date to repeat";
                due.SelectedDateChanged += (_, _) =>
                {
                    repeat.IsEnabled = due.SelectedDate is not null;
                    if (due.SelectedDate is null)
                        repeat.SelectedIndex = 0;
                };
                var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 6) };
                row.Children.Add(title);
                row.Children.Add(assign);
                row.Children.Add(due);
                row.Children.Add(repeat);
                row.Children.Add(Dialogs.Primary("Add", async () =>
                {
                    if (string.IsNullOrWhiteSpace(title.Text))
                        return;
                    var assignee = assign.SelectedIndex > 0 ? people[assign.SelectedIndex - 1].UserId : null;
                    DateOnly? dueDate = due.SelectedDate is { } d ? DateOnly.FromDateTime(d) : null;
                    RecurrenceFrequency? every = dueDate is not null && repeat.SelectedIndex > 0 ? (RecurrenceFrequency)(repeat.SelectedIndex - 1) : null;
                    var body = SharedListsClient.TaskBody(list, title.Text, assignee, dueDate, every);
                    await Run(() => sync.AddTaskAsync(list.Id, body, CancellationToken.None)); // queued: sent now, or when back online
                }));
                panel.Children.Add(row);
            }

            if (tasks.Count == 0)
                panel.Children.Add(Text(SharedLists.CanEdit(list.Role) ? "No tasks yet. Add the first one above." : "No tasks yet.", muted: true));
            foreach (var t in tasks)
            {
                var done = SharedLists.StateFor(list.Mode, t) == SharedState.Completed;
                var extra = list.Mode == SharedMode.Assigned && t.AssigneeUserId is { } a ? $"  ·  {d.Members.FirstOrDefault(m => m.UserId == a)?.Label ?? "a member"}" : "";
                if (t.DueDate is { } dueOn)
                    extra += $"  ·  Due {dueOn.ToString("d", CultureInfo.CurrentCulture)}";
                if (t.Recurrence is { } rule)
                    extra += $"  ·  {Recurrence.Describe(rule)}";
                if (t.CommentCount > 0)
                    extra += $"  ·  {t.CommentCount} {(t.CommentCount == 1 ? "comment" : "comments")}";
                if (t.ReopenReason is { } reason)
                    extra += $"  ·  Reopened: {reason}";
                if (pendingIds.Contains(t.Id))
                    extra += "  ·  Waiting to sync";
                var check = new CheckBox
                {
                    IsChecked = done, IsEnabled = SharedLists.CanTick(list, me?.UserId, t), Margin = new Thickness(0, 2, 8, 2),
                    Content = new TextBlock { Text = t.Title + extra, TextWrapping = TextWrapping.Wrap, TextDecorations = done ? TextDecorations.Strikethrough : null },
                };
                AutomationProperties.SetName(check, t.Title);
                var task = t;
                check.Click += async (_, _) => await Run(() => sync.SetStateAsync(list.Id, task.Id, done ? SharedState.NotStarted : SharedState.Completed, CancellationToken.None));
                var line = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
                if (SharedLists.CanEdit(list.Role))
                {
                    var delete = new Button { Content = "Delete", Style = (Style)Application.Current.FindResource("QuietButton") };
                    AutomationProperties.SetName(delete, "Delete " + t.Title);
                    delete.Click += async (_, _) =>
                    {
                        if (Dialogs.Alert(window, $"Delete “{task.Title}” for everyone?", "Shared lists", MessageBoxButton.OKCancel) == MessageBoxResult.OK)
                            await Run(() => client.DeleteTaskAsync(list.Id, task.Id, CancellationToken.None));
                    };
                    DockPanel.SetDock(delete, Dock.Right);
                    line.Children.Add(delete);
                }

                var details = new Button { Content = openTask == t.Id ? "Hide details" : "Details", Style = (Style)Application.Current.FindResource("QuietButton") };
                AutomationProperties.SetName(details, (openTask == t.Id ? "Hide details of " : "Details and comments of ") + t.Title);
                details.Click += async (_, _) =>
                {
                    openTask = openTask == task.Id ? null : task.Id;
                    thread ??= progress?.People.FirstOrDefault(x => x.Label != "you").UserId is { Length: > 0 } first ? first : null;
                    await Reload();
                };
                DockPanel.SetDock(details, Dock.Right);
                line.Children.Add(details);
                line.Children.Add(check);
                panel.Children.Add(line);
                if (openTask == t.Id)
                    panel.Children.Add(RenderDetail(list, t));
            }

            if (progress is { People.Count: > 1 } byPerson)
            {
                panel.Children.Add(Dialogs.Subtitle("Progress by person"));
                foreach (var (_, label, completed, total) in byPerson.People)
                    panel.Children.Add(Text($"{label}: {completed} of {total}"));
            }

            panel.Children.Add(Dialogs.Subtitle("People"));
            foreach (var m in d.Members)
            {
                var line = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
                if (list.Role == SharedRole.Owner && m.Role != SharedRole.Owner)
                {
                    var member = m;
                    var remove = new Button { Content = "Remove", Style = (Style)Application.Current.FindResource("QuietButton") };
                    AutomationProperties.SetName(remove, "Remove " + m.Label);
                    remove.Click += async (_, _) =>
                    {
                        if (Dialogs.Alert(window, $"Remove {member.Label} from the list?", "Shared lists", MessageBoxButton.OKCancel) == MessageBoxResult.OK)
                            await Run(() => client.RemoveMemberAsync(list.Id, member.UserId, CancellationToken.None));
                    };
                    DockPanel.SetDock(remove, Dock.Right);
                    line.Children.Add(remove);
                }

                line.Children.Add(Text($"{m.Label}  ·  {SharedLists.Label(m.Role)}"));
                panel.Children.Add(line);
            }

            if (list.Role == SharedRole.Owner)
            {
                var email = new TextBox { MinWidth = 300, Margin = new Thickness(0, 0, 8, 0) };
                AutomationProperties.SetName(email, "Invite by email");
                var role = new ComboBox { MinWidth = 220, Margin = new Thickness(0, 0, 8, 0) };
                AutomationProperties.SetName(role, "Role");
                var roles = new[] { (SharedRole.Participant, "completes tasks"), (SharedRole.Editor, "writes and assigns tasks"), (SharedRole.Viewer, "can only read") };
                foreach (var (r, help) in roles)
                    role.Items.Add($"{SharedLists.Label(r)} ({help})");
                role.SelectedIndex = 0;
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 4) };
                row.Children.Add(email);
                row.Children.Add(role);
                row.Children.Add(Dialogs.Primary("Invite", async () =>
                {
                    if (string.IsNullOrWhiteSpace(email.Text))
                        return;
                    var to = email.Text.Trim();
                    await Run(() => client.InviteAsync(list.Id, to, roles[Math.Max(0, role.SelectedIndex)].Item1, CancellationToken.None),
                        $"Invitation sent to {to}. It works for 7 days.");
                }));
                panel.Children.Add(Text("Invite by email", bold: true));
                panel.Children.Add(row);
                panel.Children.Add(Text("Joining is free. People sign in with the invited address; nothing else of yours is shared. Attachments are not part of shared lists.", muted: true));
                foreach (var i in invites)
                {
                    var invite = i;
                    var line = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
                    var revoke = new Button { Content = "Revoke", Style = (Style)Application.Current.FindResource("QuietButton") };
                    AutomationProperties.SetName(revoke, "Revoke the invitation to " + i.Email);
                    revoke.Click += async (_, _) => await Run(() => client.RevokeInviteAsync(list.Id, invite.Id, CancellationToken.None));
                    DockPanel.SetDock(revoke, Dock.Right);
                    line.Children.Add(revoke);
                    line.Children.Add(Text($"{i.Email}  ·  {SharedLists.Label(i.Role)}  ·  until {i.ExpiresAt.ToLocalTime():d}", muted: true));
                    panel.Children.Add(line);
                }
            }

            var emails = new CheckBox
            {
                Content = "Email me about this list (what is assigned or given to me, feedback, due today)", IsChecked = !list.Muted, Margin = new Thickness(0, 10, 0, 2),
            };
            emails.Click += async (_, _) => await Run(() => client.SetMutedAsync(list.Id, emails.IsChecked != true, CancellationToken.None));
            panel.Children.Add(emails);
            panel.Children.Add(Text("This list is kept on this device, so you can read it and tick tasks offline. If you lose access, the copy is removed the next time this device is online; a device that stays offline keeps its copy until then. Signing out removes it.", muted: true));
            var end = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            if (list.Role == SharedRole.Owner)
            {
                end.Children.Add(Dialogs.Danger("Delete shared list", async () =>
                {
                    if (Dialogs.Alert(window, $"Delete “{list.Name}” for everyone? This can't be undone.", "Shared lists", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
                        return;
                    await Run(() => client.DeleteAsync(list.Id, CancellationToken.None));
                    current = null;
                    await Reload();
                }));
            }
            else if (me is not null)
            {
                end.Children.Add(Dialogs.Button("Leave list", async () =>
                {
                    if (Dialogs.Alert(window, $"Leave “{list.Name}”?", "Shared lists", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
                        return;
                    await Run(() => client.RemoveMemberAsync(list.Id, me.UserId, CancellationToken.None));
                    current = null;
                    await Reload();
                }));
            }

            panel.Children.Add(end);
        }

        // A task opened in its list: instructions, the repeat rule and its comments (§3.4). In "each on their own" lists each
        // participant talks with the owner in their own thread; the owner picks whose and can ask for corrections.
        UIElement RenderDetail(SharedList list, SharedTask t)
        {
            var box = new StackPanel { Margin = new Thickness(28, 0, 0, 10) };
            var border = new Border { Child = box, BorderThickness = new Thickness(1, 0, 0, 0), Padding = new Thickness(10, 4, 0, 4), Margin = new Thickness(8, 0, 0, 6) };
            border.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            AutomationProperties.SetName(border, "Details: " + t.Title);
            if (t.Notes.Length > 0)
                box.Children.Add(Text(t.Notes));
            if (t.Recurrence is { } rule)
            {
                box.Children.Add(Text($"{Recurrence.Describe(rule)}. When this one is done or its date has passed, the next one appears as a separate task; this one keeps its history.", muted: true));
                if (SharedLists.CanEdit(list.Role))
                    box.Children.Add(Dialogs.Button("Stop repeating", async () => await Run(() => client.StopRepeatingAsync(list.Id, t, CancellationToken.None))));
            }
            else if (t.SeriesId is not null)
            {
                box.Children.Add(Text("An earlier instance of a repeating task.", muted: true));
            }

            box.Children.Add(Dialogs.Subtitle("Comments"));
            var individual = list.Mode == SharedMode.Individual;
            if (individual && SeesAll(list))
            {
                var others = progress?.People.Where(x => x.Label != "you").ToList() ?? [];
                if (others.Count == 0)
                {
                    box.Children.Add(Text("Nobody has this task yet.", muted: true));
                }
                else
                {
                    var who = new ComboBox { MinWidth = 240, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6) };
                    foreach (var x in others)
                        who.Items.Add(x.Label);
                    who.SelectedIndex = Math.Max(0, others.FindIndex(x => x.UserId == thread));
                    who.SelectionChanged += async (_, _) =>
                    {
                        thread = others[Math.Max(0, who.SelectedIndex)].UserId;
                        await Reload();
                    };
                    box.Children.Add(Dialogs.Labeled("Thread with", who));
                }
            }

            if (!HasThread(list, t))
            {
                box.Children.Add(Text("In this list, comments are between each participant and the owner.", muted: true));
                return border;
            }

            if (individual)
                box.Children.Add(Text($"Only {(SeesAll(list) ? "this participant" : "you")}, the owner and editors allowed to see progress can read this thread.", muted: true));
            if (comments.Count == 0)
                box.Children.Add(Text("No comments yet.", muted: true));
            foreach (var c in comments)
            {
                var kind = c.Kind switch { SharedCommentKind.Submission => "  ·  Submission", SharedCommentKind.Correction => "  ·  Corrections requested", _ => "" };
                var line = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                if (!c.Pending && (c.Mine || list.Role == SharedRole.Owner))
                {
                    var comment = c;
                    var delete = new Button { Content = "Delete", Style = (Style)Application.Current.FindResource("QuietButton") };
                    AutomationProperties.SetName(delete, "Delete comment");
                    delete.Click += async (_, _) => await Run(() => client.DeleteCommentAsync(list.Id, t.Id, comment.Id, CancellationToken.None));
                    DockPanel.SetDock(delete, Dock.Right);
                    line.Children.Add(delete);
                }

                line.Children.Add(new StackPanel
                {
                    Children =
                    {
                        Text($"{(c.Mine ? "You" : c.Author)}  ·  {(c.Pending ? "Waiting to send" : c.CreatedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture))}{kind}", muted: true, size: 12),
                        Text(c.Body),
                    },
                });
                box.Children.Add(line);
            }

            var canWrite = individual ? list.Role == SharedRole.Participant || SharedLists.CanEdit(list.Role) : list.Role != SharedRole.Viewer;
            if (!canWrite)
                return border;
            var text = new TextBox { MaxLength = 2000, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 48 };
            box.Children.Add(Dialogs.Labeled("Write a comment", text));
            var submission = new CheckBox { Content = "This is my submission note", Margin = new Thickness(0, 4, 8, 4) };
            var buttons = new WrapPanel();
            if (individual && list.Role == SharedRole.Participant)
                buttons.Children.Add(submission);
            buttons.Children.Add(Dialogs.Primary("Send", async () =>
            {
                if (string.IsNullOrWhiteSpace(text.Text))
                    return;
                await Run(() => sync.AddCommentAsync(list.Id, t.Id, ThreadUser(list) ?? "", text.Text, submission.IsChecked == true, CancellationToken.None));
            }));
            if (individual && SeesAll(list) && SharedLists.CanEdit(list.Role) && thread is { } participant)
            {
                buttons.Children.Add(Dialogs.Button("Ask for corrections", async () =>
                {
                    if (string.IsNullOrWhiteSpace(text.Text))
                        return;
                    await Run(() => client.AskForCorrectionsAsync(list.Id, t.Id, participant, text.Text, CancellationToken.None), "Their task is open again, with your reason in the thread.");
                }));
            }

            box.Children.Add(buttons);
            return border;
        }

        window.Loaded += async (_, _) =>
        {
            if (inviteToken is not null)
            {
                // Opened from an invitation link: show what the invitation is for at once.
                try
                {
                    preview = await client.PreviewAsync(inviteToken, CancellationToken.None);
                }
                catch (Exception ex) when (ex is CloudApiException or HttpRequestException)
                {
                    error = Message(ex);
                }
            }

            // This device's copy at once (also offline), then the server's.
            lists = await sync.ListsAsync(CancellationToken.None);
            if (lists.Count > 0)
            {
                current = lists[0];
                if (await sync.ListAsync(current.Id, CancellationToken.None) is { } cached)
                    Show(cached);
                waiting = await sync.PendingAsync(CancellationToken.None);
                Render();
            }

            await Reload();
            if (current is null && lists.Count > 0)
            {
                current = lists[0];
                await Reload();
            }
        };
        Render();
        window.ShowDialog();
    }
}
