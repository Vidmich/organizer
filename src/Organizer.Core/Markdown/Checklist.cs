using System.Text.RegularExpressions;

namespace Organizer.Core.Markdown;

/// <summary>One task list item (<c>- [ ] text</c>) of a Markdown body.</summary>
/// <param name="Line">Zero-based index of the line in the body (split on <c>\n</c>).</param>
/// <param name="Done">Whether the box is ticked (<c>[x]</c> or <c>[X]</c>).</param>
/// <param name="Text">The item's text as written, without the marker and the box.</param>
public sealed record ChecklistItem(int Line, bool Done, string Text);

/// <summary>
/// The GitHub-style task list items of a Markdown body (<c>- [ ] open</c>, <c>* [x] done</c>,
/// <c>1. [ ] numbered</c>, nested ones included), which the app shows as sub-tasks of a task.
/// Lines inside fenced code blocks are skipped.
/// </summary>
public static partial class Checklist
{
    public static IReadOnlyList<ChecklistItem> Parse(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var items = new List<ChecklistItem>();
        string[] lines = body.Split('\n');
        string? fence = null;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (FenceLine().Match(line) is { Success: true } f)
            {
                string marker = f.Groups[1].Value;
                if (fence is null)
                {
                    fence = marker;
                }
                else if (marker[0] == fence[0] && marker.Length >= fence.Length)
                {
                    fence = null;
                }

                continue;
            }

            if (fence is not null)
            {
                continue;
            }

            if (ItemLine().Match(line) is { Success: true } m)
            {
                items.Add(new ChecklistItem(i, m.Groups["box"].Value != " ", m.Groups["text"].Value.TrimEnd()));
            }
        }

        return items;
    }

    /// <summary>Returns <paramref name="body"/> with the box of the item on line <paramref name="line"/> set to <paramref name="done"/>; unchanged when that line is not an item.</summary>
    public static string SetDone(string body, int line, bool done)
    {
        ArgumentNullException.ThrowIfNull(body);
        string[] lines = body.Split('\n');
        if (line < 0 || line >= lines.Length || ItemLine().Match(lines[line]) is not { Success: true } m)
        {
            return body;
        }

        Group box = m.Groups["box"];
        if ((box.Value != " ") == done)
        {
            return body;
        }

        lines[line] = string.Concat(lines[line].AsSpan(0, box.Index), done ? "x" : " ", lines[line].AsSpan(box.Index + 1));
        return string.Join('\n', lines);
    }

    [GeneratedRegex(@"^\s{0,3}(`{3,}|~{3,})")]
    private static partial Regex FenceLine();

    [GeneratedRegex(@"^\s*(?:[-*+]|\d{1,9}[.)])\s+\[(?<box>[ xX])\]\s+(?<text>\S.*)$")]
    private static partial Regex ItemLine();
}
