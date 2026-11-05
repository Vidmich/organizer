using Microsoft.Extensions.Logging;
using Organizer.Core.Markdown;
using Organizer.Core.Model;

namespace Organizer.Core.Tests;

public class ItemMapperTests
{
    private static readonly ItemMapper Mapper = ItemMapper.Default;

    private static Item Load(string sample, ListType type) =>
        Mapper.ToItem(FrontMatterSerializer.Parse(Samples.Read(sample)), type, sample);

    [Fact]
    public void Issue_fields_are_mapped()
    {
        var issue = Load("issue-full.md", ListType.Issues).Should().BeOfType<Issue>().Subject;

        issue.Id.Should().Be(12);
        issue.Title.Should().Be("Crash on start");
        issue.Status.Should().Be(IssueStatus.InProgress);
        issue.Priority.Should().Be(Priority.High);
        issue.Labels.Should().Equal("ui", "urgent");
        issue.Tags.Should().Equal("v1");
        issue.Order.Should().Be(3);
        issue.Created.Should().Be(new DateTimeOffset(2026, 9, 11, 10, 15, 0, TimeSpan.FromHours(2)));
        issue.Updated.Should().Be(new DateTimeOffset(2026, 9, 11, 10, 20, 0, TimeSpan.FromHours(2)));
        issue.Body.Should().StartWith("# Crash on start\n");
        issue.Body.Should().EndWith("```\n");
        issue.ExtraFields.Should().BeEmpty();
        issue.IsClosed.Should().BeFalse();
        issue.Slug.Should().Be("crash-on-start");
        issue.FileName.Should().Be("0012-crash-on-start.md");
    }

    [Fact]
    public void Task_fields_are_mapped()
    {
        var task = Load("task-with-parent.md", ListType.Tasks).Should().BeOfType<TaskItem>().Subject;

        task.Id.Should().Be(2);
        task.Done.Should().BeFalse();
        task.Due.Should().Be(new DateOnly(2026, 10, 1));
        task.Priority.Should().Be(Priority.Medium);
        task.ParentId.Should().Be(1);
        task.IsMilestone.Should().BeFalse();
        task.Order.Should().Be(20);
    }

    [Fact]
    public void Milestone_is_mapped()
    {
        var task = Load("task-milestone.md", ListType.Tasks).Should().BeOfType<TaskItem>().Subject;

        task.IsMilestone.Should().BeTrue();
        task.ParentId.Should().BeNull();
        task.Due.Should().BeNull();
    }

    [Fact]
    public void Note_fields_are_mapped()
    {
        var note = Load("note.md", ListType.Notes).Should().BeOfType<Note>().Subject;

        note.Id.Should().Be(1);
        note.Title.Should().Be("Meeting 2026-09-11");
        note.Tags.Should().Equal("meeting", "planning");
        note.Body.Should().Be("- decided on WinUI 3\n- data as markdown\n");
    }

    [Fact]
    public void Parent_is_a_task_field_only()
    {
        var doc = FrontMatterSerializer.Parse("---\nid: 3\ntitle: Pancakes\nparent: 2\ntags: []\norder: 0\n---\n");

        var note = Mapper.ToItem(doc, ListType.Notes).Should().BeOfType<Note>().Subject;
        note.ParentId.Should().BeNull("notes sit in folders, not under notes");
        note.ExtraFields.Should().BeEmpty("parent is a known key and is dropped for notes");

        Mapper.ToDocument(note).FrontMatter.Keys.Should().Equal("id", "title", "tags", "order", "created", "updated");
        Mapper.ToDocument(new Note { Id = 1, Title = "top", ParentId = 2 }).FrontMatter.Keys.Should().NotContain("parent");
        Mapper.ToDocument(new Issue { Id = 1, Title = "i", ParentId = 5 }).FrontMatter.Keys.Should().NotContain("parent", "issues do not nest");
        Mapper.ToDocument(new TaskItem { Id = 1, Title = "t", ParentId = 5 }).FrontMatter["parent"].Should().Be(5);
    }

    [Fact]
    public void Folder_metadata_round_trips()
    {
        var doc = FrontMatterSerializer.Parse("---\ncreated: 2026-09-11T10:15:00+02:00\ncolor: red\n---\nRecipes to try\n");

        var meta = Mapper.ToFolderMetadata(doc, "Recipes");

        meta.Created.Should().Be(new DateTimeOffset(2026, 9, 11, 10, 15, 0, TimeSpan.FromHours(2)));
        meta.Description.Should().Be("Recipes to try\n");
        meta.ExtraFields.Keys.Should().Equal("color");

        var written = Mapper.ToDocument(meta);
        written.FrontMatter.Keys.Should().Equal("created", "color");
        written.Body.Should().Be("Recipes to try\n");
    }

