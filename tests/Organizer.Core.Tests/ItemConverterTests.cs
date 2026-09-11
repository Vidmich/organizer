using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

public class ItemConverterTests
{
    private static Issue SampleIssue() => new()
    {
        Id = 7,
        Title = "Crash",
        Body = "body\n",
        Status = IssueStatus.Resolved,
        Priority = Priority.High,
        Labels = ["ui", "urgent"],
        Tags = ["v1", "ui"],
        Order = 4,
        Created = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
        Updated = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero),
        FilePath = @"C:\x\0007-crash.md",
        LineEnding = "\r\n",
        ExtraFields = { ["assignee"] = "alice" },
    };

    [Fact]
    public void Common_fields_are_copied_but_identity_is_not()
    {
        var issue = SampleIssue();

        var note = ItemConverter.Convert(issue, ListType.Notes).Should().BeOfType<Note>().Subject;

        note.Id.Should().Be(0);
        note.FilePath.Should().BeEmpty();
        note.List.Should().BeNull();
        note.Title.Should().Be("Crash");
        note.Body.Should().Be("body\n");
        note.Created.Should().Be(issue.Created);
        note.Updated.Should().Be(issue.Updated);
        note.Order.Should().Be(4);
        note.LineEnding.Should().Be("\r\n");
        note.ExtraFields["assignee"].Should().Be("alice");
        note.Tags.Should().Equal("v1", "ui", "urgent");
        note.Tags.Should().NotBeSameAs(issue.Tags);
    }

    [Fact]
    public void Issue_to_task_maps_done_from_status()
    {
        var task = ItemConverter.Convert(SampleIssue(), ListType.Tasks).Should().BeOfType<TaskItem>().Subject;

        task.Done.Should().BeTrue();
        task.Priority.Should().Be(Priority.High);
        task.Tags.Should().Equal("v1", "ui", "urgent");

        var open = SampleIssue();
        open.Status = IssueStatus.InProgress;
        ((TaskItem)ItemConverter.Convert(open, ListType.Tasks)).Done.Should().BeFalse();
    }

    [Fact]
    public void Task_to_issue_maps_status_from_done_and_drops_task_only_fields()
    {
        var task = new TaskItem { Title = "t", Done = true, Priority = Priority.Low, Due = new DateOnly(2026, 10, 1), ParentId = 3, IsMilestone = true };

        var issue = ItemConverter.Convert(task, ListType.Issues).Should().BeOfType<Issue>().Subject;

        issue.Status.Should().Be(IssueStatus.Closed);
        issue.Priority.Should().Be(Priority.Low);
        issue.Labels.Should().BeEmpty();

        task.Done = false;
        ((Issue)ItemConverter.Convert(task, ListType.Issues)).Status.Should().Be(IssueStatus.Open);
    }

    [Fact]
    public void Task_to_task_keeps_fields_but_drops_parent()
    {
        var task = new TaskItem { Title = "t", Done = true, Priority = Priority.Critical, Due = new DateOnly(2026, 10, 1), ParentId = 3, IsMilestone = true };

        var copy = ItemConverter.Convert(task, ListType.Tasks).Should().BeOfType<TaskItem>().Subject;

        copy.Done.Should().BeTrue();
        copy.Priority.Should().Be(Priority.Critical);
        copy.Due.Should().Be(new DateOnly(2026, 10, 1));
        copy.IsMilestone.Should().BeTrue();
        copy.ParentId.Should().BeNull("milestone ids belong to the source list");
    }

    [Fact]
    public void Issue_to_issue_keeps_labels_separate_from_tags()
    {
        var copy = ItemConverter.Convert(SampleIssue(), ListType.Issues).Should().BeOfType<Issue>().Subject;

        copy.Status.Should().Be(IssueStatus.Resolved);
        copy.Labels.Should().Equal("ui", "urgent");
        copy.Tags.Should().Equal("v1", "ui");
    }

    [Fact]
    public void Note_to_task_uses_defaults()
    {
        var task = ItemConverter.Convert(new Note { Title = "n", Tags = ["a"] }, ListType.Tasks).Should().BeOfType<TaskItem>().Subject;

        task.Done.Should().BeFalse();
        task.Priority.Should().Be(Priority.Medium);
        task.Tags.Should().Equal("a");
    }
}
