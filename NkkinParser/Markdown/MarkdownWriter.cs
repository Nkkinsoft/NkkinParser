using System.Text;

namespace NkkinParser.Markdown;

// Builds Markdown text. Line breaks are requested, not written: they are merged and written only
// when more content follows, with the prefixes of the open block quotes and list items in front of
// every new line. Inline marks (emphasis, links, headings) open lazily at the first content inside
// them, so an empty <b></b> writes nothing.
internal sealed class MarkdownWriter(MarkdownOptions options, bool cell)
{
    private sealed class Container(string prefix, string? marker)
    {
        public readonly string Prefix = prefix;    // in front of every later line
        public string? Marker = marker;            // in front of the first line (a list marker)
        public bool Started;                       // has been written on a line yet
    }

    private sealed class Mark(string open, string close, bool heading = false)
    {
        public string Open = open;
        public string Close = close;
        public readonly bool Heading = heading;  // written before the other marks, at the start of the line
        public bool Emitted;
    }

    private readonly StringBuilder _sb = new();
    private readonly List<Container> _containers = new();
    private readonly List<Mark> _marks = new();
    private int _pendingLines;     // newlines requested since the last content (max 2)
    private int _pendingBreaks;    // <br> since the last content
    private bool _pendingSpace;
    private bool _pendingCellBreak;
    private bool _needPrefix = true;
    private bool _lineStart = true; // only the prefix on this line so far
    private int _singleLine;        // > 0 inside a heading or a link's text: no line breaks
    private int _headingMarks;
    private string? _lastClose;     // the closing delimiter written last, and where it ended
    private int _lastCloseAt = -1;

    public bool IsCell => cell;

    public bool IsSingleLine => _singleLine > 0;

    public int Length => _sb.Length;

    public bool TopMarkEmitted => _marks.Count > 0 && _marks[^1].Emitted;

    private bool HasContent => _sb.Length > 0;

    public void BlockBreak(int lines)
    {
        if (!HasContent) return;
        if (_singleLine > 0)
        {
            _pendingSpace = true;
            return;
        }
        if (cell)
        {
            _pendingCellBreak = true;
            _pendingSpace = false;
            return;
        }
        // Emphasis cannot span blocks: close what is open and reopen it at the next content.
        for (int i = _marks.Count - 1; i >= 0; i--)
        {
            if (!_marks[i].Emitted) continue;
            _sb.Append(_marks[i].Close);
            _marks[i].Emitted = false;
        }
        _pendingSpace = false;
        _pendingBreaks = 0;
        if (lines > _pendingLines) _pendingLines = lines;
    }

    public void LineBreak()
    {
        if (!HasContent) return;
        if (_singleLine > 0) _pendingSpace = true;
        else if (cell) _pendingCellBreak = true;
        else if (++_pendingBreaks >= 2)
        {
            BlockBreak(2); // two <br> in a row read as a paragraph break
        }
        else _pendingSpace = false;
    }

    public void CellSeparator() => _pendingSpace = true;

    public void PushContainer(string prefix, string? marker)
    {
        if (!cell) _containers.Add(new Container(prefix, marker));
    }

    public void PopContainer()
    {
        if (!cell && _containers.Count > 0) _containers.RemoveAt(_containers.Count - 1);
    }

    public void OpenMark(string open, string close)
    {
        // The same emphasis inside itself (<b><strong>) would read as a different delimiter run.
        // A link inside a link (which only foster parenting can build) keeps just its text.
        foreach (var mark in _marks)
        {
            if (mark.Open == open)
            {
                _marks.Add(new Mark(string.Empty, string.Empty));
                return;
            }
        }
        _marks.Add(new Mark(open, close));
    }

    public void CloseMark()
    {
        if (_marks.Count == 0) return;
        var mark = _marks[^1];
        _marks.RemoveAt(_marks.Count - 1);
        if (mark.Emitted && mark.Close.Length > 0)
        {
            _sb.Append(mark.Close);
            _lastClose = mark.Close;
            _lastCloseAt = _sb.Length;
        }
    }

    public void BeginSingleLine() => _singleLine++;

    public void EndSingleLine()
    {
        if (_singleLine > 0) _singleLine--;
    }

    public void BeginHeading(int level)
    {
        // Inside a link or another heading there is no line to start, so the heading is plain text.
        bool inline = _singleLine > 0;
        _singleLine++;
        if (cell || inline)
        {
            _marks.Add(new Mark(string.Empty, string.Empty));
            return;
        }
        _marks.Add(new Mark(new string('#', level) + " ", string.Empty, heading: true));
        _headingMarks++;
    }

