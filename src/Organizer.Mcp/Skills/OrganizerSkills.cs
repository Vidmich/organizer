using System.Reflection;
using ModelContextProtocol.Extensions.Skills;

namespace Organizer.Mcp.Skills;

/// <summary>
/// Organizer's built-in Agent Skills, served over the MCP Skills extension
/// (<c>io.modelcontextprotocol/skills</c>): short workflows that teach a connected agent how to
/// use the tools well (keeping items in sync while working on them, triage, milestone planning,
/// release notes). Each skill is a folder under <c>Skills/</c> with a <c>SKILL.md</c>, embedded in
/// this assembly and published at <c>skill://&lt;name&gt;/SKILL.md</c>; clients see only the names
/// and descriptions until they load one.
/// </summary>
public static class OrganizerSkills
{
    private const string Prefix = "Organizer.Mcp.Skills/";

    /// <summary>The built-in skills, read from the embedded files (the manifests' digests come from the same bytes).</summary>
    public static IReadOnlyList<McpServerSkillPackage> Packages => LazyPackages.Value;

    private static readonly Lazy<IReadOnlyList<McpServerSkillPackage>> LazyPackages = new(Load);

    private static IReadOnlyList<McpServerSkillPackage> Load()
    {
        Assembly assembly = typeof(OrganizerSkills).Assembly;
        var files = new SortedDictionary<string, List<McpServerSkillFile>>(StringComparer.Ordinal);
        foreach (string resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith(Prefix, StringComparison.Ordinal)))
        {
            string[] parts = resource[Prefix.Length..].Split('/', '\\');
            if (parts.Length < 2)
            {
                continue;
            }

            using Stream stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            string text = reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
            if (!files.TryGetValue(parts[0], out List<McpServerSkillFile>? skill))
            {
                files[parts[0]] = skill = [];
            }

            skill.Add(McpServerSkillFile.FromText(string.Join('/', parts[1..]), text, null!));
        }

        return files.Values.Select(skill => McpServerSkillPackage.Create(skill, new McpServerSkillPackageCreateOptions())).ToArray();
    }
}
