using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HeyGenda.App.Shell;
using HeyGenda.App.ViewModels;
using HeyGenda.Core.Config;
using HeyGenda.Core.Mail;
using HeyGenda.Core.Security;
using HeyGenda.Core.Sync;
using Microsoft.Win32;

namespace HeyGenda.App;

/// <summary>
/// Hey Genda's secondary windows. They share one frame (<see cref="Create"/>): a native title bar that follows the theme,
/// a scrolling body with standard padding, and a fixed footer for actions. Controls come from the shared styles in
/// Themes/Controls.xaml, so a control created here looks like the same control in the main window.
/// </summary>
public static class Dialogs
{
    private sealed class Parts
    {
        public required Grid Root { get; init; }
        public required ContentControl Body { get; init; }
        public required Border Footer { get; init; }
        public required TextBlock Hint { get; init; }
        public required StackPanel Actions { get; init; }
    }

    private static readonly ConditionalWeakTable<Window, Parts> Frames = new();

    // ---------- Welcome ----------

    public static void ShowWelcome(Window owner, MainViewModel model)
    {
        var window = Create("Hey Genda", owner, 440, sizeToContent: true);
        var panel = Panel(window);
        panel.Children.Add(Title("Set up Hey Genda"));
        panel.Children.Add(Note("Add a mailbox or import your configuration to get started."));
        var actions = Footer(window);
        actions.Children.Add(Button("Import configuration", () =>
        {
            window.Close();
            ShowImport(owner, model);
        }));
        actions.Children.Add(Primary("Add an account", () =>
        {
            window.Close();
            ShowAccount(owner, model, null);
        }));
        window.ShowDialog();
    }

    // ---------- Settings ----------