    public void EndHeading()
    {
        EndSingleLine();
        if (_marks.Count > 0 && _marks[^1].Heading) _headingMarks--;
        CloseMark();
    }

    public void ThematicBreak()
    {
        if (cell || _singleLine > 0) return;
        BlockBreak(2);
        WriteRaw("---");
        BlockBreak(2);
    }

    public void TaskMarker(bool isChecked)
    {
        WriteRaw(isChecked ? "[x]" : "[ ]");
        _pendingSpace = true;
    }

    public void WriteText(string data)
    {
        var span = data.AsSpan();
        int i = 0;
        while (i < span.Length)
        {
            int skip = span.Slice(i).IndexOfAnyExcept(MarkdownText.HtmlWhitespace);
            if (skip < 0)
            {
                _pendingSpace = true;
                return;
            }
            if (skip > 0)
            {
                _pendingSpace = true;
                i += skip;
            }
            int len = span.Slice(i).IndexOfAny(MarkdownText.HtmlWhitespace);
            if (len < 0) len = span.Length - i;
            Flush();
            AppendWord(span.Slice(i, len));
            i += len;
        }
    }

    public void WriteRaw(string text)
    {
        if (text.Length == 0) return;
        Flush();
        _sb.Append(text);
        _lineStart = false;
    }

    public void CodeSpan(string code)
    {
        string text = MarkdownText.Collapse(code);
        if (text.Length == 0) return;
        if (cell) text = text.Replace("|", "\\|");
        int fence = LongestRun(text, '`') + 1;
        var ticks = new string('`', fence);
        bool pad = text[0] == '`' || text[^1] is '`' or '\\' || (text[0] == ' ' && text[^1] == ' ');
        Flush();
        // Right after a backtick the fence would join it into a longer run.
        if (_sb.Length > 0 && _sb[^1] == '`') _sb.Append(' ');
        WriteRaw(pad ? ticks + " " + text + " " + ticks : ticks + text + ticks);
    }

    public void CodeBlock(string code, string language)
    {
        if (cell || _singleLine > 0)
        {
            CodeSpan(code);
            return;
        }
        code = code.Replace("\r\n", "\n").Replace('\r', '\n');
        if (code.EndsWith('\n')) code = code.Substring(0, code.Length - 1);
        if (code.Length == 0 && language.Length == 0) return;

        int fence = Math.Max(3, LongestRun(code, '`') + 1);
        var ticks = new string('`', fence);
        BlockBreak(2);
        // Marks cannot cross a code block; BlockBreak closed them, and they reopen after it.
        Flush(openMarks: false);
        _sb.Append(ticks).Append(language);
        foreach (var range in code.AsSpan().Split('\n'))
        {
            NewLine();
            _sb.Append(code.AsSpan(range));
        }
        NewLine();
        _sb.Append(ticks);
        _lineStart = false;
        BlockBreak(2);
    }

    public void TableLine(string line)
    {
        if (cell) return;
        if (_pendingLines == 0 && HasContent) _pendingLines = 1;
        Flush(openMarks: false);
        _sb.Append(line);
        _lineStart = false;
        _pendingLines = 1;
    }

    public override string ToString()
    {
        TrimTrailing();
        return _sb.ToString();
    }

