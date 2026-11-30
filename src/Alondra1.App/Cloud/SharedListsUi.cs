using System.Globalization;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Alondra1.Core.Cloud;

namespace Alondra1.App.Cloud;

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
        CloudApiException { Code: "NETWORK" } => "Shared lists need a connection. Try again when you're online.",
        CloudApiException c => c.Message,
        HttpRequestException => "Shared lists need a connection. Try again when you're online.",
        _ => "Something went wrong. Try again.",
    };

    public static async Task ShowAsync(Window owner, CloudController cloud)
    {
        if (cloud.Account is not { } account || !await account.IsSignedInAsync(CancellationToken.None))
        {
            Dialogs.Alert(owner, "Shared lists need an Alondra1 account. Sign in or create one in Settings → Cloud. Joining and sharing are free.", "Shared lists");
            return;
        }

        var client = new SharedListsClient(account.Api);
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
        SharedInvitePreview? preview = null;
        var joinCode = new TextBox();
        AutomationProperties.SetName(joinCode, "Invitation code or link");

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
                lists = await client.ListsAsync(CancellationToken.None);
                current = current is null ? null : lists.FirstOrDefault(l => l.Id == current.Id);
                if (current is not null)
                {
                    detail = await client.GetAsync(current.Id, CancellationToken.None);
                    tasks = await client.TasksAsync(current.Id, CancellationToken.None);
                    progress = await client.ProgressAsync(current.Id, CancellationToken.None);
                    invites = current.Role == SharedRole.Owner ? await client.InvitesAsync(current.Id, CancellationToken.None) : [];
                }
            }
            catch (Exception ex) when (ex is CloudApiException or HttpRequestException)
            {
                error = Message(ex);
            }

            Render();
        }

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
                creating = joining = false;
                await Reload();
            };
            var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 8) };
            if (lists.Count > 0)
                top.Children.Add(picker);
            top.Children.Add(Dialogs.Button("New shared list", () => { creating = true; joining = false; Render(); }));
            top.Children.Add(Dialogs.Button("Join with a code", () => { joining = true; creating = false; Render(); }));
            panel.Children.Add(top);
            if (lists.Count == 0 && !creating && !joining)
                panel.Children.Add(Text("You have no shared lists yet. Create one, or join with the code from an invitation email.", muted: true));

            if (creating)
                RenderCreate();
            else if (joining)
                RenderJoin();
            else if (current is not null && detail is not null)
                RenderList(current, detail);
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
                        cloud.Track(Alondra1.Core.Telemetry.UsageEvent.SharedListCreated(SharedLists.Wire(choice)));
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
                            cloud.Track(Alondra1.Core.Telemetry.UsageEvent.SharedListJoined);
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
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
                row.Children.Add(title);
                row.Children.Add(assign);
                row.Children.Add(Dialogs.Primary("Add", async () =>
                {
                    if (string.IsNullOrWhiteSpace(title.Text))
                        return;
                    var assignee = assign.SelectedIndex > 0 ? people[assign.SelectedIndex - 1].UserId : null;
                    await Run(() => client.AddTaskAsync(list, title.Text, assignee, CancellationToken.None));
                }));
                panel.Children.Add(row);
            }

            if (tasks.Count == 0)
                panel.Children.Add(Text(SharedLists.CanEdit(list.Role) ? "No tasks yet. Add the first one above." : "No tasks yet.", muted: true));
            foreach (var t in tasks)
            {
                var done = SharedLists.StateFor(list.Mode, t) == SharedState.Completed;
                var extra = list.Mode == SharedMode.Assigned && t.AssigneeUserId is { } a ? $"  ·  {d.Members.FirstOrDefault(m => m.UserId == a)?.Label ?? "a member"}" : "";
                if (t.ReopenReason is { } reason)
                    extra += $"  ·  Reopened: {reason}";
                var check = new CheckBox
                {
                    IsChecked = done, IsEnabled = SharedLists.CanTick(list, me?.UserId, t), Margin = new Thickness(0, 2, 8, 2),
                    Content = new TextBlock { Text = t.Title + extra, TextWrapping = TextWrapping.Wrap, TextDecorations = done ? TextDecorations.Strikethrough : null },
                };
                AutomationProperties.SetName(check, t.Title);
                var task = t;
                check.Click += async (_, _) => await Run(() => client.SetStateAsync(list.Id, task.Id, done ? SharedState.NotStarted : SharedState.Completed, CancellationToken.None));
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

                line.Children.Add(check);
                panel.Children.Add(line);
            }

            if (progress is { People.Count: > 1 } byPerson)
            {
                panel.Children.Add(Dialogs.Subtitle("Progress by person"));
                foreach (var (label, completed, total) in byPerson.People)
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

        window.Loaded += async (_, _) =>
        {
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