    /// <param name="section">The section to open by its name ("Background", "Cloud"…); Features when null or not shown.</param>
    public static void ShowSettings(Window owner, MainViewModel model, string? section = null)
    {
        var window = Create("Settings", owner, 800, 640, scroll: false);
        window.MinWidth = 620;
        window.MinHeight = 480;
        Action featuresChanged = () => { };
        var features = FeaturesPage(window, model, () => featuresChanged());

        // Appearance
        var appearance = Page();
        appearance.Children.Add(Title("Appearance"));
        var theme = new ComboBox { ItemsSource = Enum.GetNames<ThemePreference>(), SelectedItem = model.Config.Appearance.Theme.ToString(), Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
        appearance.Children.Add(Labeled("Theme", theme));
        appearance.Children.Add(Subtitle("Colors"));
        appearance.Children.Add(Note("Adjust the palette of either theme. Hey Genda checks that each value is a color; check that text stays readable."));
        appearance.Children.Add(ButtonRow(
            Button("Edit light colors", () => EditPalette(window, model, true)),
            Button("Edit dark colors", () => EditPalette(window, model, false))));

        // Background
        var background = new BackgroundEditor(window, model);
        var backgroundPage = Page();
        backgroundPage.Children.Add(background.Build());

        // Mail: reading format, remote images, trusted senders, and the reading layout (the same values as View settings).
        var reading = model.Config.Reading;
        var mail = Page();
        mail.Children.Add(Title("Mail"));
        mail.Children.Add(Subtitle("Reading", first: true));
        var format = new ComboBox { ItemsSource = new[] { "HTML when available", "Plain text" }, SelectedIndex = reading.PreferHtml ? 0 : 1, Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
        System.Windows.Automation.AutomationProperties.SetName(format, "Open messages as");
        mail.Children.Add(Labeled("Open messages as", format));
        mail.Children.Add(Note("Every message can still be switched with HTML | Plain text above the message. Scripts, forms, and other active content never run."));
        // Sending (Mail UI spec §3.2): which account New mail uses in the All accounts view. Replies always use the account
        // that received the message, and an account's own view always uses that account.
        mail.Children.Add(Subtitle("Sending"));
        var sendChoices = new List<(string? Id, string Label)> { (null, "Ask each time") };
        sendChoices.AddRange(model.Config.Accounts.Select(a => ((string?)a.Id, HeyGenda.Core.Mail.ComposeIdentity.Label(a))));
        var sendFrom = new ComboBox { ItemsSource = sendChoices.Select(c => c.Label).ToList(), Width = 360, HorizontalAlignment = HorizontalAlignment.Left,
            SelectedIndex = Math.Max(0, sendChoices.FindIndex(c => c.Id is not null && c.Id == reading.DefaultSendAccountId)) };
        System.Windows.Automation.AutomationProperties.SetName(sendFrom, "Send new mail from");
        mail.Children.Add(Labeled("Send new mail from", sendFrom));
        mail.Children.Add(Note("Used for New mail in the All accounts view. Replies and forwards always come from the account that received the message."));
        mail.Children.Add(Subtitle("Images"));
        var images = new ComboBox { ItemsSource = new[] { "Ask before loading", "Always load" }, SelectedIndex = reading.RemoteImages == RemoteImagePolicy.Ask ? 0 : 1, Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
        System.Windows.Automation.AutomationProperties.SetName(images, "Remote images");
        mail.Children.Add(Labeled("Remote images", images));
        mail.Children.Add(Note("Pictures inside a message always show, also offline. Remote images are downloaded from the sender's servers: "
            + "loading them tells those servers that the message was opened and reveals this PC's internet address. Hey Genda has no image proxy, "
            + "so this is never anonymous. Obvious tracking pixels stay blocked either way."));
        mail.Children.Add(Subtitle("Trusted senders"));
        var senders = new System.Collections.ObjectModel.ObservableCollection<string>(reading.TrustedSenders);
        var trusted = new ListBox { MinHeight = 60, MaxHeight = 160, Width = 360, HorizontalAlignment = HorizontalAlignment.Left, ItemsSource = senders };
        System.Windows.Automation.AutomationProperties.SetName(trusted, "Trusted senders");
        var noSenders = Note("No trusted senders yet.");
        var remove = Button("Remove", () =>
        {
            if (trusted.SelectedItem is string sender)
                senders.Remove(sender);
        });
        void ShowSenders()
        {
            trusted.Visibility = senders.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            noSenders.Visibility = senders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            remove.IsEnabled = senders.Count > 0;
        }

        senders.CollectionChanged += (_, _) => ShowSenders();
        ShowSenders();
        mail.Children.Add(noSenders);
        mail.Children.Add(trusted);
        mail.Children.Add(ButtonRow(remove));
        mail.Children.Add(Note("Remote images from these senders always load. Add a sender with “Always load from …” above a message."));
        mail.Children.Add(Subtitle("Layout"));
        var density = new ComboBox { ItemsSource = Enum.GetNames<Density>(), SelectedItem = model.Config.Appearance.Density.ToString(), Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
        var readingDock = new ComboBox { ItemsSource = Enum.GetNames<HeyGenda.Core.Layout.DockEdge>(), SelectedItem = model.Config.Layout.ReadingDock.ToString(), Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
        var foldersDock = new ComboBox { ItemsSource = new[] { "Left", "Right", "Hidden" }, SelectedItem = model.Config.Layout.FoldersDock.ToString(), Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
        mail.Children.Add(Labeled("Message rows", density));
        mail.Children.Add(Labeled("Reading pane", readingDock));
        mail.Children.Add(Labeled("Folders", foldersDock));

        // Accounts
        var accounts = Page();
        accounts.Children.Add(Title("Accounts"));
        if (model.Config.Accounts.Count == 0)
            accounts.Children.Add(Note("No accounts yet."));
        foreach (var account in model.Config.Accounts.ToList())
        {
            var card = new Border { Style = (Style)Application.Current.FindResource("Card"), Padding = new Thickness(14, 10, 10, 10), Margin = new Thickness(0, 0, 0, 8) };
            var line = new DockPanel();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(buttons, Dock.Right);
            buttons.Children.Add(Button("Edit", () => ShowAccount(window, model, account)));
            var target = account.Mode == AccountMode.Personal ? AccountMode.Online : AccountMode.Personal;
            buttons.Children.Add(Button(target == AccountMode.Personal ? "Make Personal" : "Make Online", async () =>
            {
                try
                {
                    var discard = false;
                    if (target == AccountMode.Online)
                    {
                        var answer = Alert(window, "Personal mode keeps a local copy and an outbox. Switch to Online only after you export anything you want to keep. Discard pending sends and remove the local copy?", "Hey Genda", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                        if (answer != MessageBoxResult.Yes)
                            return;
                        discard = true;
                    }

                    await model.ChangeModeAsync(account, target, discard);
                    window.Close();
                }
                catch (Exception ex)
                {
                    Alert(window, ex.Message, "Hey Genda");
                }
            }));
            buttons.Children.Add(Button("Delete", async () =>
            {
                try
                {
                    var pending = await model.PendingSendCountAsync(account);
                    var message = $"Delete {account.DisplayName} ({account.Address}) from Hey Genda?\n\n"
                        + "This removes the account's settings, saved password and sign-in, and everything Hey Genda keeps for it on this PC: the local mail copy, attachment files, and outbox."
                        + (pending > 0 ? $"\n\n{pending} unsent message{(pending == 1 ? "" : "s")} in the outbox will be discarded." : "")
                        + "\n\nMail on the server is not changed.";
                    if (Alert(window, message, "Delete account", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                        return;
                    await model.DeleteAccountAsync(account);
                    window.Close();
                }
                catch (Exception ex)
                {
                    Alert(window, ex.Message, "Hey Genda");
                }
            }));
            line.Children.Add(buttons);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = account.DisplayName, FontWeight = FontWeights.SemiBold, FontSize = 14 });
            text.Children.Add(new TextBlock { Text = $"{account.Address} · {account.Mode}", Style = (Style)Application.Current.FindResource("HelperText") });
            line.Children.Add(text);
            card.Child = line;
            accounts.Children.Add(card);
        }

        accounts.Children.Add(ButtonRow(Button("Add an account", () => ShowAccount(window, model, null))));

        // Connections (OAuth)
        var connections = Page();
        connections.Children.Add(Title("Connections"));
        connections.Children.Add(Note("Enter public client ids only. Hey Genda never stores a client secret."));
        var microsoft = Field(model.Config.OAuth.MicrosoftClientId);
        var tenant = Field(model.Config.OAuth.MicrosoftTenant);
        var google = Field(model.Config.OAuth.GoogleClientId);
        connections.Children.Add(Row("Microsoft client id", microsoft, 150));
        connections.Children.Add(Row("Microsoft tenant", tenant, 150));
        connections.Children.Add(Row("Google client id", google, 150));
        connections.Children.Add(Subtitle("Features"));
        var calendar = Check("Calendar", model.Config.OAuth.Calendar);
        var tasks = Check("To-do", model.Config.OAuth.Tasks);
        var contacts = Check("Contacts", model.Config.OAuth.Contacts);
        var notes = Check("Notes", model.Config.OAuth.Notes);
        connections.Children.Add(calendar);
        connections.Children.Add(tasks);
        connections.Children.Add(contacts);
        connections.Children.Add(notes);
        connections.Children.Add(Note("These permissions are requested only after you enable the feature and sign in."));

        // Data
        var data = Page();
        data.Children.Add(Title("Data"));
        data.Children.Add(Subtitle("Configuration", first: true));
        data.Children.Add(ButtonRow(
            Button("Import…", () => ShowImport(window, model)),
            Button("Export…", () =>
            {
                var dialog = new SaveFileDialog { Filter = "JSON|*.json", FileName = "heygenda-config.json" };
                if (dialog.ShowDialog(window) == true)
                {
                    var json = model.ExportTo(dialog.FileName);
                    var secrets = ConfigWorkflow.FindSecretMaterial(json);
                    Alert(window, secrets.Count == 0 ? "Exported settings. No secrets were included." : "Export contained unexpected secret fields.", "Hey Genda");
                }
            })));
        data.Children.Add(Subtitle("Storage"));
        var usage = model.DiskUsage();
        data.Children.Add(Note($"Personal database {usage.Database / 1024} KB · attachment files {usage.Files / 1024} KB"));
        if (model.Config.Accounts.FirstOrDefault() is { } first)
        {
            data.Children.Add(ButtonRow(Button("Remove unpinned attachment files", async () =>
            {
                await model.CleanupAttachmentsAsync(first.Id);
                Alert(window, "Unpinned attachment files were removed.", "Hey Genda");
            })));
        }

        // Optional usage statistics (analytics spec §6): the Web and Android choice and words; applied at once.
        if (model.Usage is { } stats)
        {
            data.Children.Add(Subtitle("Usage statistics"));
            var share = Check("Share usage statistics", stats.Enabled);
            System.Windows.Automation.AutomationProperties.SetAutomationId(share, "UsageStatistics");
            share.Click += (_, _) => { stats.SetEnabled(share.IsChecked == true); share.IsChecked = stats.Enabled; };
            data.Children.Add(share);
            data.Children.Add(Note("Off unless you turn it on. Helps us see which features are used: counts of actions such as “task created” or "
                + "“list shared”, the app version and that this is the Windows app, with a random number for this installation. Never the "
                + "text of tasks, lists, notes or mail, search words, names or email addresses. Turning it off deletes what has not been sent and "
                + "the random number. Everything works the same either way."));
        }

        // About: version, environment, diagnostics without personal data, and feedback (Dev-only spec §1.1 item 8).
        var about = Page();
        about.Children.Add(Title("About"));
        var version = typeof(Dialogs).Assembly.GetName().Version?.ToString(3) ?? "?";
        about.Children.Add(Note($"{HeyGenda.Core.BuildEnvironment.DisplayName} {version} · {HeyGenda.Core.Diagnostics.EnvironmentLabel}"));
        var copied = Note("Version, environment and sync state. No email address, tasks, notes or mail.");
        about.Children.Add(ButtonRow(Button("Copy diagnostics", async () =>
        {
            var cloud = model.Cloud;
            var signedIn = cloud.Account is { } account && await account.IsSignedInAsync(CancellationToken.None);
            var waiting = cloud.Store is { } store ? await store.PendingCountAsync(CancellationToken.None) : 0;
            var status = cloud.Engine?.Status;
            Clipboard.SetText(HeyGenda.Core.Diagnostics.Text(new(version, HeyGenda.Core.BuildEnvironment.Name,
                Environment.OSVersion.VersionString, signedIn, cloud.IsEnabled, (status?.State ?? HeyGenda.Core.Cloud.SyncState.LocalOnly).ToString(),
                status?.LastSynced, waiting)));
            copied.Text = "Copied. Paste them into your feedback.";
        })));
        about.Children.Add(copied);
        if (HeyGenda.Core.Diagnostics.FeedbackUrl is { Length: > 0 } feedback)
        {
            about.Children.Add(ButtonRow(Button("Send feedback", () =>
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(feedback) { UseShellExecute = true }))));
            about.Children.Add(Note("Opens the public feedback page on GitHub. Never include personal data or sign-in codes."));
        }

        // Layout: section list on the left, the chosen section on the right; only the section scrolls.
        var pages = new (string Name, string Icon, UIElement Page)[]
        {
            ("Features", "Todo", features),
            ("Appearance", "Settings", appearance), ("Background", "Image", backgroundPage), ("Mail", "Mail", mail), ("Accounts", "Contacts", accounts),
            ("Connections", "Refresh", connections), ("Data", "Archive", data), ("Cloud", "Upload", Cloud.CloudDialogs.Page(model)),
            ("Tags", "Tag", Tags.TagUi.ManagePage(model.TagBoard, () => window, tagId =>
            {
                if (model.TagBoard is { } board)
                    Tags.TagUi.ShowItems(window, board, tagId, model.ResolveTagged);
            }, tagId => model.Rules?.RulesUsing(tagId) ?? 0)),
            ("Mail rules", "Filter", Rules.RuleUi.RulesPage(model, () => window)),
            ("Blocked senders", "Alert", Rules.RuleUi.BlockedPage(model, () => window)),
            ("Usage & limits", "Chart", Tasks.PlanUi.UsagePage(model)),
            ("About", "Chat", about),
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var navBorder = new Border { BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(10, 16, 10, 16) };
        navBorder.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        navBorder.SetResourceReference(Border.BackgroundProperty, "SubtleBrush");
        var nav = new ListBox { ItemContainerStyle = (Style)Application.Current.FindResource("TabItem") };
        System.Windows.Automation.AutomationProperties.SetName(nav, "Settings sections");
        foreach (var (name, icon, _) in pages)
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal };
            item.Children.Add(new Controls.HeyGendaIcon { Kind = icon, IconSize = 18, VerticalAlignment = VerticalAlignment.Center });
            item.Children.Add(new TextBlock { Text = name, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            System.Windows.Automation.AutomationProperties.SetName(item, name);
            nav.Items.Add(new ListBoxItem { Content = item, Margin = new Thickness(0, 0, 0, 2), HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }

        navBorder.Child = nav;
        grid.Children.Add(navBorder);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetColumn(scroll, 1);
        grid.Children.Add(scroll);
        nav.SelectionChanged += (_, _) =>
        {
            if (nav.SelectedIndex < 0)
                return;
            scroll.Content = pages[nav.SelectedIndex].Page;
            scroll.ScrollToTop();
        };
        // Sections of Mail (and of the accounts it connects) are shown only while Mail is on (Todo-first desktop spec).
        string[] mailSections = ["Mail", "Accounts", "Connections", "Mail rules", "Blocked senders"];
        void ShowSections()
        {
            for (var i = 0; i < pages.Length; i++)
                ((ListBoxItem)nav.Items[i]).Visibility = mailSections.Contains(pages[i].Name) && !model.MailOn ? Visibility.Collapsed : Visibility.Visible;
            if (nav.SelectedItem is ListBoxItem { Visibility: Visibility.Collapsed })
                nav.SelectedIndex = 0;
        }

        featuresChanged = ShowSections;
        var start = Array.FindIndex(pages, p => p.Name == section);
        nav.SelectedIndex = start < 0 || (mailSections.Contains(pages[start].Name) && !model.MailOn) ? 0 : start;
        ShowSections();
        Frames.TryGetValue(window, out var parts);
        parts!.Body.Content = grid;

        var footer = Footer(window);
        footer.Children.Add(Cancel(window));
        footer.Children.Add(Primary("Save settings", () =>
        {
            if (Enum.TryParse<ThemePreference>(theme.SelectedItem as string, out var selected))
                model.Config.Appearance.Theme = selected;
            model.Config.OAuth.MicrosoftClientId = microsoft.Text.Trim();
            model.Config.OAuth.MicrosoftTenant = string.IsNullOrWhiteSpace(tenant.Text) ? "common" : tenant.Text.Trim();
            model.Config.OAuth.GoogleClientId = google.Text.Trim();
            model.Config.OAuth.Calendar = calendar.IsChecked == true;
            model.Config.OAuth.Tasks = tasks.IsChecked == true;
            model.Config.OAuth.Contacts = contacts.IsChecked == true;
            model.Config.OAuth.Notes = notes.IsChecked == true;
            reading.PreferHtml = format.SelectedIndex != 1;
            reading.DefaultSendAccountId = sendChoices.ElementAtOrDefault(sendFrom.SelectedIndex).Id;
            reading.RemoteImages = images.SelectedIndex == 1 ? RemoteImagePolicy.Always : RemoteImagePolicy.Ask;
            reading.TrustedSenders = senders.ToList();
            var validation = ConfigWorkflow.Validate(model.Config);
            if (!validation.Ok)
            {
                Alert(window, string.Join("\n", validation.Errors), "Hey Genda");
                return;
            }

            background.Commit();
            if (Enum.TryParse<Density>(density.SelectedItem as string, out var rows) && rows != model.Config.Appearance.Density)
                model.SetDensity(rows);
            if (Enum.TryParse<HeyGenda.Core.Layout.DockEdge>(readingDock.SelectedItem as string, out var readerEdge) && readerEdge != model.Config.Layout.ReadingDock)
                model.SetDock(folders: false, readerEdge);
            if (Enum.TryParse<HeyGenda.Core.Layout.DockEdge>(foldersDock.SelectedItem as string, out var folderEdge) && folderEdge != model.Config.Layout.FoldersDock)
                model.SetDock(folders: true, folderEdge);
            model.ConfigStoreSave();
            model.RenderReader();
            (owner as MainWindow)?.RefreshLayoutSelectors();
            ThemeService.Apply(model.Config.Appearance);
            (owner as MainWindow)?.ApplyBackground();
            model.ServicesRefresh();
            window.Close();
        }));
        window.ShowDialog();

        static StackPanel Page() => new() { Margin = new Thickness(24, 20, 24, 24), MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
    }

    // ---------- Features ----------

    /// <summary>
    /// Settings → Features (Todo-first desktop spec SET-01..03): To-do is always on; Mail and Notes are switched on or off
    /// for this Windows user at once, without a restart. Turning a module off hides it and stops its work; nothing is
    /// deleted, and turning it on again brings everything back.
    /// </summary>
    private static StackPanel FeaturesPage(Window window, MainViewModel model, Action changed)
    {
        var page = new StackPanel { Margin = new Thickness(24, 20, 24, 24), MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
        page.Children.Add(Title("Features"));
        page.Children.Add(Subtitle("Your Hey Genda experience", first: true));
        page.Children.Add(Note("Choose which tools are available on this computer. Your choice stays on this computer and is not synced."));
        if (model.Features.Recovered)
            page.Children.Add(Note("Your earlier choice could not be read, so only To-do is on. Nothing was deleted: turn on the tools you use."));

        var todo = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var always = new TextBlock { Text = "Always on", VerticalAlignment = VerticalAlignment.Top };
        always.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        DockPanel.SetDock(always, Dock.Right);
        todo.Children.Add(always);
        var todoText = new StackPanel();
        todoText.Children.Add(new TextBlock { Text = "To-do", FontWeight = FontWeights.SemiBold });
        todoText.Children.Add(Note("Organize your tasks, lists and daily plans."));
        todo.Children.Add(todoText);
        System.Windows.Automation.AutomationProperties.SetName(todo, "To-do, always on");
        page.Children.Add(todo);

        page.Children.Add(Switch(HeyGenda.Core.Features.OptionalModule.Mail, "Mail", "Manage your email from Hey Genda, with the calendar and contacts of your mail accounts.",
            "Your accounts, messages and passwords stay on this computer while Mail is off. To remove them, turn Mail on and remove the accounts in Accounts."));
        page.Children.Add(Switch(HeyGenda.Core.Features.OptionalModule.Notes, "Notes", "Create and organize standalone notes.",
            "Your notes stay on this computer and in your Hey Genda account while Notes is off. Task notes and checklists are part of To-do and are not affected."));
        return page;

        UIElement Switch(HeyGenda.Core.Features.OptionalModule module, string name, string description, string whenOff)
        {
            var box = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            var check = Check(name, model.Features.State.IsOn(module));
            ((TextBlock)check.Content).FontWeight = FontWeights.SemiBold;
            System.Windows.Automation.AutomationProperties.SetAutomationId(check, "Feature" + name);
            System.Windows.Automation.AutomationProperties.SetHelpText(check, description);
            box.Children.Add(check);
            box.Children.Add(Note(description));
            var status = Note(model.Features.State.IsOn(module) ? "" : whenOff);
            status.Visibility = status.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            box.Children.Add(status);
            check.Click += async (_, _) =>
            {
                var on = check.IsChecked == true;
                check.IsEnabled = false;
                try
                {
                    // Off with unsaved work: the open note is saved first; a mail sync that already runs finishes.
                    if (!on && module == HeyGenda.Core.Features.OptionalModule.Notes && model.Notes.HasNote)
                        await model.Notes.FlushAsync();
                    if (!model.Features.Set(module, on))
                    {
                        check.IsChecked = !on;
                        Alert(window, $"Your choice could not be saved, so {name} was not changed. Try again.", "Hey Genda");
                        return;
                    }

                    status.Text = on ? "" : whenOff + (module == HeyGenda.Core.Features.OptionalModule.Mail && model.IsSyncing ? " A mail sync that was already running finishes; nothing new starts." : "");
                    status.Visibility = status.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                    changed();
                }
                finally
                {
                    check.IsEnabled = true;
                }
            };
            return box;
        }
    }

    // ---------- Import ----------

    public static void ShowImport(Window owner, MainViewModel model)
    {
        var dialog = new OpenFileDialog { Filter = "JSON|*.json" };
        if (dialog.ShowDialog(owner) != true)
            return;
        AppConfig incoming;
        try
        {
            incoming = ConfigWorkflow.Parse(File.ReadAllText(dialog.FileName));
        }
        catch (ConfigFormatException ex)
        {
            Alert(owner, ex.Message + "\nThe current setup was not changed.", "Hey Genda");
            return;
        }

        var plan = ConfigWorkflow.Preview(model.Config, incoming);
        if (!plan.Ok || plan.Merged is null || plan.Replaced is null)
        {
            Alert(owner, string.Join("\n", plan.Errors) + "\nThe current setup was not changed.", "Hey Genda");
            return;
        }

        var window = Create("Import configuration", owner, 500, sizeToContent: true);
        var panel = Panel(window);
        panel.Children.Add(Title("Preview"));
        panel.Children.Add(Note(string.Join("\n", plan.Additions.Concat(plan.Changes).Concat(plan.Warnings).DefaultIfEmpty("No account changes."))));
        var actions = Footer(window);
        actions.Children.Add(Cancel(window));
        actions.Children.Add(Button("Replace after review", () =>
        {
            if (Alert(window, "Replace the account list with this file? Existing account modes stay as they are, and saved mail is not deleted.", "Hey Genda", MessageBoxButton.OKCancel) == MessageBoxResult.OK)
            {
                model.ApplyImport(plan.Replaced, replace: true);
                ThemeService.Apply(model.Config.Appearance);
                window.Close();
            }
        }));
        actions.Children.Add(Primary("Merge", () =>
        {
            model.ApplyImport(plan.Merged, replace: false);
            ThemeService.Apply(model.Config.Appearance);
            window.Close();
        }));
        window.ShowDialog();
    }

    // ---------- Mail filters ----------

    /// <summary>
    /// Advanced Mail filters (Mail UI spec §8.2): sender, recipient, subject, received date range, attachment name,
    /// unread, flagged, with attachments and (in a view of several accounts) one account. They combine; Clear all
    /// removes every filter. They apply to the list and to All mail search, over mail kept on this PC.
    /// </summary>
    public static void ShowMailFilters(Window owner, MainViewModel model)
    {
        var f = model.Filter;
        var window = Create("Filter messages", owner, 460, sizeToContent: true);
        var panel = Panel(window);
        panel.Children.Add(Note("Every filter you fill in must match. Words can be in any order; case doesn't matter."));
        var sender = Field(f.Sender ?? "");
        var recipient = Field(f.Recipient ?? "");
        var subject = Field(f.Subject ?? "");
        var attachment = Field(f.AttachmentName ?? "");
        static string Day(DateOnly? d) => d?.ToString("d", System.Globalization.CultureInfo.CurrentCulture) ?? "";
        var since = Field(Day(f.Since));
        var until = Field(Day(f.Until));
        var example = DateOnly.FromDateTime(DateTime.Today).ToString("d", System.Globalization.CultureInfo.CurrentCulture);
        panel.Children.Add(Row("From", sender));
        panel.Children.Add(Row("To or Cc", recipient));
        panel.Children.Add(Row("Subject", subject));
        panel.Children.Add(Row("Attachment name", attachment));
        panel.Children.Add(Row("Received from", since));
        panel.Children.Add(Row("Received until", until));
        panel.Children.Add(Note($"Dates like {example}. Leave one empty for an open range."));
        var unread = Check("Unread only", f.Unread);
        var flagged = Check("Flagged only", f.Flagged);
        var attachments = Check("With attachments", f.Attachments);
        panel.Children.Add(unread);
        panel.Children.Add(flagged);
        panel.Children.Add(attachments);
        ComboBox? account = null;
        var accounts = model.MailAccounts.ToList();
        if (model.Scope.IsUnified && accounts.Count > 1)
        {
            account = new ComboBox
            {
                ItemsSource = new[] { "All accounts" }.Concat(accounts.Select(ComposeIdentity.Label)).ToList(),
                SelectedIndex = f.AccountId is { } id && accounts.FindIndex(a => a.Id == id) is var i and >= 0 ? i + 1 : 0,
            };
            var row = (FrameworkElement)Row("Account", account);
            row.Margin = new Thickness(0, 12, 0, 8);
            panel.Children.Add(row);
        }

        var error = new TextBlock { Foreground = (Brush)Application.Current.FindResource("DangerBrush"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.Add(error);
        Hint(window, "Mail kept on this PC", "Filters apply to the message list and to All mail search, over mail kept on this PC. Attachment names are known once a message has been opened or downloaded.");
        var actions = Footer(window);
        actions.Children.Add(Button("Clear all", () =>
        {
            model.SetFilter(MailListFilter.None);
            window.Close();
        }));
        actions.Children.Add(Cancel(window));
        actions.Children.Add(Primary("Apply", () =>
        {
            if (!MailListView.TryParseDate(since.Text, out var from) || !MailListView.TryParseDate(until.Text, out var to))
            {
                error.Text = $"Enter dates like {example}, or leave them empty.";
                error.Visibility = Visibility.Visible;
                return;
            }

            model.SetFilter(new MailListFilter(
                unread.IsChecked == true, flagged.IsChecked == true, attachments.IsChecked == true,
                account is { SelectedIndex: > 0 } ? accounts[account.SelectedIndex - 1].Id : account is null ? f.AccountId : null,
                sender.Text, recipient.Text, subject.Text, from, to, attachment.Text));
            window.Close();
        }));
        window.Loaded += (_, _) => sender.Focus();
        window.ShowDialog();
    }

    // ---------- Account ----------

    public static void ShowAccount(Window owner, MainViewModel model, AccountConfig? existing)
    {
        var account = existing is null ? new AccountConfig { Id = Guid.NewGuid().ToString("n"), DisplayName = "", Address = "" } : ConfigWorkflow.Clone(model.Config).Accounts.First(item => item.Id == existing.Id);
        var window = Create(existing is null ? "Add account" : "Edit account", owner, 580, 680);
        window.MinWidth = 460;
        window.MinHeight = 420;
        var panel = Panel(window);
        var kind = new ComboBox { ItemsSource = Enum.GetNames<AccountKind>(), SelectedItem = account.Kind.ToString() };
        var mode = new ComboBox { ItemsSource = Enum.GetNames<AccountMode>(), SelectedItem = account.Mode.ToString() };
        var protocol = new ComboBox { ItemsSource = Enum.GetNames<MailProtocol>(), SelectedItem = account.Incoming.Protocol.ToString() };
        var name = Field(account.DisplayName);
        var address = Field(account.Address);
        var inHost = Field(account.Incoming.Host);
        var inPort = Field(account.Incoming.Port.ToString());
        var inSecurity = new ComboBox { ItemsSource = Enum.GetNames<TransportSecurity>(), SelectedItem = account.Incoming.Security.ToString() };
        var inUser = Field(account.Incoming.Username);
        var inAuth = new ComboBox { ItemsSource = Enum.GetNames<AuthenticationKind>(), SelectedItem = account.Incoming.Authentication.ToString() };
        var outHost = Field(account.Outgoing.Host);
        var outPort = Field(account.Outgoing.Port.ToString());
        var outSecurity = new ComboBox { ItemsSource = Enum.GetNames<TransportSecurity>(), SelectedItem = account.Outgoing.Security.ToString() };
        var outUser = Field(account.Outgoing.Username);
        var outAuth = new ComboBox { ItemsSource = Enum.GetNames<AuthenticationKind>(), SelectedItem = account.Outgoing.Authentication.ToString() };
        var password = new PasswordBox();
        var plaintext = Check("I understand that an unencrypted server can expose message content and the password.", account.PlaintextConfirmed);
        panel.Children.Add(Subtitle("Account", first: true));
        panel.Children.Add(Row("Provider", kind));
        panel.Children.Add(Row("Mode", mode));
        panel.Children.Add(Row("Name", name));
        panel.Children.Add(Row("Address", address));
        panel.Children.Add(Row("Password", password));
        panel.Children.Add(Subtitle("Incoming mail"));
        panel.Children.Add(Row("Receive with", protocol));
        panel.Children.Add(Row("Server", inHost));
        panel.Children.Add(Row("Port", inPort));
        panel.Children.Add(Row("Security", inSecurity));
        panel.Children.Add(Row("User name", inUser));
        panel.Children.Add(Row("Sign-in", inAuth));
        panel.Children.Add(Subtitle("Outgoing mail"));
        panel.Children.Add(Row("Server", outHost));
        panel.Children.Add(Row("Port", outPort));
        panel.Children.Add(Row("Security", outSecurity));
        panel.Children.Add(Row("User name", outUser));
        panel.Children.Add(Row("Sign-in", outAuth));
        plaintext.Margin = new Thickness(0, 12, 0, 0);
        panel.Children.Add(plaintext);
        kind.SelectionChanged += (_, _) => ApplyKind();
        protocol.SelectionChanged += (_, _) => { ApplyKind(); MatchIncomingPortToProtocol(); };
        // Keep port and security consistent: a standard port selects its security, and a security change moves a
        // standard port to the matching one (for example STARTTLS 587 <-> Implicit TLS 465).
        inPort.TextChanged += (_, _) => MatchSecurityToPort(inPort, inSecurity);
        outPort.TextChanged += (_, _) => MatchSecurityToPort(outPort, outSecurity);
        inSecurity.SelectionChanged += (_, _) => MatchPortToSecurity(incoming: true);
        outSecurity.SelectionChanged += (_, _) => MatchPortToSecurity(incoming: false);
        var actions = Footer(window);
        actions.Children.Add(Button("Test connection", async () =>
        {
            if (!TryCopy(account, out var error))
            {
                Alert(window, error, "Hey Genda");
                return;
            }

            if (!ConfirmPlaintext(window, account, plaintext.IsChecked == true))
                return;
            account.PlaintextConfirmed = !ConfigWorkflow.UsesPlaintext(account) || plaintext.IsChecked == true;
            var result = await model.TestAccountAsync(account, password.Password);
            Alert(window, result, "Hey Genda");
        }));
        actions.Children.Add(Cancel(window));
        actions.Children.Add(Primary("Save account", () =>
        {
            if (!TryCopy(account, out var error))
            {
                Alert(window, error, "Hey Genda");
                return;
            }

            if (ConfigWorkflow.UsesPlaintext(account) && plaintext.IsChecked != true)
            {
                Alert(window, ConnectionPolicy.PlaintextWarning, "Hey Genda");
                return;
            }

            account.PlaintextConfirmed = !ConfigWorkflow.UsesPlaintext(account) || plaintext.IsChecked == true;
            var validation = ConfigWorkflow.Validate(new AppConfig { Accounts = [account], OAuth = model.Config.OAuth });
            if (!validation.Ok)
            {
                Alert(window, string.Join("\n", validation.Errors), "Hey Genda");
                return;
            }

            model.UpsertAccount(account, string.IsNullOrEmpty(password.Password) ? null : password.Password);
            window.Close();
        }));
        if (existing is null)
            ApplyKind();
        window.ShowDialog();

        void MatchIncomingPortToProtocol()
        {
            if (!Enum.TryParse<MailProtocol>(protocol.SelectedItem as string, out var selectedProtocol)
                || !Enum.TryParse<TransportSecurity>(inSecurity.SelectedItem as string, out var security)
                || !int.TryParse(inPort.Text, out var port) || !PortAdvisor.IsStandardIncomingPort(port))
                return;
            inPort.Text = PortAdvisor.DefaultIncomingPort(selectedProtocol, security).ToString();
        }

        void MatchSecurityToPort(TextBox portBox, ComboBox securityBox)
        {
            if (int.TryParse(portBox.Text, out var port) && PortAdvisor.SecurityFor(port) is { } expected
                && (securityBox.SelectedItem as string) != expected.ToString()
                && !((securityBox.SelectedItem as string) == TransportSecurity.None.ToString() && expected == TransportSecurity.RequiredStartTls))
                securityBox.SelectedItem = expected.ToString();
        }

        void MatchPortToSecurity(bool incoming)
        {
            var portBox = incoming ? inPort : outPort;
            var securityBox = incoming ? inSecurity : outSecurity;
            if (!Enum.TryParse<TransportSecurity>(securityBox.SelectedItem as string, out var security) || !int.TryParse(portBox.Text, out var port))
                return;
            // Only a contradiction moves the port: 25 with STARTTLS or 143 with None stay as typed.
            var expected = PortAdvisor.SecurityFor(port);
            if (expected is null || expected == security || (security == TransportSecurity.None && expected == TransportSecurity.RequiredStartTls))
                return;
            if (incoming && PortAdvisor.IsStandardIncomingPort(port) && Enum.TryParse<MailProtocol>(protocol.SelectedItem as string, out var selectedProtocol))
                portBox.Text = PortAdvisor.DefaultIncomingPort(selectedProtocol, security).ToString();
            else if (!incoming && PortAdvisor.IsStandardOutgoingPort(port))
                portBox.Text = PortAdvisor.DefaultOutgoingPort(security).ToString();
        }

        void ApplyKind()
        {
            if (!Enum.TryParse<AccountKind>(kind.SelectedItem as string, out var selectedKind))
                return;
            if (!Enum.TryParse<MailProtocol>(protocol.SelectedItem as string, out var selectedProtocol))
                return;
            account.Kind = selectedKind;
            if (selectedKind == AccountKind.Microsoft365)
                ProviderPresets.ApplyMicrosoft(account, selectedProtocol);
            else if (selectedKind == AccountKind.Gmail)
                ProviderPresets.ApplyGmail(account, selectedProtocol);
            else
                return;
            inHost.Text = account.Incoming.Host;
            inPort.Text = account.Incoming.Port.ToString();
            inSecurity.SelectedItem = account.Incoming.Security.ToString();
            inAuth.SelectedItem = account.Incoming.Authentication.ToString();
            outHost.Text = account.Outgoing.Host;
            outPort.Text = account.Outgoing.Port.ToString();
            outSecurity.SelectedItem = account.Outgoing.Security.ToString();
            outAuth.SelectedItem = account.Outgoing.Authentication.ToString();
        }

        bool TryCopy(AccountConfig target, out string error)
        {
            error = "";
            if (!Enum.TryParse<AccountKind>(kind.SelectedItem as string, out var selectedKind)
                || !Enum.TryParse<AccountMode>(mode.SelectedItem as string, out var selectedMode)
                || !Enum.TryParse<MailProtocol>(protocol.SelectedItem as string, out var selectedProtocol)
                || !Enum.TryParse<TransportSecurity>(inSecurity.SelectedItem as string, out var incomingSecurity)
                || !Enum.TryParse<TransportSecurity>(outSecurity.SelectedItem as string, out var outgoingSecurity)
                || !Enum.TryParse<AuthenticationKind>(inAuth.SelectedItem as string, out var incomingAuth)
                || !Enum.TryParse<AuthenticationKind>(outAuth.SelectedItem as string, out var outgoingAuth)
                || !int.TryParse(inPort.Text, out var incomingPort)
                || !int.TryParse(outPort.Text, out var outgoingPort))
            {
                error = "Check the account fields.";
                return false;
            }

            var incoming = new IncomingSettings
            {
                Protocol = selectedProtocol,
                Host = inHost.Text.Trim(),
                Port = incomingPort,
                Security = incomingSecurity,
                Username = string.IsNullOrWhiteSpace(inUser.Text) ? address.Text.Trim() : inUser.Text.Trim(),
                Authentication = incomingAuth,
            };
            var outgoing = new OutgoingSettings
            {
                Host = outHost.Text.Trim(),
                Port = outgoingPort,
                Security = outgoingSecurity,
                Username = string.IsNullOrWhiteSpace(outUser.Text) ? address.Text.Trim() : outUser.Text.Trim(),
                Authentication = outgoingAuth,
            };
            if (existing is not null && (ConfigWorkflow.UsesPlaintext(new AccountConfig { Incoming = incoming, Outgoing = outgoing }) && (!string.Equals(existing.Incoming.Host, incoming.Host, StringComparison.OrdinalIgnoreCase) || existing.Incoming.Security != incoming.Security || existing.Outgoing.Security != outgoing.Security)))
                target.PlaintextConfirmed = false;
            target.Kind = selectedKind;
            target.Mode = existing?.Mode ?? selectedMode;
            target.DisplayName = name.Text.Trim();
            target.Address = address.Text.Trim();
            ConfigWorkflow.ApplyTransportEdit(target, incoming, outgoing);
            if (selectedKind == AccountKind.Manual && target.Folders.Sent is null)
            {
                target.Folders.Sent = "Sent";
                target.Folders.Drafts = "Drafts";
                target.Folders.Trash = "Trash";
                target.Folders.Archive = "Archive";
            }

            return true;
        }
    }

    // ---------- New message ----------

    public static void ShowCompose(Window owner, MainViewModel model, OutgoingMail? seed)
    {
        var mail = seed ?? new OutgoingMail();
        var window = Create(string.IsNullOrWhiteSpace(mail.Subject) ? "New message" : mail.Subject, owner, 720, 560, scroll: false);
        window.MinWidth = 460;
        window.MinHeight = 360;
        // From (Mail UI spec §3.2): every account by name and address, matched by its stable id. Without a safe default
        // (the All accounts view and no default account) nothing is preselected and the message cannot go until one is chosen.
        var accounts = model.MailAccounts.ToList();
        var from = new ComboBox
        {
            ItemsSource = accounts.Select(ComposeIdentity.Label).ToList(),
            SelectedIndex = accounts.FindIndex(a => a.Id == mail.AccountId),
        };
        AccountConfig? Chosen() => from.SelectedIndex >= 0 && from.SelectedIndex < accounts.Count ? accounts[from.SelectedIndex] : null;
        var to = Field(string.Join(", ", mail.To));
        var cc = Field(string.Join(", ", mail.Cc));
        var subject = Field(mail.Subject);
        var body = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Text = mail.TextBody,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 12, 0, 0),
            MinHeight = 120,
        };
        System.Windows.Automation.AutomationProperties.SetName(from, "From");
        System.Windows.Automation.AutomationProperties.SetName(to, "To");
        System.Windows.Automation.AutomationProperties.SetName(cc, "Cc");
        System.Windows.Automation.AutomationProperties.SetName(subject, "Subject");
        System.Windows.Automation.AutomationProperties.SetName(body, "Message");

        // From, To, Cc, and Subject share one label column; the editor takes the remaining height.
        var layout = new Grid { Margin = new Thickness(20, 16, 20, 16) };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 4; i++)
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        AddRow(0, "From", from);
        AddRow(1, "To", to);
        AddRow(2, "Cc", cc);
        AddRow(3, "Subject", subject);
        Grid.SetRow(body, 4);
        Grid.SetColumnSpan(body, 2);
        layout.Children.Add(body);
        Frames.TryGetValue(window, out var parts);
        parts!.Body.Content = layout;

        var account = Chosen();
        if (account?.Incoming.Protocol == MailProtocol.Pop3 && account.Mode == AccountMode.Online)
            Hint(window, "Draft kept for this session only", "This POP3 account keeps the draft in memory for this session. The server does not store drafts.");
        if (account is null && accounts.Count > 1)
            Hint(window, "Choose the account to send from", "This message has no sending account yet. Pick one in From. Settings → Mail can set a default for new messages.");
        var actions = Footer(window);
        Button? saveButton = null;
        Button? sendButton = null;
        void UpdateActions()
        {
            var ready = Chosen() is not null || model.IsDemo;
            if (saveButton is not null)
                saveButton.IsEnabled = ready;
            if (sendButton is not null)
            {
                sendButton.IsEnabled = ready;
                sendButton.ToolTip = ready ? "Send from " + (Chosen() is { } a ? ComposeIdentity.Label(a) : "the sample account") : "Choose the account to send from first";
            }
        }

        from.SelectionChanged += (_, _) => UpdateActions();
        actions.Children.Add(saveButton = Button("Save draft", async () =>
        {
            if (model.IsDemo)
            {
                Alert(window, "Sample data is not saved.", "Hey Genda");
                return;
            }

            Fill(mail, from, to, cc, subject, body);
            if (Chosen() is not { } selected)
                return;
            mail.AccountId = selected.Id;
            await model.SaveDraft(selected, mail);
            window.Close();
        }));
        actions.Children.Add(sendButton = Primary("Send", async () =>
        {
            if (model.IsDemo)
            {
                Alert(window, "Demo mode does not send mail.", "Hey Genda");
                return;
            }

            Fill(mail, from, to, cc, subject, body);
            if (Chosen() is not { } selected)
                return;
            mail.AccountId = selected.Id;
            // Outgoing rules (Part B §4.3): a blocked message, or a warning the user declines, keeps the draft open.
            if (!Rules.RuleUi.ConfirmSend(window, model.Rules, selected, mail))
                return;
            var result = await model.Send(selected, mail);
            if (result.Acceptance == SmtpAcceptance.Failed && result.Error is { } refused && refused.StartsWith("Not sent", StringComparison.Ordinal))
            {
                Alert(window, refused, "Hey Genda");
                return;
            }

            Alert(window, result.Acceptance + (result.Error is null ? "" : "\n" + result.Error), "Hey Genda");
            window.Close();
        }));
        UpdateActions();
        window.Loaded += (_, _) => (Chosen() is null && accounts.Count > 1 ? (Control)from : to.Text.Length == 0 ? to : body).Focus();
        window.ShowDialog();

        void AddRow(int row, string label, Control control)
        {
            var text = new TextBlock { Text = label, Style = (Style)Application.Current.FindResource("FieldLabel") };
            Grid.SetRow(text, row);
            Grid.SetRow(control, row);
            Grid.SetColumn(control, 1);
            control.Margin = new Thickness(0, row == 0 ? 0 : 8, 0, 0);
            text.Margin = new Thickness(0, row == 0 ? 0 : 8, 0, 0);
            layout.Children.Add(text);
            layout.Children.Add(control);
        }
    }

    private static void Fill(OutgoingMail mail, ComboBox from, TextBox to, TextBox cc, TextBox subject, TextBox body)
    {
        mail.To = to.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        mail.Cc = cc.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        mail.Subject = subject.Text;
        mail.TextBody = body.Text;
    }

    private static bool ConfirmPlaintext(Window owner, AccountConfig account, bool confirmed)
    {
        if (!ConfigWorkflow.UsesPlaintext(account))
            return true;
        if (confirmed)
            return true;
        return Alert(owner, ConnectionPolicy.PlaintextWarning, "Hey Genda", MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;
    }

    // ---------- Palette ----------

    private static void EditPalette(Window owner, MainViewModel model, bool light)
    {
        var window = Create(light ? "Light colors" : "Dark colors", owner, 460, 620);
        var panel = Panel(window);
        panel.Children.Add(Note("Enter colors as #RRGGBB. Check that text remains readable against the surfaces and highlights you choose."));
        var appearance = model.Config.Appearance;
        var colors = (light ? appearance.LightColors : appearance.DarkColors) ?? [];
        var defaults = ThemeService.Defaults(light);
        var labels = new Dictionary<string, string>
        {
            ["SurfaceBrush"] = "Panels", ["ChromeBrush"] = "Window", ["TextBrush"] = "Text",
            ["MutedBrush"] = "Secondary text", ["LineBrush"] = "Borders", ["BlueBrush"] = "Accent",
            ["SelectedBrush"] = "Selection", ["HoverBrush"] = "Hover", ["DangerBrush"] = "Error text",
        };
        var fields = labels.ToDictionary(pair => pair.Key, pair =>
        {
            var fallback = ((SolidColorBrush)defaults[pair.Key]).Color.ToString()[3..];
            var input = Field(colors.TryGetValue(pair.Key, out var value) && ThemeService.IsHexColor(value) ? value : "#" + fallback);
            panel.Children.Add(Row(pair.Value, input, 130));
            return input;
        });
        void Apply(Dictionary<string, string> updated)
        {
            if (light)
                appearance.LightColors = updated;
            else
                appearance.DarkColors = updated;
            model.ConfigStoreSave();
            ThemeService.Apply(appearance);
            window.Close();
        }

        var actions = Footer(window);
        actions.Children.Add(Button("Restore defaults", () => Apply([])));
        actions.Children.Add(Cancel(window));
        actions.Children.Add(Primary("Apply colors", () =>
        {
            var updated = fields.ToDictionary(pair => pair.Key, pair => pair.Value.Text.Trim());
            if (updated.Values.All(ThemeService.IsHexColor))
                Apply(updated);
            else
                Alert(window, "Use six hexadecimal digits after # in each color.", "Hey Genda");
        }));
        window.ShowDialog();
    }

    // ---------- Themed message box ----------

    /// <summary>
    /// A message box in Hey Genda's style (themed title bar, shared buttons) that returns the same results as
    /// <see cref="MessageBox.Show(string)"/>. Falls back to the system message box before the app's resources are ready.
    /// </summary>
    public static MessageBoxResult Alert(Window? owner, string message, string title = "Hey Genda", MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None)
    {
        owner ??= Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? Application.Current?.MainWindow;
        if (owner is null || !owner.IsLoaded || Application.Current?.TryFindResource("SecondaryButton") is null)
            return owner is null ? MessageBox.Show(message, title, buttons, image) : MessageBox.Show(owner, message, title, buttons, image);

        var result = buttons is MessageBoxButton.OK ? MessageBoxResult.OK : buttons is MessageBoxButton.YesNo ? MessageBoxResult.No : MessageBoxResult.Cancel;
        var window = Create(title, owner, 440, sizeToContent: true);
        window.ResizeMode = ResizeMode.NoResize;
        var panel = Panel(window);
        var line = new DockPanel();
        if (image is MessageBoxImage.Warning or MessageBoxImage.Error or MessageBoxImage.Question)
        {
            var icon = new Controls.HeyGendaIcon { Kind = image == MessageBoxImage.Question ? "Alert" : "Alert", IconSize = 24, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top };
            icon.SetResourceReference(Controls.HeyGendaIcon.ForegroundProperty, image == MessageBoxImage.Error ? "DangerBrush" : "StarBrush");
            DockPanel.SetDock(icon, Dock.Left);
            line.Children.Add(icon);
        }

        line.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 20 });
        panel.Children.Add(line);
        var actions = Footer(window);
        Button Choice(string label, MessageBoxResult value, bool primary, bool cancel = false)
        {
            var button = primary ? Primary(label, Close) : Button(label, Close);
            button.IsDefault = primary;
            button.IsCancel = cancel;
            return button;

            void Close()
            {
                result = value;
                window.Close();
            }
        }

        switch (buttons)
        {
            case MessageBoxButton.OKCancel:
                actions.Children.Add(Choice("Cancel", MessageBoxResult.Cancel, false, cancel: true));
                actions.Children.Add(Choice("OK", MessageBoxResult.OK, true));
                break;
            case MessageBoxButton.YesNo:
                actions.Children.Add(Choice("No", MessageBoxResult.No, false, cancel: true));
                actions.Children.Add(Choice("Yes", MessageBoxResult.Yes, true));
                break;
            case MessageBoxButton.YesNoCancel:
                actions.Children.Add(Choice("Cancel", MessageBoxResult.Cancel, false, cancel: true));
                actions.Children.Add(Choice("No", MessageBoxResult.No, false));
                actions.Children.Add(Choice("Yes", MessageBoxResult.Yes, true));
                break;
            default:
                var ok = Choice("OK", MessageBoxResult.OK, true);
                ok.IsCancel = true;
                actions.Children.Add(ok);
                break;
        }

        window.ShowDialog();
        return result;
    }

    public static MessageBoxResult Alert(string message, string title = "Hey Genda", MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None) =>
        Alert(null, message, title, buttons, image);

    // ---------- Shared dialog frame and building blocks ----------

    /// <summary>
    /// Creates a Hey Genda dialog: themed native title bar, a body (scrolling unless <paramref name="scroll"/> is false)
    /// and a footer for actions that appears once <see cref="Footer"/> is used.
    /// </summary>
    internal static Window Create(string title, Window owner, double width, double height = 640, bool scroll = true, bool sizeToContent = false)
    {
        var body = scroll
            ? new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false }
            : (ContentControl)new ContentControl { Focusable = false };
        var hint = new TextBlock { Style = (Style)Application.Current.FindResource("HelperText"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 16, 0) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var footerContent = new DockPanel();
        DockPanel.SetDock(actions, Dock.Right);
        footerContent.Children.Add(actions);
        footerContent.Children.Add(hint);
        var footer = new Border { Style = (Style)Application.Current.FindResource("DialogFooter"), Child = footerContent, Visibility = Visibility.Collapsed };
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = sizeToContent ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(body);
        Grid.SetRow(footer, 1);
        root.Children.Add(footer);
        var window = new Window
        {
            Title = title,
            Width = width,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 13,
            ShowInTaskbar = false,
            UseLayoutRounding = true,
            Content = root,
        };
        TextOptions.SetTextFormattingMode(window, TextFormattingMode.Display);
        if (sizeToContent)
        {
            window.SizeToContent = SizeToContent.Height;
            window.MaxHeight = Math.Max(320, SystemParameters.WorkArea.Height - 80);
        }
        else
        {
            window.Height = Math.Min(height, Math.Max(360, SystemParameters.WorkArea.Height - 40));
        }

        window.SetResourceReference(Control.BackgroundProperty, "ChromeBrush");
        window.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        ShellWindow.ThemeCaption(window);
        Frames.Add(window, new Parts { Root = root, Body = body, Footer = footer, Hint = hint, Actions = actions });
        return window;
    }

    /// <summary>The dialog's main content area, with standard padding.</summary>
    internal static StackPanel Panel(Window window)
    {
        var panel = new StackPanel { Margin = (Thickness)Application.Current.FindResource("DialogPadding") };
        Frames.TryGetValue(window, out var parts);
        parts!.Body.Content = panel;
        return panel;
    }

    /// <summary>The right-aligned action area at the bottom of the dialog. Add the primary action last.</summary>
    internal static StackPanel Footer(Window window)
    {
        Frames.TryGetValue(window, out var parts);
        parts!.Footer.Visibility = Visibility.Visible;
        return parts.Actions;
    }

    /// <summary>Short secondary text on the left of the footer; the full explanation is its tooltip.</summary>
    internal static void Hint(Window window, string text, string? detail = null)
    {
        Frames.TryGetValue(window, out var parts);
        parts!.Footer.Visibility = Visibility.Visible;
        parts.Hint.Text = text;
        parts.Hint.ToolTip = detail;
        if (detail is not null)
            System.Windows.Automation.AutomationProperties.SetHelpText(parts.Hint, detail);
    }

    internal static TextBlock Title(string text) => new() { Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) };

    /// <summary>A section heading inside a dialog page, with the standard 20 px gap above it.</summary>
    internal static TextBlock Subtitle(string text, bool first = false) =>
        new() { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, first ? 0 : 20, 0, 8) };

    internal static TextBlock Note(string text) => new() { Text = text, Style = (Style)Application.Current.FindResource("HelperText"), Margin = new Thickness(0, 0, 0, 12) };

    internal static TextBox Field(string text) => new() { Text = text };

    /// <summary>A label above a control (for wide controls and short forms).</summary>
    internal static UIElement Labeled(string label, Control control)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        panel.Children.Add(new TextBlock { Text = label, Style = (Style)Application.Current.FindResource("FieldLabel"), Margin = new Thickness(0, 0, 0, 6) });
        panel.Children.Add(control);
        System.Windows.Automation.AutomationProperties.SetName(control, label);
        return panel;
    }

    /// <summary>A label beside a control; rows in the same form share the label column width.</summary>
    internal static UIElement Row(string label, Control control, double labelWidth = 120)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(new TextBlock { Text = label, Style = (Style)Application.Current.FindResource("FieldLabel"), Margin = new Thickness(0, 0, 12, 0) });
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        System.Windows.Automation.AutomationProperties.SetName(control, label);
        return grid;
    }

    internal static CheckBox Check(string label, bool value) => new() { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, IsChecked = value, Margin = new Thickness(0, 4, 0, 4) };

    /// <summary>Buttons side by side with the standard 8 px gap.</summary>
    internal static StackPanel ButtonRow(params UIElement[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        foreach (var button in buttons)
            row.Children.Add(button);
        return row;
    }

    /// <summary>A secondary button (the default look of every button).</summary>
    internal static Button Button(string label, Action action)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 0, 8, 0) };
        button.Click += (_, _) => action();
        return button;
    }

    internal static Button Button(string label, Func<Task> action)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 0, 8, 0) };
        button.Click += async (_, _) =>
        {
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                Alert(Window.GetWindow(button), ex.Message, "Hey Genda");
            }
        };
        return button;
    }

    /// <summary>The window's main action (blue). Not a default button: Enter in a field must not send mail or save by surprise.</summary>
    internal static Button Primary(string label, Action action)
    {
        var button = Button(label, action);
        button.Style = (Style)Application.Current.FindResource("PrimaryButton");
        button.Margin = new Thickness(0);
        return button;
    }

    internal static Button Primary(string label, Func<Task> action)
    {
        var button = Button(label, action);
        button.Style = (Style)Application.Current.FindResource("PrimaryButton");
        button.Margin = new Thickness(0);
        return button;
    }

    internal static Button Danger(string label, Action action)
    {
        var button = Button(label, action);
        button.Style = (Style)Application.Current.FindResource("DangerButton");
        return button;
    }

    internal static Button Cancel(Window window)
    {
        var button = Button("Cancel", window.Close);
        button.IsCancel = true;
        return button;
    }
}
