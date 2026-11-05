using Organizer.Core.Model;

namespace Organizer.Presentation.Tests;

public sealed class ItemTextsTests
{
    [Fact]
    public void The_number_is_shown_beside_a_title_but_not_twice()
    {
        var titled = new Issue { Id = 45, Title = "Show ids" };
        var untitled = new TaskItem { Id = 7, Title = "" };

        ItemTexts.Number(titled).Should().Be("#45");
        ItemTexts.Name(titled).Should().Be("Show ids");
        ItemTexts.NumberBesideName(titled).Should().Be("#45");

        ItemTexts.Name(untitled).Should().Be("#7");
        ItemTexts.NumberBesideName(untitled).Should().BeEmpty("the name already is the number");
    }

    [Fact]
    public void The_number_tooltip_names_the_kind_of_item()
    {
        ItemTexts.NumberTooltip(new Issue { Id = 45 }).Should()
            .Be("Issue number 45, given by Organizer: it cannot be changed. AI assistants refer to the issue by it.");
        ItemTexts.NumberTooltip(new TaskItem { Id = 3, IsMilestone = true }).Should().StartWith("Milestone number 3,");
        ItemTexts.NumberTooltip(new Note { Id = 9 }).Should().EndWith("refer to the note by it.");
    }
}
