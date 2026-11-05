using Organizer.Core.History;
using Organizer.Core.Model;

namespace Organizer.Presentation.Tests;

public sealed class HistoryTextsTests
{
    private static HistoryEntry Entry(HistoryKind kind, HistorySource source, bool unrecorded = false, bool body = false, params FieldChange[] changes) =>
        new(DateTimeOffset.UnixEpoch, source, kind, ListType.Issues, changes, body, "---\ntitle: x\n---\n") { IsUnrecorded = unrecorded };

    [Theory]
    [InlineData(HistoryKind.Created, HistorySource.App, "Created in the app")]
    [InlineData(HistoryKind.Created, HistorySource.Mcp, "Created by an AI assistant")]
    [InlineData(HistoryKind.Created, HistorySource.Outside, "Created outside Organizer")]
    [InlineData(HistoryKind.Created, HistorySource.Unknown, "Created")]
    [InlineData(HistoryKind.Edited, HistorySource.App, "Edited in the app")]
    [InlineData(HistoryKind.Edited, HistorySource.Mcp, "Edited by an AI assistant")]
    [InlineData(HistoryKind.Edited, HistorySource.Outside, "Changed outside Organizer")]
    [InlineData(HistoryKind.Moved, HistorySource.App, "Moved in the app")]
    [InlineData(HistoryKind.Restored, HistorySource.App, "Earlier version restored in the app")]
    [InlineData(HistoryKind.Recorded, HistorySource.Unknown, "Version from before history was kept")]
    public void Headers_say_what_happened_and_who_did_it(HistoryKind kind, HistorySource source, string expected)
    {
        HistoryTexts.Header(Entry(kind, source)).Should().Be(expected);
        HistoryTexts.Note(Entry(kind, source)).Should().BeEmpty();
        HistoryTexts.Glyph(Entry(kind, source)).Should().NotBeEmpty();
    }

    [Fact]
    public void An_unrecorded_current_state_is_explained()
    {
        HistoryEntry first = Entry(HistoryKind.Recorded, HistorySource.Unknown, unrecorded: true);
        HistoryEntry changed = Entry(HistoryKind.Edited, HistorySource.Outside, unrecorded: true);

        HistoryTexts.Header(first).Should().Be("Current version");
        HistoryTexts.Note(first).Should().Be("History starts with the next change.");
        HistoryTexts.Header(changed).Should().Be("Changed outside Organizer");
        HistoryTexts.Note(changed).Should().StartWith("The file changed while Organizer did not see it");
    }

    [Fact]
    public void Glyphs_follow_the_kind_then_the_source()
    {
        HistoryTexts.Glyph(Entry(HistoryKind.Edited, HistorySource.Mcp))
            .Should().NotBe(HistoryTexts.Glyph(Entry(HistoryKind.Edited, HistorySource.App)))
            .And.NotBe(HistoryTexts.Glyph(Entry(HistoryKind.Edited, HistorySource.Outside)));
        HistoryTexts.Glyph(Entry(HistoryKind.Moved, HistorySource.Mcp)).Should().NotBe(HistoryTexts.Glyph(Entry(HistoryKind.Restored, HistorySource.Mcp)));
    }

    [Fact]
    public void Changes_read_from_old_to_new_with_the_body_last()
    {
        HistoryEntry entry = Entry(HistoryKind.Edited, HistorySource.App, body: true,
            changes: [new FieldChange(HistoryDiff.Status, "open", "resolved"), new FieldChange(HistoryDiff.Labels, null, "bug, ui"), new FieldChange(HistoryDiff.Kind, "task", "milestone")]);

        HistoryTexts.Changes(entry).Should().Equal("Status: open → resolved", "Labels: none → bug, ui", "Type: task → milestone", "Body edited");
        HistoryTexts.Changes(Entry(HistoryKind.Created, HistorySource.App)).Should().BeEmpty();
        HistoryTexts.Change(new FieldChange(HistoryDiff.Tags, "x", null)).Should().Be("Tags: x → none");
    }

    [Fact]
    public void The_fields_of_a_version_fit_on_one_line()
    {
        HistoryTexts.Fields(new Issue { Status = IssueStatus.InProgress, Priority = Priority.High, Labels = ["bug"], Tags = ["ui"] })
            .Should().Be("In progress · High · Labels: bug · Tags: ui");
        HistoryTexts.Fields(new Issue()).Should().Be("Planned · Medium");
        HistoryTexts.Fields(new TaskItem { Done = true, Due = new DateOnly(2026, 12, 1), Priority = Priority.Low })
            .Should().Be("Task · Done · Due 2026-12-01 · Low");
        HistoryTexts.Fields(new TaskItem { IsMilestone = true }).Should().Be("Milestone · Not done · Medium");
        HistoryTexts.Fields(new Note { Tags = ["a", "b"] }).Should().Be("Tags: a, b");
    }

    [Fact]
    public void Versions_are_counted()
    {
        HistoryTexts.Count(1).Should().Be("1 version");
        HistoryTexts.Count(3).Should().Be("3 versions");
    }
}
