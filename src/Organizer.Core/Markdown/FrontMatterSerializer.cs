using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Organizer.Core.Markdown;

/// <summary>
/// Splits/joins Markdown files with a leading <c>---</c> YAML front-matter block.
/// Parsing uses YamlDotNet; writing uses a small deterministic emitter so output is stable
/// and human-friendly (<c>labels: [ui, urgent]</c> rather than block sequences).
/// </summary>
public static partial class FrontMatterSerializer
{
    private const string Delimiter = "---";

    /// <summary>Thrown when the front-matter block is not valid YAML.</summary>
    public sealed class FrontMatterFormatException(string message, int line, Exception? inner = null)
        : FormatException(message, inner)
    {
        /// <summary>1-based line number in the original file, when known.</summary>
        public int Line { get; } = line;
    }

    /// <summary>Parses file text. Text without a front-matter block becomes a body-only document.</summary>
    public static MarkdownDocument Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var doc = new MarkdownDocument
        {
            LineEnding = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n",
        };

        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (normalized.Length > 0 && normalized[0] == '\uFEFF')
        {
            normalized = normalized[1..];
        }

        if (!TrySplit(normalized, out string yaml, out string body, out int yamlStartLine))
        {
            doc.Body = normalized;
            return doc;
        }

        doc.HasFrontMatter = true;
        doc.Body = body;

        if (yaml.Trim().Length == 0)
        {
            return doc;
        }

        YamlNode? root = Load(yaml, yamlStartLine, doc);
        if (root is null)
        {
            return doc;
        }

        if (root is not YamlMappingNode map)
        {
            throw new FrontMatterFormatException(
                $"Invalid front matter at line {yamlStartLine}: expected a mapping of key: value pairs.", yamlStartLine);
        }

        foreach (var kv in map.Children)
        {
            doc.FrontMatter[KeyOf(kv.Key)] = ToClr(kv.Value);
        }

