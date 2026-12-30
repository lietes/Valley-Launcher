using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace ValleyLauncher.Core.Nexus;

public abstract record BbcInline;

public sealed record BbcText(string Text) : BbcInline;

public sealed record BbcBold(IReadOnlyList<BbcInline> Children) : BbcInline;

public sealed record BbcItalic(IReadOnlyList<BbcInline> Children) : BbcInline;

public sealed record BbcUnderline(IReadOnlyList<BbcInline> Children) : BbcInline;

public sealed record BbcStrike(IReadOnlyList<BbcInline> Children) : BbcInline;

public sealed record BbcLink(string Url, IReadOnlyList<BbcInline> Children) : BbcInline;

public sealed record BbcInlineImage(string Url, string? Alt) : BbcInline;

public sealed record BbcLineBreak : BbcInline;

public abstract record BbcBlock;

public sealed record BbcParagraph(IReadOnlyList<BbcInline> Inlines) : BbcBlock;

public sealed record BbcListBlock(bool Ordered, IReadOnlyList<IReadOnlyList<BbcBlock>> Items) : BbcBlock;

public sealed record BbcQuoteBlock(IReadOnlyList<BbcBlock> Blocks) : BbcBlock;

public sealed record BbcSpoilerBlock(string Title, IReadOnlyList<BbcBlock> Blocks) : BbcBlock;

public sealed record BbcCodeBlock(string Text) : BbcBlock;

public sealed record BbcImageBlock(string Url, string? Alt) : BbcBlock;

/// <summary>
/// Converts Nexus mod descriptions (BBCode with stray HTML line breaks) into a small,
/// renderable tree. Unknown tags are dropped; HTML is never interpreted; only http(s)
/// image and link targets survive. Never throws on malformed input.
/// </summary>
public static partial class BbCodeParser
{
    public const int MaxInputLength = 80_000;
    private const int MaxDepth = 8;

    public static IReadOnlyList<BbcBlock> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var normalized = Normalize(text);
        if (normalized.Length > MaxInputLength)
        {
            normalized = normalized[..MaxInputLength] + "\n…（内容过长，已截断）";
        }

        var parser = new Parser(normalized, 0);
        var blocks = parser.ParseBlocks();
        if (parser.Truncated)
        {
            blocks.Add(new BbcParagraph([new BbcText("…（内容过长，已截断）")]));
        }