    [Fact]
    public void Unknown_keys_are_kept_in_ExtraFields_and_written_back()
    {
        string original = Samples.Read("unknown-keys.md");
        var issue = Mapper.ToItem(FrontMatterSerializer.Parse(original), ListType.Issues, "unknown-keys.md");

        issue.ExtraFields.Keys.Should().Equal("assignee", "estimate", "links", "meta");
        issue.ExtraFields["assignee"].Should().Be("alice");
        issue.ExtraFields["estimate"].Should().Be(3);

        string rewritten = FrontMatterSerializer.Write(Mapper.ToDocument(issue));

        rewritten.Should().Be(original);
    }

    [Theory]
    [InlineData("issue-full.md", ListType.Issues)]
    [InlineData("task-with-parent.md", ListType.Tasks)]
    [InlineData("task-milestone.md", ListType.Tasks)]
    [InlineData("note.md", ListType.Notes)]
    [InlineData("unknown-keys.md", ListType.Issues)]
    [InlineData("crlf.md", ListType.Issues)]
    [InlineData("quoted-title.md", ListType.Issues)]
    public void Item_round_trip_through_model_is_byte_for_byte(string sample, ListType type)
    {
        string original = Samples.Read(sample);

        var item = Mapper.ToItem(FrontMatterSerializer.Parse(original), type, sample);
        string rewritten = FrontMatterSerializer.Write(Mapper.ToDocument(item));

        rewritten.Should().Be(original);
    }

    [Fact]
    public void File_without_front_matter_takes_title_from_heading()
    {
        var note = Load("no-front-matter.md", ListType.Notes);

        note.Title.Should().Be("Just a heading");
        note.Id.Should().Be(0);
        note.Body.Should().StartWith("# Just a heading\n");
    }

    [Fact]
    public void File_without_front_matter_or_heading_takes_title_and_id_from_file_name()
    {
        var doc = FrontMatterSerializer.Parse("plain text only\n");

        var note = Mapper.ToItem(doc, ListType.Notes, @"C:\data\P\Notes\0007-shopping-list.md");

        note.Id.Should().Be(7);
        note.Title.Should().Be("Shopping list");
        note.FilePath.Should().Be(@"C:\data\P\Notes\0007-shopping-list.md");
    }

    [Fact]
    public void Front_matter_id_wins_over_file_name_id_and_logs_warning()
    {
        var logger = new CapturingLogger();
        var mapper = new ItemMapper(logger);

        var issue = mapper.ToItem(FrontMatterSerializer.Parse(Samples.Read("0009-mismatch.md")), ListType.Issues, "0009-mismatch.md");

        issue.Id.Should().Be(42);
        logger.Warnings.Should().ContainSingle(w => w.Contains("42") && w.Contains("9"));
    }

    [Fact]
    public void A_new_issue_is_planned_but_a_file_without_a_status_reads_as_open()
    {
        new Issue().Status.Should().Be(IssueStatus.Planned);

        var old = (Issue)Mapper.ToItem(FrontMatterSerializer.Parse("---\nid: 1\ntitle: x\n---\n"), ListType.Issues);
        var planned = (Issue)Mapper.ToItem(FrontMatterSerializer.Parse("---\nid: 2\ntitle: y\nstatus: planned\n---\n"), ListType.Issues);

        old.Status.Should().Be(IssueStatus.Open, "files written before 'planned' existed may leave the status out");
        planned.Status.Should().Be(IssueStatus.Planned);
        FrontMatterSerializer.Write(Mapper.ToDocument(planned)).Should().Contain("status: planned\n");
    }

    [Fact]
    public void Invalid_enum_falls_back_to_default_and_logs_warning()
    {
        var logger = new CapturingLogger();
        var mapper = new ItemMapper(logger);
        var doc = FrontMatterSerializer.Parse("---\nid: 1\ntitle: x\nstatus: bogus\npriority: HIGH\n---\n");

        var issue = (Issue)mapper.ToItem(doc, ListType.Issues);

        issue.Status.Should().Be(IssueStatus.Open);
        issue.Priority.Should().Be(Priority.High, "enum parsing is case-insensitive");
        logger.Warnings.Should().ContainSingle(w => w.Contains("bogus"));
    }

