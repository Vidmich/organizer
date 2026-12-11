using System.Text.RegularExpressions;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Protocol;
using Organizer.Mcp.Skills;
using Organizer.Mcp.Tools;

namespace Organizer.Mcp.Tests;

/// <summary>The built-in Agent Skills served over the MCP Skills extension.</summary>
public sealed partial class McpSkillsTests
{
    private static readonly string[] SkillNames =
        ["organizer-plan-milestone", "organizer-release-notes", "organizer-triage-issues", "organizer-work-on-items"];

    [Fact]
    public async Task The_built_in_skills_are_listed_with_their_descriptions()
    {
        await using var server = await McpTestHost.StartAsync();
        await using var client = await server.ConnectAsync();

        client.ServerCapabilities.SupportsSkills().Should().BeTrue();
        IList<Skill> skills = await client.ListSkillsAsync();

        skills.Select(s => s.Name).Should().BeEquivalentTo(SkillNames);
        foreach (Skill skill in skills)
        {
            skill.Uri.Should().Be($"skill://{skill.Name}/SKILL.md");
            skill.Description.Should().Contain("Use when", $"{skill.Name} says when an agent should load it");
            skill.Description!.Length.Should().BeLessThan(1024, "the Agent Skills format limits descriptions");
        }
    }

    [Fact]
    public async Task A_skill_loads_and_its_file_matches_the_published_digest()
    {
        await using var server = await McpTestHost.StartAsync();
        await using var client = await server.ConnectAsync();

        Skill skill = await client.GetSkillAsync("skill://organizer-work-on-items/SKILL.md");
        ReadResourceResult file = await client.ReadSkillResourceAsync(skill, skill.Uri); // verifies size and digest

        TextResourceContents text = file.Contents.Should().ContainSingle().Which.Should().BeOfType<TextResourceContents>().Subject;
        text.Text.Should().StartWith("---\nname: organizer-work-on-items\n").And.Contain("`set_issue_status`");
    }

    [Fact]
    public void The_skills_only_name_tools_that_exist()
    {
        OrganizerSkills.Packages.Should().HaveCount(SkillNames.Length);
        string folder = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Organizer.Mcp", "Skills");
        string[] files = Directory.GetFiles(folder, "SKILL.md", SearchOption.AllDirectories);
        files.Should().HaveCount(SkillNames.Length);
        int named = 0;
        foreach (string file in files)
        {
            foreach (Match tool in ToolName().Matches(File.ReadAllText(file)))
            {
                named++;
                McpToolCatalog.Contains(tool.Groups[1].Value).Should().BeTrue($"{Path.GetFileName(Path.GetDirectoryName(file))} names `{tool.Groups[1].Value}`");
            }
        }

        named.Should().BeGreaterThan(20, "the skills refer to the tools by name");
    }

    /// <summary>A tool name in backticks: `get_issue`, `set_issue_status`.</summary>
    [GeneratedRegex(@"`([a-z]+(?:_[a-z]+)+)`")]
    private static partial Regex ToolName();
}
