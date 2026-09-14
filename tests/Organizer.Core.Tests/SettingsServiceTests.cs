using System.Text.Json;
using Organizer.Core.Model;
using Organizer.Core.Settings;

namespace Organizer.Core.Tests;

public sealed class SettingsServiceTests : IDisposable
{
    private readonly TempDataFolder _tmp = new();
    private readonly CapturingLogger<SettingsService> _log = new();
    private readonly string _file;
    private readonly string _dataPath;

    public SettingsServiceTests()
    {
        _file = _tmp.Sub("config", "settings.json");
        _dataPath = _tmp.Sub("data");
    }

    public void Dispose() => _tmp.Dispose();

    private SettingsService NewService() => new(_file, _log);

    private static List<SettingsChangedEventArgs> Capture(ISettingsService service)
    {
        var events = new List<SettingsChangedEventArgs>();
        service.Changed += (_, e) => events.Add(e);
        return events;
    }

    // ----- defaults --------------------------------------------------------------------------

    [Fact]
    public void Defaults_match_the_spec()
    {
        var s = new AppSettings();

        s.Theme.Should().Be(AppTheme.System);
        s.DataPath.Should().Be(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Organizer"));
        s.McpEnabled.Should().BeFalse();
        s.McpPort.Should().Be(8765);
        s.StartMinimized.Should().BeFalse();
        s.MinimizeToTray.Should().BeTrue();
        s.Autosave.Should().BeFalse();
        s.SpellCheck.Should().BeTrue();
        s.Window.Should().BeNull();
        s.LastSelectedPath.Should().BeNull();
        s.CollapsedPaths.Should().BeEmpty();
        s.ExpandedPaths.Should().BeEmpty();
    }

    [Fact]
    public void Default_file_path_is_under_local_app_data()
    {
        using var service = new SettingsService();

        service.FilePath.Should().Be(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Organizer", "settings.json"));
        SettingsService.DefaultFilePath.Should().Be(service.FilePath);
    }

    [Fact]
    public async Task Missing_file_yields_defaults_and_creates_nothing()
    {
        using var service = NewService();
        var events = Capture(service);

        await service.LoadAsync();

        service.Current.ChangedPropertiesSince(new AppSettings()).Should().BeEmpty();
        File.Exists(_file).Should().BeFalse();
        events.Should().BeEmpty();
        _log.Warnings.Should().BeEmpty();
    }

    // ----- round trip ------------------------------------------------------------------------

    [Fact]
    public async Task Round_trip_preserves_all_values()
    {
        var window = new WindowPlacement { X = -8, Y = 20, Width = 1280, Height = 720, IsMaximized = true };
        using (var writer = NewService())
        {
            writer.Current.Theme = AppTheme.Dark;
            writer.Current.DataPath = _dataPath;
            writer.Current.McpEnabled = true;
            writer.Current.McpPort = 9999;
            writer.Current.StartMinimized = true;
            writer.Current.MinimizeToTray = false;
            writer.Current.Autosave = true;
            writer.Current.SpellCheck = false;
            writer.Current.Window = window;
            writer.Current.LastSelectedPath = "Work/Issues/12";
            writer.Current.CollapsedPaths = ["Work", "Work/Issues"];
            writer.Current.ExpandedPaths = ["Work/Tasks/3"];
            await writer.SaveAsync();
        }

        using var reader = NewService();
        await reader.LoadAsync();

        var s = reader.Current;
        s.Theme.Should().Be(AppTheme.Dark);
        s.DataPath.Should().Be(_dataPath);
        s.McpEnabled.Should().BeTrue();
        s.McpPort.Should().Be(9999);
        s.StartMinimized.Should().BeTrue();
        s.MinimizeToTray.Should().BeFalse();
        s.Autosave.Should().BeTrue();
        s.SpellCheck.Should().BeFalse();
        s.Window.Should().Be(window);
        s.LastSelectedPath.Should().Be("Work/Issues/12");
        s.CollapsedPaths.Should().Equal("Work", "Work/Issues");
        s.ExpandedPaths.Should().Equal("Work/Tasks/3");
    }

    [Fact]
    public async Task Collapsed_paths_drop_blank_and_duplicate_entries()
    {
        WriteSettings("{ \"collapsedPaths\": [\"Work\", \"\", null, \"Work\", \" \", \"Work/Issues\"], \"expandedPaths\": [\"Work/Tasks/3\", \"\", \"Work/Tasks/3\"] }");
        using var service = NewService();

        await service.LoadAsync();

        service.Current.CollapsedPaths.Should().Equal("Work", "Work/Issues");
        service.Current.ExpandedPaths.Should().Equal("Work/Tasks/3");
        _log.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task Mcp_disabled_tools_are_cleaned_sorted_and_round_trip()
    {
        WriteSettings("{ \"mcpDisabledTools\": [\"delete_project\", \"\", null, \" set_issue_status \", \"delete_project\"] }");
        using var service = NewService();

        await service.LoadAsync();
        service.Current.McpDisabledTools.Should().Equal("delete_project", "set_issue_status");
        _log.Warnings.Should().BeEmpty();

        await service.UpdateAsync(s => s.McpDisabledTools = ["search"]);
        using var reloaded = NewService();
        await reloaded.LoadAsync();
        reloaded.Current.McpDisabledTools.Should().Equal("search");
        AppSettings.PropertyNames.Should().Contain(nameof(AppSettings.McpDisabledTools));
    }

    [Fact]
    public async Task Issue_view_and_hidden_columns_round_trip()
    {
        using (var fresh = NewService())
        {
            await fresh.LoadAsync();
            fresh.Current.IssueView.Should().Be(IssueView.Kanban, "the board is the default");
            fresh.Current.KanbanHiddenColumns.Should().Equal(IssueStatus.Archived);
        }

        WriteSettings("{ \"issueView\": \"list\", \"kanbanHiddenColumns\": [\"closed\", \"Archived\", \"\", \"bogus\", \"closed\"] }");
        using var service = NewService();

        await service.LoadAsync();
        service.Current.IssueView.Should().Be(IssueView.List);
        service.Current.KanbanHiddenColumns.Should().Equal(IssueStatus.Closed, IssueStatus.Archived);
        _log.Warnings.Should().ContainSingle().Which.Should().Contain("bogus");

        await service.UpdateAsync(s =>
        {
            s.IssueView = IssueView.Kanban;
            s.KanbanHiddenColumns = [];
        });
        using var reloaded = NewService();
        await reloaded.LoadAsync();
        reloaded.Current.IssueView.Should().Be(IssueView.Kanban);
        reloaded.Current.KanbanHiddenColumns.Should().BeEmpty();
        AppSettings.PropertyNames.Should().Contain([nameof(AppSettings.IssueView), nameof(AppSettings.KanbanHiddenColumns)]);
    }

    [Fact]
    public async Task Legacy_expanded_paths_are_ignored()
    {
        // Older versions stored the expanded nodes; now everything is open unless collapsed.
        WriteSettings("{ \"expandedPaths\": [\"Work\", \"Work/Issues\"] }");
        using var service = NewService();

        await service.LoadAsync();

        service.Current.CollapsedPaths.Should().BeEmpty();
        _log.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task File_is_indented_camel_case_json_with_enum_names()
    {
        using var service = NewService();
        service.Current.Theme = AppTheme.Light;
        service.Current.DataPath = _dataPath;

        await service.SaveAsync();

        string json = File.ReadAllText(_file);
        json.Should().Contain("\"theme\": \"Light\"").And.Contain("\"mcpPort\": 8765").And.Contain("\"window\": null").And.Contain("\n  \"");
        using var parsed = JsonDocument.Parse(json);
        parsed.RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            AppSettings.PropertyNames.Select(n => char.ToLowerInvariant(n[0]) + n[1..]));
    }

    [Fact]
    public async Task Save_creates_the_settings_folder_and_the_data_folder()
    {
        using var service = NewService();
        service.Current.DataPath = _dataPath;

        await service.SaveAsync();

        File.Exists(_file).Should().BeTrue();
        Directory.Exists(_dataPath).Should().BeTrue();
        Directory.GetFiles(Path.GetDirectoryName(_file)!, "*.tmp").Should().BeEmpty();
    }

    [Fact]
    public async Task Save_normalizes_the_data_path()
    {
        using var service = NewService();
        service.Current.DataPath = $" {_tmp.Path}{Path.DirectorySeparatorChar}data{Path.DirectorySeparatorChar}..{Path.DirectorySeparatorChar}data{Path.DirectorySeparatorChar} ";

        await service.SaveAsync();

        service.Current.DataPath.Should().Be(_dataPath);
        using var reader = NewService();
        await reader.LoadAsync();
        reader.Current.DataPath.Should().Be(_dataPath);
    }

    // ----- lenient loading -------------------------------------------------------------------

    [Fact]
    public async Task Unknown_properties_are_ignored_and_missing_ones_default()
    {
        WriteSettings("{ \"theme\": \"dark\", \"futureOption\": { \"x\": 1 }, \"mcpPort\": 2000 }");
        using var service = NewService();

        await service.LoadAsync();

        service.Current.Theme.Should().Be(AppTheme.Dark);
        service.Current.McpPort.Should().Be(2000);
        service.Current.MinimizeToTray.Should().BeTrue();
        service.Current.DataPath.Should().Be(AppSettings.DefaultDataPath);
        _log.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task Comments_and_trailing_commas_are_tolerated()
    {
        WriteSettings("{\n  // hand edited\n  \"mcpEnabled\": true,\n}\n");
        using var service = NewService();

        await service.LoadAsync();

        service.Current.McpEnabled.Should().BeTrue();
        File.Exists(_file).Should().BeTrue("a readable file must not be treated as corrupt");
    }

    [Theory]
    [InlineData("{ \"theme\": \"dark\"")]
    [InlineData("not json at all")]
    [InlineData("{ \"mcpPort\": \"eight\" }")]
    [InlineData("null")]
    [InlineData("")]
    public async Task Corrupt_file_yields_defaults_and_is_renamed_to_bak(string content)
    {
        WriteSettings(content);
        File.WriteAllText(_file + ".bak", "older backup");
        using var service = NewService();
        service.Current.Theme = AppTheme.Dark;
        var events = Capture(service);

        await service.LoadAsync();

        service.Current.ChangedPropertiesSince(new AppSettings()).Should().BeEmpty();
        File.Exists(_file).Should().BeFalse();
        File.ReadAllText(_file + ".bak").Should().Be(content, "the corrupt file is kept for inspection, replacing an older backup");
        _log.Warnings.Should().ContainSingle().Which.Should().Contain("settings.json.bak");
        events.Should().ContainSingle().Which.Properties.Should().Equal(nameof(AppSettings.Theme));
    }

    [Fact]
    public async Task Invalid_values_fall_back_individually_without_touching_the_file()
    {
        string original = "{ \"theme\": \"neon\", \"mcpPort\": 80, \"dataPath\": \"relative\\\\folder\", \"mcpEnabled\": true, \"window\": { \"x\": 1, \"y\": 2, \"width\": 0, \"height\": 100 } }";
        WriteSettings(original);
        using var service = NewService();

        await service.LoadAsync();

        service.Current.Theme.Should().Be(AppTheme.System);
        service.Current.McpPort.Should().Be(AppSettings.DefaultMcpPort);
        service.Current.DataPath.Should().Be(AppSettings.DefaultDataPath);
        service.Current.Window.Should().BeNull();
        service.Current.McpEnabled.Should().BeTrue("valid values next to invalid ones are kept");
        File.ReadAllText(_file).Should().Be(original);
        File.Exists(_file + ".bak").Should().BeFalse();
        _log.Warnings.Should().HaveCount(4).And.AllSatisfy(w => w.Should().Contain("Ignoring invalid setting"));
    }

    [Fact]
    public async Task Environment_variables_in_the_data_path_are_expanded()
    {
        WriteSettings("{ \"dataPath\": \"%TEMP%\\\\OrganizerEnvTest\" }");
        using var service = NewService();

        await service.LoadAsync();

        service.Current.DataPath.Should().Be(Path.Combine(Path.GetFullPath(Environment.GetEnvironmentVariable("TEMP")!), "OrganizerEnvTest"));
    }

    [Fact]
    public async Task Load_reports_which_properties_differ_from_the_previous_values()
    {
        WriteSettings("{ \"theme\": \"Light\", \"mcpPort\": 3000 }");
        using var service = NewService();
        service.Current.McpPort = 3000;
        var events = Capture(service);

        await service.LoadAsync();

        events.Should().ContainSingle().Which.Properties.Should().Equal(nameof(AppSettings.Theme));
        events[0].Previous.Theme.Should().Be(AppTheme.System);
        events[0].Current.Theme.Should().Be(AppTheme.Light);
    }

    // ----- validation on save ----------------------------------------------------------------

    [Theory]
    [InlineData(1023)]
    [InlineData(65536)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Save_rejects_ports_outside_the_range(int port)
    {
        using var service = NewService();
        service.Current.DataPath = _dataPath;
        service.Current.McpPort = port;
        var events = Capture(service);

        var act = () => service.SaveAsync();

        var ex = (await act.Should().ThrowAsync<SettingsValidationException>()).Which;
        ex.Errors.Should().ContainSingle().Which.Property.Should().Be(nameof(AppSettings.McpPort));
        ex.Message.Should().Contain("1024").And.Contain("65535");
        File.Exists(_file).Should().BeFalse();
        events.Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("relative\\path")]
    [InlineData("\\rooted-but-not-qualified")]
    [InlineData("C:\\bad|name")]
    public async Task Save_rejects_data_paths_that_are_not_absolute(string path)
    {
        using var service = NewService();
        service.Current.DataPath = path;

        var act = () => service.SaveAsync();

        var ex = (await act.Should().ThrowAsync<SettingsValidationException>()).Which;
        ex.Errors.Should().ContainSingle().Which.Property.Should().Be(nameof(AppSettings.DataPath));
        File.Exists(_file).Should().BeFalse();
    }

    [Fact]
    public async Task Save_rejects_a_data_path_that_cannot_be_created()
    {
        _tmp.WriteFile("blocker.txt", "x");
        using var service = NewService();

        service.Current.DataPath = _tmp.Sub("blocker.txt");
        var isFile = () => service.SaveAsync();
        (await isFile.Should().ThrowAsync<SettingsValidationException>()).Which.Message.Should().Contain("is a file");

        service.Current.DataPath = _tmp.Sub("blocker.txt", "sub");
        var underFile = () => service.SaveAsync();
        (await underFile.Should().ThrowAsync<SettingsValidationException>()).Which.Message.Should().Contain("Cannot create data folder");
    }

    [Fact]
    public async Task Save_reports_every_error_at_once()
    {
        using var service = NewService();
        service.Current.DataPath = "nope";
        service.Current.McpPort = 1;
        service.Current.Window = new WindowPlacement { Width = 100, Height = -1 };
        service.Current.Theme = (AppTheme)42;

        var act = () => service.SaveAsync();

        (await act.Should().ThrowAsync<SettingsValidationException>()).Which.Errors.Select(e => e.Property).Should().BeEquivalentTo(
            nameof(AppSettings.Theme), nameof(AppSettings.McpPort), nameof(AppSettings.Window), nameof(AppSettings.DataPath));
    }

    // ----- change notification ---------------------------------------------------------------

    [Fact]
    public async Task Changed_lists_only_the_properties_that_changed_since_the_last_save()
    {
        using var service = NewService();
        service.Current.DataPath = _dataPath;
        await service.SaveAsync();
        var events = Capture(service);

        service.Current.McpEnabled = true;
        service.Current.McpPort = 4321;
        await service.SaveAsync();

        var e = events.Should().ContainSingle().Subject;
        e.Properties.Should().Equal(nameof(AppSettings.McpEnabled), nameof(AppSettings.McpPort));
        e.Contains(nameof(AppSettings.McpPort)).Should().BeTrue();
        e.Contains(nameof(AppSettings.Theme)).Should().BeFalse();
        e.Previous.McpPort.Should().Be(AppSettings.DefaultMcpPort);
        e.Current.McpPort.Should().Be(4321);
        e.Current.Should().NotBeSameAs(service.Current, "the event carries a snapshot");
    }

    [Fact]
    public async Task Saving_unchanged_settings_raises_nothing_but_still_writes_the_file()
    {
        using var service = NewService();
        service.Current.DataPath = _dataPath;
        await service.SaveAsync();
        File.Delete(_file);
        var events = Capture(service);

        service.Current.Window = new WindowPlacement { Width = 800, Height = 600 };
        service.Current.Window = null;
        await service.SaveAsync();

        events.Should().BeEmpty();
        File.Exists(_file).Should().BeTrue();
    }

    [Fact]
    public async Task Window_placement_and_data_path_changes_are_compared_by_value()
    {
        using var service = NewService();
        service.Current.DataPath = _dataPath;
        service.Current.Window = new WindowPlacement { X = 1, Y = 2, Width = 800, Height = 600 };
        await service.SaveAsync();
        var events = Capture(service);

        service.Current.Window = new WindowPlacement { X = 1, Y = 2, Width = 800, Height = 600 };
        service.Current.DataPath = _dataPath.ToUpperInvariant();
        await service.SaveAsync();
        events.Should().BeEmpty("an equal placement and a case-only path difference are not changes");

        service.Current.Window = service.Current.Window with { IsMaximized = true };
        await service.SaveAsync();
        events.Should().ContainSingle().Which.Properties.Should().Equal(nameof(AppSettings.Window));
    }

    [Fact]
    public async Task UpdateAsync_applies_the_change_and_saves()
    {
        using var service = NewService();
        service.Current.DataPath = _dataPath;
        await service.SaveAsync();
        var events = Capture(service);

        await service.UpdateAsync(s => s.LastSelectedPath = "Work/Notes/3");

        events.Should().ContainSingle().Which.Properties.Should().Equal(nameof(AppSettings.LastSelectedPath));
        File.ReadAllText(_file).Should().Contain("\"lastSelectedPath\": \"Work/Notes/3\"");
    }

    [Fact]
    public async Task Failed_save_keeps_the_previous_baseline()
    {
        using var service = NewService();
        service.Current.DataPath = _dataPath;
        await service.SaveAsync();
        var events = Capture(service);

        service.Current.McpPort = 1;
        service.Current.Theme = AppTheme.Dark;
        await service.Invoking(s => s.SaveAsync()).Should().ThrowAsync<SettingsValidationException>();
        service.Current.McpPort = 5000;
        await service.SaveAsync();

        events.Should().ContainSingle().Which.Properties.Should().Equal(nameof(AppSettings.Theme), nameof(AppSettings.McpPort));
    }

    [Fact]
    public async Task Current_instance_is_stable_across_loads()
    {
        using var service = NewService();
        AppSettings before = service.Current;
        WriteSettings("{ \"theme\": \"Dark\" }");

        await service.LoadAsync();

        service.Current.Should().BeSameAs(before);
        before.Theme.Should().Be(AppTheme.Dark);
    }

    [Fact]
    public async Task Concurrent_saves_are_serialized_and_leave_a_valid_file()
    {
        using var service = NewService();
        service.Current.DataPath = _dataPath;
        var events = Capture(service);

        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => service.UpdateAsync(s => s.McpPort = 2000 + i)));

        using var reader = NewService();
        await reader.LoadAsync();
        reader.Current.McpPort.Should().Be(service.Current.McpPort);
        events.Should().NotBeEmpty();
        events.Should().AllSatisfy(e => e.Properties.Should().NotBeEmpty());
    }

    private void WriteSettings(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, content);
    }
}

public class SettingsValidatorTests
{
    [Theory]
    [InlineData(1023, false)]
    [InlineData(1024, true)]
    [InlineData(8765, true)]
    [InlineData(65535, true)]
    [InlineData(65536, false)]
    public void Port_range_is_inclusive(int port, bool valid)
    {
        (SettingsValidator.ValidatePort(port) is null).Should().Be(valid);
    }

    [Fact]
    public void Data_path_is_normalized_without_touching_the_disk()
    {
        SettingsValidator.TryNormalizeDataPath(@"C:\Users\x\..\Organizer\", out string normalized, out string? error).Should().BeTrue();
        normalized.Should().Be(@"C:\Users\Organizer");
        error.Should().BeNull();

        SettingsValidator.TryNormalizeDataPath(@"C:\", out normalized, out _).Should().BeTrue();
        normalized.Should().Be(@"C:\", "a drive root keeps its separator");

        SettingsValidator.TryNormalizeDataPath(@"C:relative", out _, out error).Should().BeFalse();
        error.Should().Contain("absolute");

        SettingsValidator.TryNormalizeDataPath(null, out _, out error).Should().BeFalse();
        error.Should().Contain("empty");
    }

    [Fact]
    public void Validate_collects_errors_by_property()
    {
        var settings = new AppSettings { McpPort = 70000, DataPath = "x" };

        var errors = SettingsValidator.Validate(settings, ensureDataFolder: false);

        errors.Select(e => e.Property).Should().Equal(nameof(AppSettings.McpPort), nameof(AppSettings.DataPath));
        errors[0].ToString().Should().StartWith("McpPort: ");
        SettingsValidator.Validate(new AppSettings(), ensureDataFolder: false).Should().BeEmpty();
    }
}