    [Fact]
    public void Invalid_scalar_values_fall_back_to_defaults_and_log_one_warning_each()
    {
        var logger = new CapturingLogger();
        var mapper = new ItemMapper(logger);
        var doc = FrontMatterSerializer.Parse(
            "---\nid: abc\ntitle: x\ndone: maybe\ndue: someday\nparent: 1.5\ncreated: never\nupdated: \"\"\norder: []\n---\n");

        var task = (TaskItem)mapper.ToItem(doc, ListType.Tasks, "0007-x.md");

        task.Id.Should().Be(7, "the file name id is the fallback");
        task.Done.Should().BeFalse();
        task.Due.Should().BeNull();
        task.ParentId.Should().BeNull();
        task.Created.Should().Be(default);
        task.Updated.Should().Be(default);
        task.Order.Should().Be(0);
        logger.Warnings.Should().HaveCount(7).And.OnlyContain(w => w.StartsWith("0007-x.md: '"));
        logger.Warnings.Should().Contain(w => w.Contains("'id: abc' is not a valid integer"));
        logger.Warnings.Should().Contain(w => w.Contains("'done: maybe' is not a valid boolean"));
        logger.Warnings.Should().Contain(w => w.Contains("'due: someday' is not a valid date"));
        logger.Warnings.Should().Contain(w => w.Contains("'created: never' is not a valid date/time"));
    }

    [Theory]
    [InlineData("yes", true)]
    [InlineData("On", true)]
    [InlineData("1", true)]
    [InlineData("TRUE", true)]
    [InlineData("y", true)]
    [InlineData("no", false)]
    [InlineData("off", false)]
    [InlineData("0", false)]
    [InlineData("n", false)]
    public void Boolean_values_parse_leniently(string text, bool expected)
    {
        var doc = FrontMatterSerializer.Parse($"---\nid: 1\ntitle: x\ndone: {text}\nmilestone: {text}\n---\n");

        var task = (TaskItem)Mapper.ToItem(doc, ListType.Tasks);

        task.Done.Should().Be(expected);
        task.IsMilestone.Should().Be(expected);
    }

    [Fact]
    public void Dates_accept_timestamps_and_timestamps_accept_dates()
    {
        var doc = FrontMatterSerializer.Parse(
            "---\nid: 1\ntitle: x\ndue: 2026-12-31T23:00:00+02:00\ncreated: 2026-09-11\nupdated: 2026-09-11 10:15:00Z\n---\n");

        var task = (TaskItem)Mapper.ToItem(doc, ListType.Tasks);

        task.Due.Should().Be(new DateOnly(2026, 12, 31));
        task.Created.Should().Be(new DateTimeOffset(2026, 9, 11, 0, 0, 0, TimeSpan.Zero));
        task.Updated.Should().Be(new DateTimeOffset(2026, 9, 11, 10, 15, 0, TimeSpan.Zero));
    }

    [Fact]
    public void Archived_status_round_trips_and_counts_as_closed_and_archived()
    {
        var doc = FrontMatterSerializer.Parse("---\nid: 1\ntitle: x\nstatus: archived\n---\n");

        var issue = (Issue)Mapper.ToItem(doc, ListType.Issues);

        issue.Status.Should().Be(IssueStatus.Archived);
        issue.IsArchived.Should().BeTrue();
        issue.IsClosed.Should().BeTrue();
        Mapper.ToDocument(issue).FrontMatter["status"].Should().Be(IssueStatus.Archived);
        new Issue { Status = IssueStatus.Closed }.IsArchived.Should().BeFalse();
        new Note().IsArchived.Should().BeFalse();
    }

