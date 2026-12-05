using HeyGenda.Core.Features;
using HeyGenda.Core.Search;

namespace HeyGenda.Tests;

// Todo-first desktop (desktop optional modules spec): To-do always on, Mail and Notes off until chosen; the choice is
// per Windows user (the data folder), saved atomically, never implied by a damaged file. Test ids refer to spec §11.
public sealed class DesktopFeaturesTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "heygenda-features-" + Guid.NewGuid().ToString("N"));

    public DesktopFeaturesTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private FeatureStore Store => new(_folder);
    private static FeatureEvidence Fresh => new(false, 0, 0);

    private FeatureState Resolve(FeatureEvidence? evidence = null) => FeatureBootstrap.Resolve(Store, () => evidence ?? Fresh, Now);

    private void WriteInstallerChoice(string modules) =>
        File.WriteAllText(Path.Combine(_folder, FeatureFile.InstallerFileName),
            $$"""{"schemaVersion":1,"modules":{"todo":true,{{modules}}},"origin":"installer"}""");

    [Fact]
    public void T01_a_new_profile_gets_todo_only_and_keeps_it()
    {
        var state = Resolve();
        Assert.False(state.Mail);
        Assert.False(state.Notes);
        Assert.Equal(FeatureOrigin.Default, state.Origin);
        Assert.Equal("todo", state.ModuleList);
        Assert.True(File.Exists(Store.FilePath));
        Assert.Equal(state, Store.Load().State! with { Origin = FeatureOrigin.Default });
    }

    [Theory]
    [InlineData("\"mail\":true,\"notes\":false", true, false)] // T03
    [InlineData("\"mail\":false,\"notes\":true", false, true)] // T04
    [InlineData("\"mail\":true,\"notes\":true", true, true)] // T05
    [InlineData("\"mail\":false,\"notes\":false", false, false)] // T06 (silent install without /MODULES=)
    public void T03_T06_setup_choice_turns_on_exactly_the_chosen_modules(string modules, bool mail, bool notes)
    {
        WriteInstallerChoice(modules);
        var state = Resolve();
        Assert.Equal((mail, notes, FeatureOrigin.Installer), (state.Mail, state.Notes, state.Origin));
        Assert.False(File.Exists(Store.InstallerPath)); // read once
        Assert.Equal((mail, notes), (Store.Load().State!.Mail, Store.Load().State!.Notes));
    }

    [Fact]
    public void T13_a_saved_choice_wins_over_setup_and_is_never_reset()
    {
        Assert.True(Store.Save(new FeatureState(true, false, FeatureOrigin.Settings), Now));
        WriteInstallerChoice("\"mail\":false,\"notes\":true");
        var state = Resolve(new FeatureEvidence(true, 0, 5));
        Assert.True(state.Mail);
        Assert.False(state.Notes);
        Assert.False(File.Exists(Store.InstallerPath));
    }

    [Fact]
    public void T14_migration_keeps_modules_that_were_used_each_on_its_own()
    {
        Assert.Equal((true, false), Pair(new FeatureEvidence(true, 2, 0)));
        Assert.Equal((false, true), Pair(new FeatureEvidence(true, 0, 3)));
        Assert.Equal((true, true), Pair(new FeatureEvidence(true, 1, 1)));
        Assert.Equal((false, false), Pair(new FeatureEvidence(true, 0, 0)));

        (bool, bool) Pair(FeatureEvidence evidence)
        {
            File.Delete(Store.FilePath);
            var state = Resolve(evidence);
            Assert.Equal(FeatureOrigin.Migration, state.Origin);
            return (state.Mail, state.Notes);
        }
    }

    [Fact]
    public void T15_migration_runs_once_and_repeating_it_changes_nothing()
    {
        var first = Resolve(new FeatureEvidence(true, 1, 0));
        // Later the evidence changes (an account removed, notes written): the saved result stays.
        var again = Resolve(new FeatureEvidence(true, 0, 9));
        Assert.Equal((first.Mail, first.Notes), (again.Mail, again.Notes));
        // An interrupted save leaves only a temporary file, which is never read.
        File.WriteAllText(Path.Combine(_folder, "features.json.0123.tmp"), "{\"schemaVersion\":1,\"modules\":{\"mail\":true,\"notes\":true}");
        Assert.Equal((true, false), (Resolve().Mail, Resolve().Notes));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"schemaVersion\":1}")]
    [InlineData("{\"schemaVersion\":0,\"modules\":{\"mail\":true}}")]
    [InlineData("{\"schemaVersion\":1,\"modules\":{\"mail\":\"true\",\"notes\":false}}")]
    [InlineData("{\"schemaVersion\":1,\"modules\":{\"mail\":1,\"notes\":false}}")]
    [InlineData("{\"schemaVersion\":1,\"modules\":{\"mail\":true,\"notes\":null}}")]
    [InlineData("{\"schemaVersion\":\"1\",\"modules\":{\"mail\":true}}")]
    public void T16_a_damaged_choice_never_turns_a_module_on_and_is_kept_for_recovery(string text)
    {
        File.WriteAllText(Store.FilePath, text);
        var state = Resolve(new FeatureEvidence(true, 3, 3));
        Assert.False(state.Mail);
        Assert.False(state.Notes);
        Assert.Equal(FeatureOrigin.Recovered, state.Origin);
        Assert.Equal(text, File.ReadAllText(Store.InvalidPath));
        // The next start reads the new file: still To-do only until the user chooses, and no migration over it.
        Assert.Equal((false, false), (Resolve(new FeatureEvidence(true, 3, 3)).Mail, Resolve().Notes));
    }

    [Fact]
    public void T16_an_oversized_file_is_not_read()
    {
        File.WriteAllText(Store.FilePath, "{\"schemaVersion\":1,\"modules\":{\"mail\":true,\"notes\":true}," + new string(' ', FeatureFile.MaxBytes) + "}");
        Assert.Equal(FeatureOrigin.Recovered, Resolve().Origin);
    }

    [Fact]
    public void T16_a_file_that_cannot_be_opened_is_left_alone()
    {
        Assert.True(Store.Save(new FeatureState(true, true, FeatureOrigin.Settings), Now));
        using (new FileStream(Store.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var state = Resolve();
            Assert.Equal((false, false, FeatureOrigin.Recovered), (state.Mail, state.Notes, state.Origin));
        }

        // Nothing was written over it: the next start has the user's choice again.
        Assert.Equal((true, true), (Resolve().Mail, Resolve().Notes));
    }

    [Fact]
    public void An_invalid_setup_file_gives_todo_only_and_is_removed()
    {
        File.WriteAllText(Store.InstallerPath, "{\"schemaVersion\":1,\"modules\":{\"mail\":\"yes\"}}");
        var state = Resolve();
        Assert.Equal((false, false), (state.Mail, state.Notes));
        Assert.False(File.Exists(Store.InstallerPath));
    }

    [Fact]
    public void A_later_schema_version_is_read_for_the_same_keys_and_todo_cannot_be_turned_off()
    {
        var state = FeatureFile.Parse("{\"schemaVersion\":3,\"modules\":{\"todo\":false,\"mail\":true,\"calendar\":true},\"origin\":\"settings\"}", FeatureOrigin.Default);
        Assert.NotNull(state);
        Assert.Equal((true, false), (state.Mail, state.Notes));
        Assert.StartsWith("todo", state.ModuleList);
    }

    [Fact]
    public void Saved_file_has_the_documented_shape()
    {
        var text = FeatureFile.Serialize(new FeatureState(false, true, FeatureOrigin.Installer), Now);
        var json = System.Text.Json.Nodes.JsonNode.Parse(text)!;
        Assert.Equal(1, json["schemaVersion"]!.GetValue<int>());
        Assert.True(json["modules"]!["todo"]!.GetValue<bool>());
        Assert.False(json["modules"]!["mail"]!.GetValue<bool>());
        Assert.True(json["modules"]!["notes"]!.GetValue<bool>());
        Assert.Equal("installer", json["origin"]!.GetValue<string>());
        Assert.Equal("2026-12-05T12:00:00Z", json["updatedUtc"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("", false, false)]
    [InlineData("todo", false, false)]
    [InlineData("mail", true, false)]
    [InlineData("notes", false, true)]
    [InlineData(" Mail , NOTES ", true, true)]
    [InlineData("todo,mail,notes", true, true)]
    public void Module_lists_of_the_install_option_and_diagnostics(string list, bool mail, bool notes)
    {
        var state = FeatureFile.ParseModuleList(list, FeatureOrigin.Installer)!;
        Assert.Equal((mail, notes), (state.Mail, state.Notes));
    }

    [Theory]
    [InlineData("chat")]
    [InlineData("mail;notes")]
    [InlineData("calendar")]
    public void Unknown_module_names_are_refused(string list) => Assert.Null(FeatureFile.ParseModuleList(list, FeatureOrigin.Installer));

    [Fact]
    public void T08_T09_T11_settings_turn_each_module_on_and_off_independently_and_save_it()
    {
        var service = new FeatureService(Resolve(), Store, () => Now);
        var events = new List<(OptionalModule, bool)>();
        service.Changed += (module, on) => events.Add((module, on));
        Assert.True(service.Set(OptionalModule.Mail, true));
        Assert.True(service.Mail);
        Assert.False(service.Notes);
        Assert.True(service.Set(OptionalModule.Notes, true));
        Assert.True(service.Set(OptionalModule.Mail, false));
        Assert.True(service.Set(OptionalModule.Mail, false)); // no change, no event
        Assert.Equal([(OptionalModule.Mail, true), (OptionalModule.Notes, true), (OptionalModule.Mail, false)], events);
        var saved = Store.Load().State!;
        Assert.Equal((false, true, FeatureOrigin.Settings), (saved.Mail, saved.Notes, saved.Origin));
        // T12/T13: the next start (or an update with the profile kept) has the same choice.
        Assert.Equal((false, true), (Resolve().Mail, Resolve().Notes));
    }

    [Fact]
    public void A_choice_that_cannot_be_saved_changes_nothing()
    {
        var service = new FeatureService(Resolve(), Store, () => Now);
        File.Delete(Store.FilePath);
        Directory.CreateDirectory(Store.FilePath); // the file cannot be replaced
        var raised = false;
        service.Changed += (_, _) => raised = true;
        Assert.False(service.Set(OptionalModule.Notes, true));
        Assert.False(service.Notes);
        Assert.False(raised);
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    [Fact]
    public void A_recovered_choice_is_saved_as_soon_as_the_user_confirms_it()
    {
        File.WriteAllText(Store.FilePath, "garbage");
        var service = new FeatureService(Resolve(), Store, () => Now);
        Assert.True(service.Recovered);
        Assert.True(service.Set(OptionalModule.Mail, false));
        Assert.False(service.Recovered);
        Assert.Equal(FeatureOrigin.Settings, Store.Load().State!.Origin);
    }

    [Fact]
    public void A_session_choice_is_never_saved()
    {
        var service = new FeatureService(new FeatureState(true, true, FeatureOrigin.Session), null, () => Now);
        Assert.True(service.Set(OptionalModule.Mail, false));
        Assert.False(service.Mail);
        Assert.False(File.Exists(Store.FilePath));
    }

    [Fact]
    public void T28_concurrent_writers_always_leave_one_complete_choice()
    {
        Parallel.For(0, 40, i => new FeatureStore(_folder).Save(new FeatureState(i % 2 == 0, i % 3 == 0, FeatureOrigin.Settings), Now));
        Assert.NotNull(Store.Load().State);
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
        Assert.False(File.Exists(Path.Combine(_folder, "features.lock")));
    }

    [Fact]
    public void T19_search_leaves_out_modules_that_are_off()
    {
        IReadOnlyCollection<SearchModule> todoOnly = [SearchModule.Todo];
        Assert.Equal([SearchModule.Todo], SearchScopes.PanelModules(SearchReach.All, SearchModule.Todo, todoOnly));
        Assert.Empty(SearchScopes.PanelModules(SearchReach.AllMail, SearchModule.Todo, todoOnly));
        IReadOnlyCollection<SearchModule> withNotes = [SearchModule.Todo, SearchModule.Notes];
        Assert.Equal([SearchModule.Todo, SearchModule.Notes], SearchScopes.PanelModules(SearchReach.All, SearchModule.Notes, withNotes));
        Assert.Equal(SearchScopes.AllModules, SearchScopes.PanelModules(SearchReach.All, SearchModule.Mail));
        Assert.Equal("To-do and Notes", SearchScopes.Names(withNotes));
        Assert.Equal("To-do", SearchScopes.WorkspaceOf(SearchModule.Todo));
    }
}