        return blocks;
    }

    public static bool IsSafeUrl(string? url, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    /// <summary>
    /// Cleans Nexus file-level descriptions for plain-text display: converts HTML line breaks
    /// (&lt;br /&gt;) to newlines, decodes basic HTML entities, and collapses excess blank lines.
    /// </summary>
    public static string CleanInlineDescription(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var value = text.Replace("\r\n", "\n").Replace('\r', '\n');
        value = LineBreakTag().Replace(value, "\n");
        value = WebUtility.HtmlDecode(value).Replace('\u00A0', ' ');
        value = ExcessBlankLines().Replace(value, "\n\n");
        return value.Trim();
    }

    private static string Normalize(string text)
    {
        var value = text.Replace("\r\n", "\n").Replace('\r', '\n');
        value = LineBreakTag().Replace(value, "\n");
        value = ParagraphCloseTag().Replace(value, "\n\n");
        value = ParagraphOpenTag().Replace(value, string.Empty);
        value = HtmlTag().Replace(value, string.Empty);
        return value;
    }

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreakTag();

    [GeneratedRegex(@"</p\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex ParagraphCloseTag();

    [GeneratedRegex(@"<p(?:\s[^<>]{0,100})?>", RegexOptions.IgnoreCase)]
    private static partial Regex ParagraphOpenTag();

    [GeneratedRegex(@"<[^<>\n]{1,200}>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ExcessBlankLines();

    private readonly record struct Tag(string Name, string? Value, bool Closing, int End);

    private sealed class Parser(string text, int depth)
    {
        private readonly string _text = text;
        private readonly int _depth = depth;
        private int _pos;
        private int _inlineCount;

        public bool Truncated { get; private set; }

        public List<BbcBlock> ParseBlocks()
        {
            var blocks = new List<BbcBlock>();
            var paragraph = new StringBuilder();

            while (_pos < _text.Length)
            {
                if (blocks.Count > 400)
                {
                    Truncated = true;
                    break;
                }

                var current = _text[_pos];
                if (current == '[' && TryReadTag(_text, _pos, out var tag))
                {
                    if (IsBlockTag(tag.Name))
                    {
                        FlushParagraph(blocks, paragraph);
                        HandleBlock(tag, blocks);
                        continue;
                    }

                    paragraph.Append(_text, _pos, tag.End - _pos);
                    _pos = tag.End;
                    continue;
                }

                if (current == '\n')
                {
                    if (_pos + 1 < _text.Length && _text[_pos + 1] == '\n')
                    {
                        FlushParagraph(blocks, paragraph);
                        _pos++;
                        while (_pos < _text.Length && _text[_pos] == '\n')
                        {
                            _pos++;
                        }

                        continue;
                    }

                    paragraph.Append('\n');
                    _pos++;
                    continue;
                }

                paragraph.Append(current);
                _pos++;
            }

            FlushParagraph(blocks, paragraph);
            return blocks;
        }

        private void HandleBlock(Tag tag, List<BbcBlock> blocks)
        {
            _pos = tag.End;
            if (tag.Closing)
            {
                // A closing tag whose opening tag was malformed (for example "[img width=…]").
                // Skip only the tag itself; never consume the rest of the description.
                return;
            }

            var name = tag.Name;

            if (name is "hr")
            {
                return;
            }

            var inner = ReadUntilClose(name, out var after);
            _pos = after;

            if (_depth >= MaxDepth)
            {
                blocks.Add(new BbcParagraph(ParseInlines(inner, _depth + 1)));
                return;
            }

            switch (name)
            {
                case "list":
                    blocks.Add(ParseList(inner, tag.Value, _depth + 1));
                    break;
                case "quote":
                    blocks.Add(new BbcQuoteBlock(ParseFragment(inner, _depth + 1)));
                    break;
                case "spoiler":
                    blocks.Add(new BbcSpoilerBlock(ResolveSpoilerTitle(tag.Value), ParseFragment(inner, _depth + 1)));
                    break;
                case "code":
                    blocks.Add(new BbcCodeBlock(inner.Trim()));
                    break;
                case "img":
                    AddImage(blocks, inner, null);
                    break;
                case "center":
                case "left":
                case "right":
                    blocks.AddRange(ParseFragment(inner, _depth + 1));
                    break;
                default:
                    blocks.Add(new BbcParagraph(ParseInlines(inner, _depth + 1)));
                    break;
            }
        }

        private static readonly string[] BlockTags =
        [
            "list", "quote", "spoiler", "code", "img", "center", "left", "right", "hr"
        ];

        private static bool IsBlockTag(string name) =>
            Array.Exists(BlockTags, value => string.Equals(value, name, StringComparison.OrdinalIgnoreCase));

        private List<BbcBlock> ParseFragment(string content, int fragmentDepth)
        {
            if (string.IsNullOrWhiteSpace(content))
            {
                return [];
            }

            var parser = new Parser(content, fragmentDepth);
            var result = parser.ParseBlocks();
            if (parser.Truncated)
            {
                Truncated = true;
            }

            return result;
        }

        private BbcListBlock ParseList(string content, string? kind, int listDepth)
        {
            var ordered = string.Equals(kind?.Trim(), "1", StringComparison.Ordinal);
            var rawItems = new List<string>();
            var current = new StringBuilder();
            var nested = 0;
            var index = 0;

            while (index < content.Length)
            {
                if (content[index] == '[' && TryReadTag(content, index, out var tag))
                {
                    if (string.Equals(tag.Name, "list", StringComparison.OrdinalIgnoreCase))
                    {
                        nested += tag.Closing ? -1 : 1;
                    }

                    if (!tag.Closing && tag.Name == "*" && nested <= 0)
                    {
                        rawItems.Add(current.ToString());
                        current.Clear();
                        index = tag.End;
                        continue;
                    }

                    current.Append(content, index, tag.End - index);
                    index = tag.End;
                    continue;
                }

                current.Append(content[index]);
                index++;
            }

            rawItems.Add(current.ToString());

            var items = rawItems
                .Select(item => (IReadOnlyList<BbcBlock>)ParseFragment(item.Trim(), Math.Min(listDepth + 1, MaxDepth)))
                .Where(item => item.Count > 0)
                .ToList();

            return new BbcListBlock(ordered, items);
        }

        private void AddImage(List<BbcBlock> blocks, string rawUrl, string? alt)
        {
            var url = rawUrl.Trim();
            if (IsSafeUrl(url, out _))
            {
                blocks.Add(new BbcImageBlock(url, string.IsNullOrWhiteSpace(alt) ? GuessAlt(url) : alt));
            }
            else if (!string.IsNullOrWhiteSpace(url))
            {
                blocks.Add(new BbcParagraph([new BbcText(url)]));
            }
        }

        private void FlushParagraph(List<BbcBlock> blocks, StringBuilder buffer)
        {
            if (buffer.Length == 0)
            {
                return;
            }

            var raw = buffer.ToString().Trim();
            buffer.Clear();
            if (raw.Length == 0)
            {
                return;
            }

            var inlines = ParseInlines(raw, _depth + 1);
            if (inlines.Count > 0)
            {
                blocks.Add(new BbcParagraph(inlines));
            }
        }

        private List<BbcInline> ParseInlines(string source, int inlineDepth, bool insideLink = false)
        {
            var result = new List<BbcInline>();
            var buffer = new StringBuilder();
            var index = 0;

            while (index < source.Length)
            {
                if (result.Count > 1500 || _inlineCount > 4000)
                {
                    Truncated = true;
                    break;
                }

                var current = source[index];
                if (current == '[' && TryReadTag(source, index, out var tag))
                {
                    if (inlineDepth >= MaxDepth || tag.Closing)
                    {
                        index = tag.End;
                        continue;
                    }

                    var name = tag.Name.ToLowerInvariant();

                    switch (name)
                    {
                        case "b":
                        case "i":
                        case "u":
                        case "s":
                        {
                            var inner = ReadInlineUntil(source, tag.End, name, out var after);
                            var children = ParseInlines(inner, inlineDepth + 1, insideLink);
                            FlushInlineText(result, buffer);
                            result.Add(name switch
                            {
                                "b" => new BbcBold(children),
                                "i" => new BbcItalic(children),
                                "u" => new BbcUnderline(children),
                                _ => new BbcStrike(children)
                            });
                            index = after;
                            continue;
                        }

                        case "url":
                        {
                            var inner = ReadInlineUntil(source, tag.End, "url", out var after);
                            var target = string.IsNullOrWhiteSpace(tag.Value) ? inner.Trim() : tag.Value!.Trim();
                            var children = ParseInlines(inner, inlineDepth + 1, insideLink: true);
                            FlushInlineText(result, buffer);
                            if (!insideLink && IsSafeUrl(target, out _))
                            {
                                result.Add(new BbcLink(target, children));
                            }
                            else
                            {
                                result.AddRange(children);
                            }

                            index = after;
                            continue;
                        }

                        case "img":
                        {
                            var inner = ReadInlineUntil(source, tag.End, "img", out var after);
                            FlushInlineText(result, buffer);
                            var url = inner.Trim();
                            if (IsSafeUrl(url, out _))
                            {
                                result.Add(new BbcInlineImage(url, GuessAlt(url)));
                            }
                            else if (url.Length > 0)
                            {
                                result.Add(new BbcText(url));
                            }

                            index = after;
                            continue;
                        }

                        case "color":
                        case "size":
                        case "font":
                        case "center":
                        case "left":
                        case "right":
                        case "spoiler":
                        case "email":
                        {
                            var inner = ReadInlineUntil(source, tag.End, name, out var after);
                            FlushInlineText(result, buffer);
                            result.AddRange(ParseInlines(inner, inlineDepth + 1, insideLink));
                            index = after;
                            continue;
                        }

                        case "*":
                        case "/*":
                        case "tr":
                        case "td":
                            index = tag.End;
                            continue;

                        default:
                            // Unknown or unsupported tag: drop the tag, keep its content.
                            index = tag.End;
                            continue;
                    }
                }

                if (current == '\n')
                {
                    FlushInlineText(result, buffer);
                    if (result.Count == 0 || result[^1] is not BbcLineBreak)
                    {
                        result.Add(new BbcLineBreak());
                    }

                    index++;
                    continue;
                }

                buffer.Append(current);
                index++;
            }

            FlushInlineText(result, buffer);
            return result;
        }

        private void FlushInlineText(List<BbcInline> result, StringBuilder buffer)
        {
            if (buffer.Length == 0)
            {
                return;
            }

            var raw = WebUtility.HtmlDecode(buffer.ToString());
            buffer.Clear();
            if (raw.Length == 0)
            {
                return;
            }

            _inlineCount++;
            if (result.Count > 0 && result[^1] is BbcText previous)
            {
                result[^1] = previous with { Text = previous.Text + raw };
            }
            else
            {
                result.Add(new BbcText(raw));
            }
        }

        private string ReadUntilClose(string name, out int after)
        {
            var start = _pos;
            var level = 1;
            var index = _pos;

            while (index < _text.Length)
            {
                if (_text[index] == '[' && TryReadTag(_text, index, out var tag)
                    && string.Equals(tag.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    level += tag.Closing ? -1 : 1;
                    if (level == 0)
                    {
                        after = tag.End;
                        return _text[start..index];
                    }

                    index = tag.End;
                    continue;
                }

                index++;
            }

            after = _text.Length;
            return _text[start..];
        }

        private static string ReadInlineUntil(string source, int start, string name, out int after)
        {
            var level = 1;
            var index = start;
            while (index < source.Length)
            {
                if (source[index] == '[' && TryReadTag(source, index, out var tag)
                    && string.Equals(tag.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    level += tag.Closing ? -1 : 1;
                    if (level == 0)
                    {
                        after = tag.End;
                        return source[start..index];
                    }

                    index = tag.End;
                    continue;
                }

                index++;
            }

            after = source.Length;
            return source[start..];
        }

        private static string ResolveSpoilerTitle(string? value)
        {
            var title = value?.Trim().Trim('"', '\'');
            return string.IsNullOrWhiteSpace(title) ? "剧透内容" : title;
        }

        private static string GuessAlt(string url)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Segments.Length > 0)
            {
                var name = Uri.UnescapeDataString(uri.Segments[^1]).Trim('/');
                if (name.Length > 0)
                {
                    return name;
                }
            }

            return "图片";
        }
    }

    private static bool TryReadTag(string source, int start, out Tag tag)
    {
        tag = default;
        if (start >= source.Length || source[start] != '[')
        {
            return false;
        }

        var closing = start + 1 < source.Length && source[start + 1] == '/';
        var index = start + (closing ? 2 : 1);
        var nameStart = index;

        while (index < source.Length && IsTagNameChar(source[index], index == nameStart))
        {
            index++;
        }

        if (index == nameStart)
        {
            return false;
        }

        var name = source[nameStart..index].ToLowerInvariant();
        string? value = null;

        if (!closing && index < source.Length && source[index] == '=')
        {
            index++;
            var valueStart = index;
            while (index < source.Length && source[index] != ']')
            {
                if (source[index] == '\n' || index - valueStart > 300)
                {
                    return false;
                }

                index++;
            }

            value = source[valueStart..index].Trim().Trim('"', '\'');
        }
        else if (!closing && index < source.Length && char.IsWhiteSpace(source[index]))
        {
            // Nexus writes parameterised tags with a space, e.g. "[img width=20,height=20]".
            // The parameters are ignored, but the tag itself must still be recognised so its
            // content and closing tag are handled instead of leaking into the text.
            var probe = index;
            while (probe < source.Length && source[probe] != ']' && source[probe] != '\n' && probe - index < 200)
            {
                probe++;
            }

            if (probe >= source.Length || source[probe] != ']')
            {
                return false;
            }

            index = probe;
        }

        if (index >= source.Length || source[index] != ']')
        {
            return false;
        }

        tag = new Tag(name, value, closing, index + 1);
        return true;
    }

    private static bool IsTagNameChar(char ch, bool first) =>
        first ? char.IsLetter(ch) || ch == '*' : char.IsLetterOrDigit(ch) || ch is '_' or '*';
}