    // Writes the requested breaks, the line prefix and any marks waiting for content.
    private void Flush(bool openMarks = true)
    {
        if (_pendingLines > 0)
        {
            WriteNewLines(_pendingLines);
        }
        else if (_pendingBreaks == 1)
        {
            _sb.Append(options.LineBreak == MarkdownLineBreak.TwoSpaces ? "  " : "\\");
            _sb.Append('\n');
            _needPrefix = true;
        }
        else if (_pendingCellBreak)
        {
            _sb.Append("<br>");
            _lineStart = false;
        }
        else if (_pendingSpace && !_needPrefix && !_lineStart)
        {
            _sb.Append(' ');
        }
        _pendingLines = 0;
        _pendingBreaks = 0;
        _pendingSpace = false;
        _pendingCellBreak = false;

        if (_needPrefix)
        {
            foreach (var container in _containers)
            {
                if (container.Marker is { } marker)
                {
                    _sb.Append(marker);
                    container.Marker = null;
                }
                else _sb.Append(container.Prefix);
                container.Started = true;
            }
            _needPrefix = false;
            _lineStart = true;
        }

        if (!openMarks) return;
        // A heading's "## " must start the line, even when the heading sits inside <b> or <del>.
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (var mark in _marks)
            {
                if (mark.Emitted || mark.Heading != (pass == 0)) continue;
                mark.Emitted = true;
                if (mark.Open.Length == 0) continue;
                if (mark.Open == _lastClose && _sb.Length == _lastCloseAt)
                {
                    // </b><b> with nothing between: continue the run instead of writing "****".
                    _sb.Length -= _lastClose.Length;
                    _lastClose = null;
                    continue;
                }
                if (mark.Open == "*" && _sb.Length > 0 && _sb[^1] == '*')
                {
                    // "**a***b*" would fuse into one delimiter run; underscores keep them apart.
                    mark.Open = mark.Close = "_";
                }
                _sb.Append(mark.Open);
                _lineStart = false;
            }
        }
    }

    private void WriteNewLines(int count)
    {
        TrimTrailing();
        for (int i = 0; i < count; i++)
        {
            _sb.Append('\n');
            if (i < count - 1) AppendBlankLinePrefix();
        }
        _needPrefix = true;
    }

    private void NewLine()
    {
        _sb.Append('\n');
        foreach (var container in _containers) _sb.Append(container.Prefix);
        _lineStart = true;
    }

    // A blank line keeps the prefixes of the open containers (so it stays inside a quote or a list
    // item), without trailing spaces; a container that has no line yet adds nothing.
    private void AppendBlankLinePrefix()
    {
        int start = _sb.Length;
        foreach (var container in _containers)
        {
            if (!container.Started) break;
            _sb.Append(container.Prefix);
        }
        int end = _sb.Length;
        while (end > start && _sb[end - 1] == ' ') end--;
        _sb.Length = end;
    }

    private void TrimTrailing()
    {
        int end = _sb.Length;
        while (end > 0 && _sb[end - 1] is ' ' or '\t') end--;
        _sb.Length = end;
    }

    private void AppendWord(ReadOnlySpan<char> word)
    {
        if (_lineStart && NeedsLineStartEscape(word))
        {
            if (char.IsAsciiDigit(word[0]))
            {
                // "1." or "1)" would start an ordered list.
                _sb.Append(word.Slice(0, word.Length - 1)).Append('\\').Append(word[^1]);
                _lineStart = false;
                return;
            }
            if (word[0] is not ('*' or '_' or '>')) _sb.Append('\\'); // AppendEscapedInline escapes those itself
        }
        else if (_headingMarks > 0 && word.IndexOfAnyExcept('#') < 0)
        {
            _sb.Append('\\'); // a word of only '#' would end the heading
        }
        AppendEscapedInline(_sb, word, cell, escapeGreaterThan: _lineStart);
        _lineStart = false;
    }

    private static bool NeedsLineStartEscape(ReadOnlySpan<char> word)
    {
        char first = word[0];
        if (first == '>') return true;
        if (first is '#' or '-' or '+' or '=' or '*' or '_')
            return word.IndexOfAnyExcept(first) < 0; // "#", "-", "---", "===" and the like
        if (char.IsAsciiDigit(first) && word.Length <= 10 && word[^1] is '.' or ')')
            return word.Slice(0, word.Length - 1).IndexOfAnyExceptInRange('0', '9') < 0;
        return false;
    }

    // Backslash-escapes the characters that would start Markdown syntax inside a line.
    internal static void AppendEscapedInline(StringBuilder sb, ReadOnlySpan<char> text, bool cell, bool escapeGreaterThan = false)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            switch (c)
            {
                case '\\' or '`' or '*' or '[' or ']' or '<' or '~':
                    sb.Append('\\');
                    break;
                case '_':
                    // GitHub ignores intraword underscores (snake_case), so only escape word edges.
                    if (i == 0 || i == text.Length - 1 || !char.IsLetterOrDigit(text[i - 1]) || !char.IsLetterOrDigit(text[i + 1]))
                        sb.Append('\\');
                    break;
                case '>' when escapeGreaterThan && i == 0:
                    sb.Append('\\');
                    break;
                case '|' when cell:
                    sb.Append('\\');
                    break;
                case '&' when LooksLikeEntity(text.Slice(i + 1)):
                    sb.Append('\\');
                    break;
                case '!' when i + 1 < text.Length && text[i + 1] == '[':
                    break; // the '[' is escaped
            }
            sb.Append(c);
        }
    }

    private static bool LooksLikeEntity(ReadOnlySpan<char> rest)
    {
        int n = 0;
        while (n < rest.Length && n < 32 && (char.IsAsciiLetterOrDigit(rest[n]) || rest[n] == '#')) n++;
        return n > 0 && n < rest.Length && rest[n] == ';';
    }

    private static int LongestRun(string text, char c)
    {
        int longest = 0, run = 0;
        foreach (char ch in text)
        {
            run = ch == c ? run + 1 : 0;
            if (run > longest) longest = run;
        }
        return longest;
    }
}