    [Fact]
    public void Typed_front_matter_values_are_taken_as_they_are()
    {
        var doc = new MarkdownDocument { HasFrontMatter = true };
        doc.FrontMatter["id"] = 12L;
        doc.FrontMatter["title"] = "typed";
        doc.FrontMatter["status"] = IssueStatus.Resolved;
        doc.FrontMatter["priority"] = "critical";
        doc.FrontMatter["labels"] = new[] { "a", "", "b" };
        doc.FrontMatter["tags"] = 42;
        doc.FrontMatter["created"] = new DateOnly(2026, 1, 2);
        doc.FrontMatter["updated"] = new DateTime(2026, 1, 3, 4, 5, 6, DateTimeKind.Utc);

        var issue = (Issue)Mapper.ToItem(doc, ListType.Issues);

        issue.Id.Should().Be(12);
        issue.Status.Should().Be(IssueStatus.Resolved);
        issue.Priority.Should().Be(Priority.Critical);
        issue.Labels.Should().Equal("a", "b");
        issue.Tags.Should().Equal("42");
        issue.Created.Should().Be(new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero));
        issue.Updated.Should().Be(new DateTimeOffset(2026, 1, 3, 4, 5, 6, TimeSpan.Zero));
    }

    [Fact]
    public void Unknown_list_type_is_inferred_from_the_folder_name_and_logged()
    {
        var logger = new CapturingLogger();
        var mapper = new ItemMapper(logger);
        var doc = FrontMatterSerializer.Parse("---\ntype: bugs\nnextId: 4\n---\n");

        var meta = mapper.ToListMetadata(doc, "Tasks");

        meta.Type.Should().Be(ListType.Tasks);
        meta.NextId.Should().Be(4);
        logger.Warnings.Should().ContainSingle(w => w.Contains("unknown list type 'bugs'"));
    }

    [Fact]
    public void Project_metadata_keeps_unknown_keys_and_defaults_the_rest()
    {
        var doc = FrontMatterSerializer.Parse("---\ncolor: red\n---\n\nAbout.\n");

        var meta = Mapper.ToProjectMetadata(doc, "Alpha");

        meta.IsDefault.Should().BeFalse();
        meta.Created.Should().Be(default);
        meta.Description.Should().Be("About.\n");
        meta.ExtraFields.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, object?>("color", "red"));
        var back = Mapper.ToDocument(meta);
        back.FrontMatter.Keys.Should().Equal("created", "color");
    }

    [Theory]
    [InlineData("in-progress")]
    [InlineData("InProgress")]
    [InlineData("in_progress")]
    [InlineData("in progress")]
    [InlineData("IN-PROGRESS")]
    public void Enum_names_parse_leniently(string text)
    {
        EnumNames.TryParse(text, out IssueStatus status).Should().BeTrue();
        status.Should().Be(IssueStatus.InProgress);
        EnumNames.ToName(IssueStatus.InProgress).Should().Be("in-progress");
    }

    [Fact]
    public void Type_specific_keys_are_only_written_for_that_type()
    {
        var note = new Note { Id = 1, Title = "n", Created = DateTimeOffset.UnixEpoch, Updated = DateTimeOffset.UnixEpoch };
        var task = new TaskItem { Id = 2, Title = "t", Created = DateTimeOffset.UnixEpoch, Updated = DateTimeOffset.UnixEpoch };

        var noteDoc = Mapper.ToDocument(note);
        var taskDoc = Mapper.ToDocument(task);

        noteDoc.FrontMatter.Keys.Should().Equal("id", "title", "tags", "order", "created", "updated");
        taskDoc.FrontMatter.Keys.Should().Equal("id", "title", "done", "priority", "tags", "order", "created", "updated");
        FrontMatterSerializer.Write(taskDoc).Should().Be(
            "---\nid: 2\ntitle: t\ndone: false\npriority: medium\ntags: []\norder: 0\n" +
            "created: 1970-01-01T00:00:00+00:00\nupdated: 1970-01-01T00:00:00+00:00\n---\n");
    }

    [Fact]
    public void Extra_fields_cannot_override_known_keys()
    {
        var note = new Note { Id = 1, Title = "real" };
        note.ExtraFields["title"] = "hijack";
        note.ExtraFields["custom"] = "ok";

        var doc = Mapper.ToDocument(note);

        doc.FrontMatter["title"].Should().Be("real");
        doc.FrontMatter["custom"].Should().Be("ok");
    }

    [Fact]
    public void Comma_separated_string_is_accepted_for_lists()
    {
        var doc = FrontMatterSerializer.Parse("---\nid: 1\ntitle: x\nlabels: a, b ,c\n---\n");

        var issue = (Issue)Mapper.ToItem(doc, ListType.Issues);

        issue.Labels.Should().Equal("a", "b", "c");
    }

    [Fact]
    public void List_metadata_round_trips()
    {
        string original = Samples.Read("_list.md");

        var meta = Mapper.ToListMetadata(FrontMatterSerializer.Parse(original), "Issues");

        meta.Type.Should().Be(ListType.Issues);
        meta.NextId.Should().Be(13);
        meta.Description.Should().Be("Bugs and feature requests.\n");
        FrontMatterSerializer.Write(Mapper.ToDocument(meta)).Should().Be(original);
    }

    [Theory]
    [InlineData("Issues", ListType.Issues)]
    [InlineData("Bugs", ListType.Issues)]
    [InlineData("Tasks", ListType.Tasks)]
    [InlineData("Milestones", ListType.Tasks)]
    [InlineData("todo", ListType.Tasks)]
    [InlineData("Notes", ListType.Notes)]
    [InlineData("Random", ListType.Notes)]
    [InlineData(null, ListType.Notes)]
    public void List_type_is_inferred_from_folder_name_when_missing(string? folder, ListType expected)
    {
        var meta = Mapper.ToListMetadata(new MarkdownDocument(), folder);

        meta.Type.Should().Be(expected);
        meta.NextId.Should().Be(1);
    }

    [Fact]
    public void Project_metadata_round_trips()
    {
        string original = Samples.Read("_project.md");

        var meta = Mapper.ToProjectMetadata(FrontMatterSerializer.Parse(original), "No project");

        meta.IsDefault.Should().BeTrue();
        meta.Created.Should().Be(new DateTimeOffset(2026, 9, 1, 8, 0, 0, TimeSpan.Zero));
        FrontMatterSerializer.Write(Mapper.ToDocument(meta)).Should().Be(original);
    }

    private sealed class CapturingLogger : ILogger<ItemMapper>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }
}