        return doc;
    }

    /// <summary>
    /// Loads the front-matter YAML. A hand-edited file often has a top-level value that is not
    /// valid as a plain scalar, most often a title containing <c>": "</c> (<c>title: Fix: crash</c>,
    /// which YAML reads as a nested mapping). When the YAML fails on such a <c>key: value</c> line,
    /// the value is taken as written - quoted as a string - and the YAML is loaded again, line by
    /// line, so the file is read instead of skipped; <see cref="Write"/> quotes it on the next save.
    /// The lines are listed in <see cref="MarkdownDocument.QuotedLines"/>. Anything else (or a
    /// value already quoted, a list, a block) still fails with the first error.
    /// </summary>
    private static YamlNode? Load(string yaml, int yamlStartLine, MarkdownDocument doc)
    {
        string[] lines = yaml.Split('\n');
        YamlException? first = null;
        while (true)
        {
            try
            {
                var stream = new YamlStream();
                stream.Load(new StringReader(first is null ? yaml : string.Join('\n', lines)));
                return stream.Documents.Count > 0 ? stream.Documents[0].RootNode : null;
            }
            catch (YamlException ex)
            {
                first ??= ex;
                int index = (int)ex.Start.Line - 1;
                if (!TryQuoteValue(lines, index))
                {
                    doc.QuotedLines.Clear();
                    int line = yamlStartLine + (int)first.Start.Line - 1;
                    throw new FrontMatterFormatException($"Invalid front matter at line {line}: {first.Message}", line, first);
                }

                doc.QuotedLines.Add(yamlStartLine + index);
            }
        }
    }

    /// <summary>Rewrites <c>key: value</c> at <paramref name="index"/> as <c>key: "value"</c>; false when the line is not a top-level key with a plain value.</summary>
    private static bool TryQuoteValue(string[] lines, int index)
    {
        if (index < 0 || index >= lines.Length)
        {
            return false;
        }

        Match m = PlainEntryRegex().Match(lines[index]);
        if (!m.Success || "\"'[{|>".Contains(m.Groups["value"].Value[0]))
        {
            return false;
        }

        string value = m.Groups["value"].Value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
        lines[index] = $"{m.Groups["key"].Value}: \"{value}\"";
        return true;
    }

    /// <summary>A top-level <c>key: value</c> line (no indentation, a value on the line).</summary>
    [GeneratedRegex(@"^(?<key>[A-Za-z_][\w.-]*):[ \t]+(?<value>\S.*?)[ \t]*$")]
    private static partial Regex PlainEntryRegex();

    /// <summary>
    /// Renders the document as file text using <see cref="MarkdownDocument.LineEnding"/>.
    /// A front-matter block is written when the document has one or has any keys.
    /// </summary>
    public static string Write(MarkdownDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);

        var sb = new StringBuilder();
        if (doc.HasFrontMatter || doc.FrontMatter.Count > 0)
        {
            sb.Append(Delimiter).Append('\n');
            foreach (var kv in doc.FrontMatter)
            {
                YamlWriter.WriteEntry(sb, kv.Key, kv.Value, indent: 0);
            }

            sb.Append(Delimiter).Append('\n');
            if (doc.Body.Length > 0)
            {
                sb.Append('\n');
            }
        }

        string body = doc.Body.Replace("\r\n", "\n", StringComparison.Ordinal);
        sb.Append(body);
        if (body.Length > 0 && body[^1] != '\n')
        {
            sb.Append('\n');
        }

        string result = sb.ToString();
        return doc.LineEnding == "\n" ? result : result.Replace("\n", doc.LineEnding, StringComparison.Ordinal);
    }

    /// <summary>Returns the text of the first <c># Heading</c> line in a body, or null.</summary>
    public static string? FirstHeading(string body)
    {
        foreach (string line in body.Split('\n'))
        {
            var m = HeadingRegex().Match(line);
            if (m.Success)
            {
                return m.Groups[1].Value.Trim();
            }
        }

        return null;
    }

    private static bool TrySplit(string text, out string yaml, out string body, out int yamlStartLine)
    {
        yaml = "";
        body = text;
        yamlStartLine = 2;

        // Opening delimiter must be the very first line.
        if (!(text.StartsWith(Delimiter + "\n", StringComparison.Ordinal) || text == Delimiter))
        {
            return false;
        }

        int pos = Delimiter.Length + 1;
        if (pos > text.Length)
        {
            // File is just "---": empty front matter, no body.
            yaml = "";
            body = "";
            return true;
        }

        while (pos <= text.Length)
        {
            int eol = text.IndexOf('\n', pos);
            string line = eol < 0 ? text[pos..] : text[pos..eol];
            if (line == Delimiter || line == "...")
            {
                yaml = text[(Delimiter.Length + 1)..pos];
                if (eol < 0)
                {
                    body = "";
                }
                else
                {
                    body = text[(eol + 1)..];
                    // Drop the single blank separator line; Write() re-adds it.
                    if (body.StartsWith('\n'))
                    {
                        body = body[1..];
                    }
                }

                return true;
            }

            if (eol < 0)
            {
                break;
            }

            pos = eol + 1;
        }

        // Opened but never closed: treat as plain body so nothing is lost.
        return false;
    }

    private static string KeyOf(YamlNode key) =>
        key is YamlScalarNode s ? s.Value ?? "" : key.ToString() ?? "";

    /// <summary>
    /// Converts a YAML node to CLR: quoted scalars stay strings; plain scalars become
    /// null / bool / int / long / double when they look like one, otherwise string.
    /// Dates and timestamps stay strings (the mapper interprets them).
    /// </summary>
    private static object? ToClr(YamlNode node)
    {
        switch (node)
        {
            case YamlScalarNode scalar:
                return ScalarToClr(scalar);

            case YamlSequenceNode seq:
                return seq.Children.Select(ToClr).ToList();

            case YamlMappingNode map:
                var result = new OrderedDictionary<string, object?>(StringComparer.Ordinal);
                foreach (var kv in map.Children)
                {
                    result[KeyOf(kv.Key)] = ToClr(kv.Value);
                }

                return result;

            default:
                return node.ToString();
        }
    }

    private static object? ScalarToClr(YamlScalarNode scalar)
    {
        string value = scalar.Value ?? "";
        if (scalar.Style != ScalarStyle.Plain)
        {
            return value;
        }

        if (value.Length == 0 || value == "~" || value.Equals("null", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (value.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (value.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (IntegerLike().IsMatch(value))
        {
            if (int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int i))
            {
                return i;
            }

            if (long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l))
            {
                return l;
            }

            return value;
        }

        if (FloatLike().IsMatch(value)
            && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
        {
            return d;
        }

        return value;
    }

    // Digits only; leading zeros (0012) are kept as strings so nothing is silently rewritten.
    [GeneratedRegex(@"^[-+]?(0|[1-9]\d*)$")]
    private static partial Regex IntegerLike();

    [GeneratedRegex(@"^[-+]?((\d+\.\d*|\.\d+)([eE][-+]?\d+)?|\d+[eE][-+]?\d+)$")]
    private static partial Regex FloatLike();

    [GeneratedRegex(@"^#\s+(.+?)\s*#*\s*$")]
    private static partial Regex HeadingRegex();

    /// <summary>Minimal YAML emitter for the value shapes used in front matter.</summary>
    internal static partial class YamlWriter
    {
        private static readonly HashSet<string> AmbiguousPlain = new(StringComparer.OrdinalIgnoreCase)
        {
            "true", "false", "null", "~", "yes", "no", "on", "off",
            ".inf", "-.inf", "+.inf", ".nan",
        };

        public static void WriteEntry(StringBuilder sb, string key, object? value, int indent)
        {
            string pad = new(' ', indent);
            sb.Append(pad).Append(FormatScalar(key)).Append(':');

            switch (value)
            {
                case null:
                    sb.Append(" null\n");
                    break;

                case string s:
                    sb.Append(' ').Append(FormatScalar(s)).Append('\n');
                    break;

                case IDictionary<string, object?> map:
                    if (map.Count == 0)
                    {
                        sb.Append(" {}\n");
                        break;
                    }

                    sb.Append('\n');
                    foreach (var kv in map)
                    {
                        WriteEntry(sb, kv.Key, kv.Value, indent + 2);
                    }

                    break;

                case System.Collections.IEnumerable seq:
                    WriteSequence(sb, seq, indent);
                    break;

                default:
                    sb.Append(' ').Append(FormatScalar(value)).Append('\n');
                    break;
            }
        }

        private static void WriteSequence(StringBuilder sb, System.Collections.IEnumerable seq, int indent)
        {
            var items = seq.Cast<object?>().ToList();
            bool allScalars = items.All(i => i is not System.Collections.IEnumerable || i is string);

            if (allScalars)
            {
                sb.Append(" [");
                for (int i = 0; i < items.Count; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(", ");
                    }

                    sb.Append(items[i] is null ? "null" : FormatScalar(items[i]!, inFlow: true));
                }

                sb.Append("]\n");
                return;
            }

            sb.Append('\n');
            int itemIndent = indent + 2;
            string pad = new(' ', itemIndent);
            foreach (object? item in items)
            {
                switch (item)
                {
                    case IDictionary<string, object?> map:
                        bool first = true;
                        foreach (var kv in map)
                        {
                            if (first)
                            {
                                var inner = new StringBuilder();
                                WriteEntry(inner, kv.Key, kv.Value, itemIndent + 2);
                                sb.Append(pad).Append("- ").Append(inner.ToString().TrimStart(' '));
                                first = false;
                            }
                            else
                            {
                                WriteEntry(sb, kv.Key, kv.Value, itemIndent + 2);
                            }
                        }

                        if (first)
                        {
                            sb.Append(pad).Append("- {}\n");
                        }

                        break;

                    case System.Collections.IEnumerable nested when item is not string:
                        var tmp = new StringBuilder();
                        WriteSequence(tmp, nested, itemIndent);
                        sb.Append(pad).Append('-').Append(tmp);
                        break;

                    default:
                        sb.Append(pad).Append("- ").Append(item is null ? "null" : FormatScalar(item)).Append('\n');
                        break;
                }
            }
        }

        public static string FormatScalar(object value, bool inFlow = false) => value switch
        {
            string s => FormatString(s, inFlow),
            bool b => b ? "true" : "false",
            int or long or short or byte or uint or ulong or ushort or sbyte =>
                Convert.ToString(value, CultureInfo.InvariantCulture)!,
            double d => FormatDouble(d),
            float f => FormatDouble(f),
            decimal m => m.ToString(CultureInfo.InvariantCulture),
            DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTimeOffset dto => FormatDateTime(dto),
            DateTime dt => FormatDateTime(new DateTimeOffset(dt)),
            Enum e => Model.EnumNames.ToName(e.GetType(), e),
            _ => FormatString(value.ToString() ?? "", inFlow),
        };

        private static string FormatDouble(double d)
        {
            if (double.IsNaN(d))
            {
                return ".nan";
            }

            if (double.IsInfinity(d))
            {
                return d > 0 ? ".inf" : "-.inf";
            }

            string s = d.ToString("R", CultureInfo.InvariantCulture);
            return s.IndexOfAny(['.', 'e', 'E']) >= 0 ? s : s + ".0";
        }

        public static string FormatDateTime(DateTimeOffset value) =>
            value.Millisecond == 0 && value.Ticks % TimeSpan.TicksPerSecond == 0
                ? value.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture)
                : value.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture);

        private static string FormatString(string s, bool inFlow)
        {
            if (IsPlainSafe(s, inFlow))
            {
                return s;
            }

            var sb = new StringBuilder(s.Length + 2).Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (char.IsControl(c))
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }

                        break;
                }
            }

            return sb.Append('"').ToString();
        }

        private static bool IsPlainSafe(string s, bool inFlow)
        {
            if (s.Length == 0 || AmbiguousPlain.Contains(s) || NumberLike().IsMatch(s))
            {
                return false;
            }

            if (char.IsWhiteSpace(s[0]) || char.IsWhiteSpace(s[^1]))
            {
                return false;
            }

            if ("-?:,[]{}#&*!|>'\"%@`".Contains(s[0]))
            {
                return false;
            }

            if (s.StartsWith("---", StringComparison.Ordinal) || s.EndsWith(':'))
            {
                return false;
            }

            if (s.Contains(": ", StringComparison.Ordinal) || s.Contains(" #", StringComparison.Ordinal))
            {
                return false;
            }

            if (inFlow && s.IndexOfAny([',', '[', ']', '{', '}']) >= 0)
            {
                return false;
            }

            foreach (char c in s)
            {
                if (char.IsControl(c))
                {
                    return false;
                }
            }

            return true;
        }

        [GeneratedRegex(@"^[-+]?(0x[0-9a-fA-F_]+|0o[0-7_]+|(\d[\d_]*)?\.?\d[\d_]*([eE][-+]?\d+)?)$")]
        private static partial Regex NumberLike();
    }
}
