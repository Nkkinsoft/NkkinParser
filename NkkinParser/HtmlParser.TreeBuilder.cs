using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;

namespace NkkinParser;

// The WHATWG tree-construction stage (HTML Standard 13.2.6): one method per kind of token, each a
// switch over the insertion modes. A handler returns false to "reprocess the token" in the mode it
// just switched to, and calls another mode's handler directly for "process the token using the
// rules for" that mode.
public sealed partial class HtmlParser
{
    private enum Mode : byte
    {
        Initial, BeforeHtml, BeforeHead, InHead, InHeadNoscript, AfterHead, InBody, Text, InTable, InTableText,
        InCaption, InColumnGroup, InTableBody, InRow, InCell, InTemplate, AfterBody, InFrameset, AfterFrameset,
        AfterAfterBody, AfterAfterFrameset,
    }

    private enum Quirks : byte { None, Limited, Full }

    private enum Scope : byte { Default, ListItem, Button, Table }

    private const ElementNamespace Html = ElementNamespace.Html;

    private Mode _mode;
    private Mode _originalMode;
    private readonly List<Element> _openElements = new();
    private readonly List<Element> _activeFormattingElements = new();
    private readonly List<Mode> _templateModes = new();
    // Scope marker in the list of active formatting elements (cells, captions, applet/marquee/object, templates).
    private static readonly Element Marker = new() { TagName = "#marker" };
    private Element? _headElement;
    // The "form element pointer": the open <form> outside templates.
    private Element? _formElement;
    // Fragment parsing: the element the markup is parsed for. It is never inserted into the tree.
    private Element? _context;
    private bool _framesetOk = true;
    private bool _fosterParenting;
    private Quirks _quirks;
    private bool _skipNewline;
    private bool _verbatimText;
    private bool _hasEdgeSpace;
    private int _openParagraphs;
    private int _openPre;
    private int _openTemplates;
    private StringBuilder? _pendingTableText;
    private bool _pendingTableTextHasNonSpace;
    // Set by a start tag whose content the tokenizer must read as raw text or plaintext.
    private string? _switchToRawText;
    private bool _switchToPlaintext;
    private bool _sawSelectedContent;

    // "There is a template element on the stack of open elements" for the form rules. A template
    // fragment context counts as one, as in the reference parsers.
    private bool TemplateOpenForForms => _openTemplates > 0 || (_context is not null && IsHtml(_context, "template"));

    // ---------------------------------------------------------------------------------------------
    // Character tokens (a whole run at a time; a mode that treats leading whitespace differently
    // splits the run and hands the rest back for reprocessing).

    private void ProcessCharacters(string text)
    {
        while (text.Length > 0)
        {
            var adjusted = AdjustedCurrentNode;
            if (adjusted is not null && adjusted.Namespace != Html
                && !ForeignContent.IsMathTextIntegrationPoint(adjusted) && !ForeignContent.IsHtmlIntegrationPoint(adjusted))
            {
                ForeignCharacters(text);
                return;
            }
            text = CharactersInMode(_mode, text);
        }
    }

    private static int LeadingSpace(string text)
    {
        int i = 0;
        while (i < text.Length && HtmlUtils.IsHtmlSpace(text[i])) i++;
        return i;
    }

    private static bool HasNonSpace(string text)
    {
        foreach (char c in text)
            if (!HtmlUtils.IsHtmlSpace(c)) return true;
        return false;
    }

    // Returns the part of `text` still to be processed (in the mode this switched to), or "".
    private string CharactersInMode(Mode mode, string text)
    {
        int space;
        switch (mode)
        {
            case Mode.Initial:
                space = LeadingSpace(text);
                if (space == text.Length) return string.Empty;
                if (_context is null) _quirks = Quirks.Full;
                _mode = Mode.BeforeHtml;
                return text.Substring(space);

            case Mode.BeforeHtml:
                space = LeadingSpace(text);
                if (space == text.Length) return string.Empty;
                InsertRoot(default);
                _mode = Mode.BeforeHead;
                return text.Substring(space);

            case Mode.BeforeHead:
                space = LeadingSpace(text);
                if (space == text.Length) return string.Empty;
                _headElement = InsertImplied("head");
                _mode = Mode.InHead;
                return text.Substring(space);

            case Mode.InHead:
            case Mode.InHeadNoscript:
            case Mode.AfterHead:
            case Mode.InColumnGroup:
                space = LeadingSpace(text);
                if (space > 0) InsertCharacters(space == text.Length ? text : text.Substring(0, space));
                if (space == text.Length) return string.Empty;
                text = text.Substring(space);
                switch (mode)
                {
                    case Mode.InHead:
                        Pop();
                        _mode = Mode.AfterHead;
                        break;
                    case Mode.InHeadNoscript:
                        Pop();
                        _mode = Mode.InHead;
                        break;
                    case Mode.AfterHead:
                        InsertImplied("body");
                        _framesetOk = true;
                        _mode = Mode.InBody;
                        break;
                    default: // in column group
                        if (!CurrentIs("colgroup")) return string.Empty;
                        Pop();
                        _mode = Mode.InTable;
                        break;
                }
                return text;

            case Mode.InTable:
            case Mode.InTableBody:
            case Mode.InRow:
                if (CurrentNode is { Namespace: Html } current && current.TagName is "table" or "tbody" or "template" or "tfoot" or "thead" or "tr")
                {
                    (_pendingTableText ??= new StringBuilder()).Clear();
                    _pendingTableTextHasNonSpace = false;
                    _originalMode = _mode;
                    _mode = Mode.InTableText;
                    return text;
                }
                FosterParentedCharacters(text);
                return string.Empty;

            case Mode.InTableText:
                foreach (char c in text)
                {
                    if (c == '\0') continue;
                    _pendingTableText!.Append(c);
                    if (!HtmlUtils.IsHtmlSpace(c)) _pendingTableTextHasNonSpace = true;
                }
                return string.Empty;

            case Mode.AfterBody:
            case Mode.AfterAfterBody:
                space = LeadingSpace(text);
                if (space > 0) BodyCharacters(space == text.Length ? text : text.Substring(0, space));
                if (space == text.Length) return string.Empty;
                _mode = Mode.InBody;
                return text.Substring(space);

            case Mode.InFrameset:
            case Mode.AfterFrameset:
            case Mode.AfterAfterFrameset:
            {
                // Only whitespace is kept; anything else is a parse error and dropped.
                var kept = new StringBuilder();
                foreach (char c in text)
                    if (HtmlUtils.IsHtmlSpace(c)) kept.Append(c);
                if (kept.Length > 0)
                {
                    if (mode == Mode.AfterAfterFrameset) BodyCharacters(kept.ToString());
                    else InsertCharacters(kept.ToString());
                }
                return string.Empty;
            }

            case Mode.Text:
                InsertCharacters(text);
                return string.Empty;

            default: // in body, in caption, in cell, in template
                BodyCharacters(text);
                return string.Empty;
        }
    }

    private void BodyCharacters(string text)
    {
        if (text.IndexOf('\0') >= 0)
        {
            text = text.Replace("\0", string.Empty);
            if (text.Length == 0) return;
        }
        ReconstructActiveFormattingElements();
        InsertCharacters(text);
        if (_framesetOk && HasNonSpace(text)) _framesetOk = false;
    }

    // The common case of a text token, taken without the per-mode dispatch: text in body, a cell or a
    // caption whose adjusted current node is HTML and that is not preformatted. It is decoded and
    // collapsed in one buffer, so the token costs one string (none when it merges into a text node).
    private bool CanInsertBodyTextDirectly() =>
        _mode is Mode.InBody or Mode.InCell or Mode.InCaption
        && !_verbatimText && _openPre == 0
        && AdjustedCurrentNode is { Namespace: Html };

    [SkipLocalsInit]
    private void BodyCharacters(ReadOnlySpan<char> raw)
    {
        int amp = raw.IndexOf('&');
        if (amp < 0)
        {
            if (raw.IndexOf('\0') >= 0) { BodyCharacters(raw.ToString()); return; }
            ReconstructActiveFormattingElements();
            InsertCollapsedText(raw, source: null);
            if (_framesetOk && !TextNormalizer.IsHtmlWhitespaceOnly(raw)) _framesetOk = false;
            return;
        }

        char[]? rented = null;
        Span<char> buffer = raw.Length <= 1024 ? stackalloc char[1024] : (rented = ArrayPool<char>.Shared.Rent(raw.Length));
        try
        {
            ReadOnlySpan<char> text = buffer.Slice(0, HtmlEntityDecoder.DecodeIntoSpan(raw, buffer));
            if (text.IndexOf('\0') >= 0) { BodyCharacters(text.ToString()); return; }
            ReconstructActiveFormattingElements();
            bool nonSpace = !TextNormalizer.IsHtmlWhitespaceOnly(text);
            InsertCollapsedText(text, source: null, scratch: buffer); // collapses in place
            if (_framesetOk && nonSpace) _framesetOk = false;
        }
        finally
        {
            if (rented != null) ArrayPool<char>.Shared.Return(rented);
        }
    }

    private void FosterParentedCharacters(string text)
    {
        _fosterParenting = true;
        BodyCharacters(text);
        _fosterParenting = false;
    }

    private void ForeignCharacters(string text)
    {
        // A U+0000 becomes U+FFFD but, unlike other characters, leaves frameset-ok alone.
        if (_framesetOk && HasNonSpaceOrNull(text)) _framesetOk = false;
        if (text.IndexOf('\0') >= 0) text = text.Replace('\0', '�');
        InsertCharacters(text);
    }

    private static bool HasNonSpaceOrNull(string text)
    {
        foreach (char c in text)
            if (c != '\0' && !HtmlUtils.IsHtmlSpace(c)) return true;
        return false;
    }

    // "In table text": whitespace-only text stays in the table, anything else is foster-parented.
    private void FlushTableText()
    {
        if (_mode != Mode.InTableText) return;
        _mode = _originalMode;
        var pending = _pendingTableText!;
        if (pending.Length == 0) return;
        string text = pending.ToString();
        pending.Clear();
        if (_pendingTableTextHasNonSpace) FosterParentedCharacters(text);
        else InsertCharacters(text);
    }

    // ---------------------------------------------------------------------------------------------
    // Start tags

    private void ProcessStartTag(ref Tag tag)
    {
        while (true)
        {
            if (!UseHtmlRulesForStartTag(tag) && ForeignStartTag(ref tag)) return;
            if (StartTag(_mode, ref tag)) return;
        }
    }

    private bool UseHtmlRulesForStartTag(in Tag tag)
    {
        var node = AdjustedCurrentNode;
        if (node is null || node.Namespace == Html) return true;
        if (ForeignContent.IsMathTextIntegrationPoint(node) && tag.Name is not ("mglyph" or "malignmark")) return true;
        if (node.Namespace == ElementNamespace.MathMl && node.TagName == "annotation-xml" && tag.Name == "svg") return true;
        return ForeignContent.IsHtmlIntegrationPoint(node);
    }

    // Returns false when the tag breaks out of foreign content (it is then processed as HTML).
    private bool ForeignStartTag(ref Tag tag)
    {
        if (ForeignContent.IsBreakout(tag.Name) || (tag.Name == "font" && HasFontBreakoutAttribute(tag)))
        {
            PopToHtmlOrIntegrationPoint();
            return false;
        }
        InsertForeignElement(tag, AdjustedCurrentNode!.Namespace);
        if (tag.SelfClosing) Pop();
        return true;
    }

    private bool HasFontBreakoutAttribute(in Tag tag)
    {
        var attributes = ScratchAttributes(tag);
        return attributes.Contains("color") || attributes.Contains("face") || attributes.Contains("size");
    }

    private void PopToHtmlOrIntegrationPoint()
    {
        while (CurrentNode is { } node && node.Namespace != Html
               && !ForeignContent.IsMathTextIntegrationPoint(node) && !ForeignContent.IsHtmlIntegrationPoint(node))
            Pop();
    }

    // Returns false to reprocess the token in the (new) current mode.
    private bool StartTag(Mode mode, ref Tag tag)
    {
        string name = tag.Name;
        switch (mode)
        {
            case Mode.Initial:
                if (_context is null) _quirks = Quirks.Full;
                _mode = Mode.BeforeHtml;
                return false;

            case Mode.BeforeHtml:
                if (name == "html")
                {
                    InsertRoot(tag);
                    _mode = Mode.BeforeHead;
                    return true;
                }
                InsertRoot(default);
                _mode = Mode.BeforeHead;
                return false;

            case Mode.BeforeHead:
                if (name == "html") return StartTag(Mode.InBody, ref tag);
                if (name == "head")
                {
                    _headElement = InsertHtmlElement(tag);
                    _mode = Mode.InHead;
                    return true;
                }
                _headElement = InsertImplied("head");
                _mode = Mode.InHead;
                return false;

            case Mode.InHead:
                return InHeadStartTag(ref tag);

            case Mode.InHeadNoscript:
                switch (name)
                {
                    case "html": return StartTag(Mode.InBody, ref tag);
                    case "basefont" or "bgsound" or "link" or "meta" or "noframes" or "style": return InHeadStartTag(ref tag);
                    case "head" or "noscript": return true;
                }
                Pop();
                _mode = Mode.InHead;
                return false;

            case Mode.AfterHead:
                switch (name)
                {
                    case "html":
                        return StartTag(Mode.InBody, ref tag);
                    case "body":
                        InsertHtmlElement(tag);
                        _framesetOk = false;
                        _mode = Mode.InBody;
                        return true;
                    case "frameset":
                        InsertHtmlElement(tag);
                        _mode = Mode.InFrameset;
                        return true;
                    case "base" or "basefont" or "bgsound" or "link" or "meta" or "noframes" or "script" or "style" or "template" or "title":
                    {
                        // Head content after </head> still goes into the head.
                        var head = _headElement!;
                        Push(head);
                        InHeadStartTag(ref tag);
                        RemoveFromStack(head);
                        return true;
                    }
                    case "head":
                        return true;
                }
                InsertImplied("body");
                _framesetOk = true;
                _mode = Mode.InBody;
                return false;

            case Mode.InBody:
                return InBodyStartTag(ref tag);

            case Mode.Text:
                return true;

            case Mode.InTable:
                return InTableStartTag(ref tag);

            case Mode.InCaption:
                if (name is "caption" or "col" or "colgroup" or "tbody" or "td" or "tfoot" or "th" or "thead" or "tr")
                {
                    if (!CloseCaption()) return true;
                    return false;
                }
                return InBodyStartTag(ref tag);

            case Mode.InColumnGroup:
                switch (name)
                {
                    case "html": return StartTag(Mode.InBody, ref tag);
                    case "col":
                        InsertHtmlElement(tag);
                        Pop();
                        return true;
                    case "template": return InHeadStartTag(ref tag);
                }
                if (!CurrentIs("colgroup")) return true;
                Pop();
                _mode = Mode.InTable;
                return false;

            case Mode.InTableBody:
                switch (name)
                {
                    case "tr":
                        ClearStackBackToTableBodyContext();
                        InsertHtmlElement(tag);
                        _mode = Mode.InRow;
                        return true;
                    case "th" or "td":
                        ClearStackBackToTableBodyContext();
                        InsertImplied("tr");
                        _mode = Mode.InRow;
                        return false;
                    case "caption" or "col" or "colgroup" or "tbody" or "tfoot" or "thead":
                        if (!InScope("tbody", Scope.Table) && !InScope("thead", Scope.Table) && !InScope("tfoot", Scope.Table)) return true;
                        ClearStackBackToTableBodyContext();
                        Pop();
                        _mode = Mode.InTable;
                        return false;
                }
                return InTableStartTag(ref tag);

            case Mode.InRow:
                switch (name)
                {
                    case "th" or "td":
                        ClearStackBackToTableRowContext();
                        InsertHtmlElement(tag);
                        _mode = Mode.InCell;
                        _activeFormattingElements.Add(Marker);
                        return true;
                    case "caption" or "col" or "colgroup" or "tbody" or "tfoot" or "thead" or "tr":
                        if (!InScope("tr", Scope.Table)) return true;
                        ClearStackBackToTableRowContext();
                        Pop();
                        _mode = Mode.InTableBody;
                        return false;
                }
                return InTableStartTag(ref tag);

            case Mode.InCell:
                if (name is "caption" or "col" or "colgroup" or "tbody" or "td" or "tfoot" or "th" or "thead" or "tr")
                {
                    if (!InScope("td", Scope.Table) && !InScope("th", Scope.Table)) return true;
                    CloseCell();
                    return false;
                }
                return InBodyStartTag(ref tag);

            case Mode.InTemplate:
            {
                Mode next;
                switch (name)
                {
                    case "base" or "basefont" or "bgsound" or "link" or "meta" or "noframes" or "script" or "style" or "template" or "title":
                        return InHeadStartTag(ref tag);
                    case "caption" or "colgroup" or "tbody" or "tfoot" or "thead": next = Mode.InTable; break;
                    case "col": next = Mode.InColumnGroup; break;
                    case "tr": next = Mode.InTableBody; break;
                    case "td" or "th": next = Mode.InRow; break;
                    default: next = Mode.InBody; break;
                }
                _templateModes[^1] = next;
                _mode = next;
                return false;
            }

            case Mode.AfterBody:
            case Mode.AfterAfterBody:
                if (name == "html") return StartTag(Mode.InBody, ref tag);
                _mode = Mode.InBody;
                return false;

            case Mode.InFrameset:
                switch (name)
                {
                    case "html": return StartTag(Mode.InBody, ref tag);
                    case "frameset": InsertHtmlElement(tag); return true;
                    case "frame":
                        InsertHtmlElement(tag);
                        Pop();
                        return true;
                    case "noframes": return InHeadStartTag(ref tag);
                }
                return true;

            case Mode.AfterFrameset:
            case Mode.AfterAfterFrameset:
                if (name == "html") return StartTag(Mode.InBody, ref tag);
                if (name == "noframes") return InHeadStartTag(ref tag);
                return true;

            default: // in table text never sees a tag (it is flushed first)
                return true;
        }
    }

    private void InsertRoot(in Tag tag)
    {
        var root = tag.Name is null ? AllocateElement("html") : CreateElement(tag, Html);
        _document.AppendChildUnchecked(root);
        Push(root);
    }

    private bool InHeadStartTag(ref Tag tag)
    {
        switch (tag.Name)
        {
            case "html":
                return StartTag(Mode.InBody, ref tag);
            case "base" or "basefont" or "bgsound" or "link" or "meta":
                InsertHtmlElement(tag);
                Pop();
                return true;
            case "title":
                InsertRawTextElement(tag);
                return true;
            case "noscript":
                // Scripting is off in this parser, so <noscript> content is markup.
                InsertHtmlElement(tag);
                _mode = Mode.InHeadNoscript;
                return true;
            case "noframes" or "style" or "script":
                InsertRawTextElement(tag);
                return true;
            case "template":
                _activeFormattingElements.Add(Marker);
                _framesetOk = false;
                _mode = Mode.InTemplate;
                _templateModes.Add(Mode.InTemplate);
                InsertHtmlElement(tag);
                return true;
            case "head":
                return true;
        }
        Pop(); // the head
        _mode = Mode.AfterHead;
        return false;
    }

    // The generic raw text / RCDATA element parsing algorithms (and script data): the tokenizer reads
    // everything up to the matching end tag as this element's text.
    private void InsertRawTextElement(in Tag tag)
    {
        InsertHtmlElement(tag);
        _switchToRawText = tag.Name;
        _originalMode = _mode;
        _mode = Mode.Text;
    }

    private bool InBodyStartTag(ref Tag tag)
    {
        string name = tag.Name;
        switch (name)
        {
            case "html":
                if (_openTemplates == 0) MergeAttributes(_openElements[0], tag);
                return true;

            case "base" or "basefont" or "bgsound" or "link" or "meta" or "noframes" or "script" or "style" or "template" or "title":
                return InHeadStartTag(ref tag);

            case "body":
                if (_openElements.Count < 2 || !IsHtml(_openElements[1], "body") || _openTemplates > 0) return true;
                _framesetOk = false;
                MergeAttributes(_openElements[1], tag);
                return true;

            case "frameset":
                if (_openElements.Count < 2 || !IsHtml(_openElements[1], "body") || !_framesetOk) return true;
                _openElements[1].Detach();
                while (_openElements.Count > 1) Pop();
                InsertHtmlElement(tag);
                _mode = Mode.InFrameset;
                return true;

            case "address" or "article" or "aside" or "blockquote" or "center" or "details" or "dialog" or "dir" or "div"
                or "dl" or "fieldset" or "figcaption" or "figure" or "footer" or "header" or "hgroup" or "main" or "menu"
                or "nav" or "ol" or "p" or "search" or "section" or "summary" or "ul":
                ClosePInButtonScope();
                InsertHtmlElement(tag);
                return true;

            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                ClosePInButtonScope();
                if (CurrentNode is { Namespace: Html } heading && IsHeading(heading.TagName)) Pop();
                InsertHtmlElement(tag);
                return true;

            case "pre" or "listing":
                ClosePInButtonScope();
                InsertHtmlElement(tag);
                _skipNewline = true;
                _framesetOk = false;
                return true;

            case "form":
                if (_formElement is not null && !TemplateOpenForForms) return true;
                ClosePInButtonScope();
                var form = InsertHtmlElement(tag);
                if (!TemplateOpenForForms) _formElement = form;
                return true;

            case "li":
            case "dd" or "dt":
                _framesetOk = false;
                for (int i = _openElements.Count - 1; i >= 0; i--)
                {
                    var node = _openElements[i];
                    if (node.Namespace == Html && (name == "li" ? node.TagName == "li" : node.TagName is "dd" or "dt"))
                    {
                        GenerateImpliedEndTags(except: node.TagName);
                        PopUntil(node.TagName);
                        break;
                    }
                    if (IsSpecial(node) && !(node.Namespace == Html && node.TagName is "address" or "div" or "p")) break;
                }
                ClosePInButtonScope();
                InsertHtmlElement(tag);
                return true;

            case "plaintext":
                ClosePInButtonScope();
                InsertHtmlElement(tag);
                _switchToPlaintext = true;
                return true;

            case "button":
                if (InScope("button", Scope.Default))
                {
                    GenerateImpliedEndTags();
                    PopUntil("button");
                }
                ReconstructActiveFormattingElements();
                InsertHtmlElement(tag);
                _framesetOk = false;
                return true;

            case "a":
            {
                for (int i = _activeFormattingElements.Count - 1; i >= 0; i--)
                {
                    var entry = _activeFormattingElements[i];
                    if (entry == Marker) break;
                    if (!IsHtml(entry, "a")) continue;
                    if (!RunAdoptionAgency("a")) AnyOtherEndTag("a");
                    _activeFormattingElements.Remove(entry);
                    RemoveFromStack(entry);
                    break;
                }
                ReconstructActiveFormattingElements();
                PushFormatting(InsertHtmlElement(tag));
                return true;
            }

            case "b" or "big" or "code" or "em" or "font" or "i" or "s" or "small" or "strike" or "strong" or "tt" or "u":
                ReconstructActiveFormattingElements();
                PushFormatting(InsertHtmlElement(tag));
                return true;

            case "nobr":
                ReconstructActiveFormattingElements();
                if (InScope("nobr", Scope.Default))
                {
                    if (!RunAdoptionAgency("nobr")) AnyOtherEndTag("nobr");
                    ReconstructActiveFormattingElements();
                }
                PushFormatting(InsertHtmlElement(tag));
                return true;

            case "applet" or "marquee" or "object":
                ReconstructActiveFormattingElements();
                InsertHtmlElement(tag);
                _activeFormattingElements.Add(Marker);
                _framesetOk = false;
                return true;

            case "table":
                if (_quirks != Quirks.Full) ClosePInButtonScope();
                InsertHtmlElement(tag);
                _framesetOk = false;
                _mode = Mode.InTable;
                return true;

            case "area" or "br" or "embed" or "img" or "keygen" or "wbr":
                ReconstructActiveFormattingElements();
                InsertHtmlElement(tag);
                Pop();
                _framesetOk = false;
                return true;

            case "input":
            {
                if (_context is not null && IsHtml(_context, "select")) return true;
                if (InScope("select", Scope.Default)) PopUntil("select");
                ReconstructActiveFormattingElements();
                var input = InsertHtmlElement(tag);
                Pop();
                if (!IsHiddenInput(input.ReadAttributes)) _framesetOk = false;
                return true;
            }

            case "param" or "source" or "track":
                InsertHtmlElement(tag);
                Pop();
                return true;

            case "hr":
                ClosePInButtonScope();
                if (InScope("select", Scope.Default)) GenerateImpliedEndTags();
                InsertHtmlElement(tag);
                Pop();
                _framesetOk = false;
                return true;

            case "image":
                tag.Name = "img"; // "Don't ask."
                return false;

            case "textarea":
                InsertHtmlElement(tag);
                _skipNewline = true;
                _switchToRawText = "textarea";
                _originalMode = _mode;
                _framesetOk = false;
                _mode = Mode.Text;
                return true;

            case "xmp":
                ClosePInButtonScope();
                ReconstructActiveFormattingElements();
                _framesetOk = false;
                InsertRawTextElement(tag);
                return true;

            case "iframe":
                _framesetOk = false;
                InsertRawTextElement(tag);
                return true;

            case "noembed":
                InsertRawTextElement(tag);
                return true;

            case "select":
                if (_context is not null && IsHtml(_context, "select")) return true;
                if (InScope("select", Scope.Default))
                {
                    PopUntil("select");
                    return true;
                }
                ReconstructActiveFormattingElements();
                InsertHtmlElement(tag);
                _framesetOk = false;
                return true;

            case "option":
                if (InScope("select", Scope.Default)) GenerateImpliedEndTags(except: "optgroup");
                else if (CurrentIs("option")) Pop();
                ReconstructActiveFormattingElements();
                InsertHtmlElement(tag);
                return true;

            case "optgroup":
                if (InScope("select", Scope.Default)) GenerateImpliedEndTags();
                else if (CurrentIs("option")) Pop();
                ReconstructActiveFormattingElements();
                InsertHtmlElement(tag);
                return true;

            case "rb" or "rtc":
                if (InScope("ruby", Scope.Default)) GenerateImpliedEndTags();
                InsertHtmlElement(tag);
                return true;

            case "rp" or "rt":
                if (InScope("ruby", Scope.Default)) GenerateImpliedEndTags(except: "rtc");
                InsertHtmlElement(tag);
                return true;

            case "math":
                ReconstructActiveFormattingElements();
                InsertForeignElement(tag, ElementNamespace.MathMl);
                if (tag.SelfClosing) Pop();
                return true;

            case "svg":
                ReconstructActiveFormattingElements();
                InsertForeignElement(tag, ElementNamespace.Svg);
                if (tag.SelfClosing) Pop();
                return true;

            case "caption" or "col" or "colgroup" or "frame" or "head" or "tbody" or "td" or "tfoot" or "th" or "thead" or "tr":
                return true;

            default:
                if (name == "selectedcontent") _sawSelectedContent = true;
                ReconstructActiveFormattingElements();
                InsertHtmlElement(tag);
                return true;
        }
    }

    private static bool IsHiddenInput(AttributeCollection attributes) =>
        attributes.TryGetSpan("type", out var type) && type.Equals("hidden", StringComparison.OrdinalIgnoreCase);

    private bool InTableStartTag(ref Tag tag)
    {
        switch (tag.Name)
        {
            case "caption":
                ClearStackBackToTableContext();
                _activeFormattingElements.Add(Marker);
                InsertHtmlElement(tag);
                _mode = Mode.InCaption;
                return true;
            case "colgroup":
                ClearStackBackToTableContext();
                InsertHtmlElement(tag);
                _mode = Mode.InColumnGroup;
                return true;
            case "col":
                ClearStackBackToTableContext();
                InsertImplied("colgroup");
                _mode = Mode.InColumnGroup;
                return false;
            case "tbody" or "tfoot" or "thead":
                ClearStackBackToTableContext();
                InsertHtmlElement(tag);
                _mode = Mode.InTableBody;
                return true;
            case "td" or "th" or "tr":
                ClearStackBackToTableContext();
                InsertImplied("tbody");
                _mode = Mode.InTableBody;
                return false;
            case "table":
                if (!InScope("table", Scope.Table)) return true;
                PopUntil("table");
                ResetInsertionMode();
                return false;
            case "style" or "script" or "template":
                return InHeadStartTag(ref tag);
            case "input":
                if (!IsHiddenInput(ScratchAttributes(tag))) break;
                InsertHtmlElement(tag);
                Pop();
                return true;
            case "form":
                if (_formElement is not null && !TemplateOpenForForms) return true;
                var form = InsertHtmlElement(tag);
                if (!TemplateOpenForForms) _formElement = form;
                Pop();
                return true;
        }

        // Anything else: processed as in body, with foster parenting.
        _fosterParenting = true;
        bool done = InBodyStartTag(ref tag);
        _fosterParenting = false;
        return done;
    }

    // ---------------------------------------------------------------------------------------------
    // End tags

    private void ProcessEndTag(ref Tag tag)
    {
        while (true)
        {
            var node = AdjustedCurrentNode;
            if (node is not null && node.Namespace != Html && ForeignEndTag(tag)) return;
            if (EndTag(_mode, ref tag)) return;
        }
    }

    // Returns false when the tag is to be processed by the HTML rules of the current insertion mode.
    private bool ForeignEndTag(in Tag tag)
    {
        if (tag.Name is "br" or "p")
        {
            PopToHtmlOrIntegrationPoint();
            return false;
        }
        int i = _openElements.Count - 1;
        var node = _openElements[i];
        while (true)
        {
            if (i == 0) return true; // fragment case: ignored
            if (string.Equals(node.TagName, tag.Name, StringComparison.OrdinalIgnoreCase))
            {
                while (_openElements.Count > i) Pop();
                return true;
            }
            node = _openElements[--i];
            if (node.Namespace == Html) return false;
        }
    }

    private bool EndTag(Mode mode, ref Tag tag)
    {
        string name = tag.Name;
        switch (mode)
        {
            case Mode.Initial:
                if (_context is null) _quirks = Quirks.Full;
                _mode = Mode.BeforeHtml;
                return false;

            case Mode.BeforeHtml:
                if (name is not ("head" or "body" or "html" or "br")) return true;
                InsertRoot(default);
                _mode = Mode.BeforeHead;
                return false;

            case Mode.BeforeHead:
                if (name is not ("head" or "body" or "html" or "br")) return true;
                _headElement = InsertImplied("head");
                _mode = Mode.InHead;
                return false;

            case Mode.InHead:
                switch (name)
                {
                    case "head":
                        Pop();
                        _mode = Mode.AfterHead;
                        return true;
                    case "body" or "html" or "br":
                        Pop();
                        _mode = Mode.AfterHead;
                        return false;
                    case "template":
                        EndTemplate();
                        return true;
                }
                return true;

            case Mode.InHeadNoscript:
                if (name == "noscript")
                {
                    Pop();
                    _mode = Mode.InHead;
                    return true;
                }
                if (name != "br") return true;
                Pop();
                _mode = Mode.InHead;
                return false;

            case Mode.AfterHead:
                if (name == "template") return EndTag(Mode.InHead, ref tag);
                if (name is not ("body" or "html" or "br")) return true;
                InsertImplied("body");
                _framesetOk = true;
                _mode = Mode.InBody;
                return false;

            case Mode.InBody:
                return InBodyEndTag(ref tag);

            case Mode.Text:
                Pop();
                _mode = _originalMode;
                return true;

            case Mode.InTable:
                return InTableEndTag(ref tag);

            case Mode.InCaption:
                switch (name)
                {
                    case "caption":
                        CloseCaption();
                        return true;
                    case "table":
                        return !CloseCaption();
                    case "body" or "col" or "colgroup" or "html" or "tbody" or "td" or "tfoot" or "th" or "thead" or "tr":
                        return true;
                }
                return InBodyEndTag(ref tag);

            case Mode.InColumnGroup:
                switch (name)
                {
                    case "colgroup":
                        if (!CurrentIs("colgroup")) return true;
                        Pop();
                        _mode = Mode.InTable;
                        return true;
                    case "col":
                        return true;
                    case "template":
                        return EndTag(Mode.InHead, ref tag);
                }
                if (!CurrentIs("colgroup")) return true;
                Pop();
                _mode = Mode.InTable;
                return false;

            case Mode.InTableBody:
                switch (name)
                {
                    case "tbody" or "tfoot" or "thead":
                        if (!InScope(name, Scope.Table)) return true;
                        ClearStackBackToTableBodyContext();
                        Pop();
                        _mode = Mode.InTable;
                        return true;
                    case "table":
                        if (!InScope("tbody", Scope.Table) && !InScope("thead", Scope.Table) && !InScope("tfoot", Scope.Table)) return true;
                        ClearStackBackToTableBodyContext();
                        Pop();
                        _mode = Mode.InTable;
                        return false;
                    case "body" or "caption" or "col" or "colgroup" or "html" or "td" or "th" or "tr":
                        return true;
                }
                return InTableEndTag(ref tag);

            case Mode.InRow:
                switch (name)
                {
                    case "tr":
                        if (!InScope("tr", Scope.Table)) return true;
                        ClearStackBackToTableRowContext();
                        Pop();
                        _mode = Mode.InTableBody;
                        return true;
                    case "table":
                        if (!InScope("tr", Scope.Table)) return true;
                        ClearStackBackToTableRowContext();
                        Pop();
                        _mode = Mode.InTableBody;
                        return false;
                    case "tbody" or "tfoot" or "thead":
                        if (!InScope(name, Scope.Table) || !InScope("tr", Scope.Table)) return true;
                        ClearStackBackToTableRowContext();
                        Pop();
                        _mode = Mode.InTableBody;
                        return false;
                    case "body" or "caption" or "col" or "colgroup" or "html" or "td" or "th":
                        return true;
                }
                return InTableEndTag(ref tag);

            case Mode.InCell:
                switch (name)
                {
                    case "td" or "th":
                        if (!InScope(name, Scope.Table)) return true;
                        GenerateImpliedEndTags();
                        PopUntil(name);
                        ClearFormattingToMarker();
                        _mode = Mode.InRow;
                        return true;
                    case "body" or "caption" or "col" or "colgroup" or "html":
                        return true;
                    case "table" or "tbody" or "tfoot" or "thead" or "tr":
                        if (!InScope(name, Scope.Table)) return true;
                        CloseCell();
                        return false;
                }
                return InBodyEndTag(ref tag);

            case Mode.InTemplate:
                if (name == "template") return EndTag(Mode.InHead, ref tag);
                return true;

            case Mode.AfterBody:
                if (name == "html")
                {
                    if (_context is null) _mode = Mode.AfterAfterBody;
                    return true;
                }
                _mode = Mode.InBody;
                return false;

            case Mode.InFrameset:
                if (name != "frameset") return true;
                if (_openElements.Count == 1) return true; // the root html element (fragment case)
                Pop();
                if (_context is null && !CurrentIs("frameset")) _mode = Mode.AfterFrameset;
                return true;

            case Mode.AfterFrameset:
                if (name == "html") _mode = Mode.AfterAfterFrameset;
                return true;

            case Mode.AfterAfterBody:
                _mode = Mode.InBody;
                return false;

            default: // after after frameset, in table text
                return true;
        }
    }

    private void EndTemplate()
    {
        if (_openTemplates == 0) return;
        GenerateImpliedEndTagsThoroughly();
        PopUntil("template");
        ClearFormattingToMarker();
        if (_templateModes.Count > 0) _templateModes.RemoveAt(_templateModes.Count - 1);
        ResetInsertionMode();
    }

    private bool InBodyEndTag(ref Tag tag)
    {
        string name = tag.Name;
        switch (name)
        {
            case "template":
                EndTemplate();
                return true;

            case "body":
                if (InScope("body", Scope.Default)) _mode = Mode.AfterBody;
                return true;

            case "html":
                if (!InScope("body", Scope.Default)) return true;
                _mode = Mode.AfterBody;
                return false;

            case "address" or "article" or "aside" or "blockquote" or "button" or "center" or "details" or "dialog" or "dir"
                or "div" or "dl" or "fieldset" or "figcaption" or "figure" or "footer" or "header" or "hgroup" or "listing"
                or "main" or "menu" or "nav" or "ol" or "pre" or "search" or "section" or "select" or "summary" or "ul":
                if (!InScope(name, Scope.Default)) return true;
                GenerateImpliedEndTags();
                PopUntil(name);
                return true;

            case "form":
                if (!TemplateOpenForForms)
                {
                    var form = _formElement;
                    _formElement = null;
                    if (form is null || !HasElementInScope(form)) return true;
                    GenerateImpliedEndTags();
                    RemoveFromStack(form);
                }
                else
                {
                    if (!InScope("form", Scope.Default)) return true;
                    GenerateImpliedEndTags();
                    PopUntil("form");
                }
                return true;

            case "p":
                if (_openParagraphs == 0 || !InScope("p", Scope.Button)) InsertImplied("p");
                CloseP();
                return true;

            case "li":
                if (!InScope("li", Scope.ListItem)) return true;
                GenerateImpliedEndTags(except: "li");
                PopUntil("li");
                return true;

            case "dd" or "dt":
                if (!InScope(name, Scope.Default)) return true;
                GenerateImpliedEndTags(except: name);
                PopUntil(name);
                return true;

            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                if (!HeadingInScope()) return true;
                GenerateImpliedEndTags();
                while (_openElements.Count > 0)
                {
                    var popped = _openElements[^1];
                    Pop();
                    if (popped.Namespace == Html && IsHeading(popped.TagName)) break;
                }
                return true;

            case "a" or "b" or "big" or "code" or "em" or "font" or "i" or "nobr" or "s" or "small" or "strike" or "strong" or "tt" or "u":
                if (!RunAdoptionAgency(name)) AnyOtherEndTag(name);
                return true;

            case "applet" or "marquee" or "object":
                if (!InScope(name, Scope.Default)) return true;
                GenerateImpliedEndTags();
                PopUntil(name);
                ClearFormattingToMarker();
                return true;

            case "br":
                // </br> is treated as <br>.
                ReconstructActiveFormattingElements();
                InsertImplied("br");
                Pop();
                _framesetOk = false;
                return true;

            default:
                AnyOtherEndTag(name);
                return true;
        }
    }

    private bool InTableEndTag(ref Tag tag)
    {
        switch (tag.Name)
        {
            case "table":
                if (!InScope("table", Scope.Table)) return true;
                PopUntil("table");
                ResetInsertionMode();
                return true;
            case "body" or "caption" or "col" or "colgroup" or "html" or "tbody" or "td" or "tfoot" or "th" or "thead" or "tr":
                return true;
            case "template":
                return EndTag(Mode.InHead, ref tag);
        }
        _fosterParenting = true;
        bool done = InBodyEndTag(ref tag);
        _fosterParenting = false;
        return done;
    }

    private void AnyOtherEndTag(string name)
    {
        for (int i = _openElements.Count - 1; i >= 0; i--)
        {
            var node = _openElements[i];
            if (IsHtml(node, name))
            {
                GenerateImpliedEndTags(except: name);
                while (_openElements.Count > i) Pop();
                return;
            }
            if (IsSpecial(node)) return;
        }
    }

    // ---------------------------------------------------------------------------------------------
    // End of file

    private void ProcessEof()
    {
        while (true)
        {
            switch (_mode)
            {
                case Mode.Initial:
                    if (_context is null) _quirks = Quirks.Full;
                    _mode = Mode.BeforeHtml;
                    continue;
                case Mode.BeforeHtml:
                    InsertRoot(default);
                    _mode = Mode.BeforeHead;
                    continue;
                case Mode.BeforeHead:
                    _headElement = InsertImplied("head");
                    _mode = Mode.InHead;
                    continue;
                case Mode.InHead:
                    Pop();
                    _mode = Mode.AfterHead;
                    continue;
                case Mode.InHeadNoscript:
                    Pop();
                    _mode = Mode.InHead;
                    continue;
                case Mode.AfterHead:
                    InsertImplied("body");
                    _framesetOk = true;
                    _mode = Mode.InBody;
                    continue;
                case Mode.Text:
                    Pop();
                    _mode = _originalMode;
                    continue;
                case Mode.InBody:
                case Mode.InTable:
                case Mode.InCaption:
                case Mode.InColumnGroup:
                case Mode.InTableBody:
                case Mode.InRow:
                case Mode.InCell:
                case Mode.InTemplate:
                    if (_mode != Mode.InTemplate && _templateModes.Count == 0) return;
                    if (_openTemplates == 0) return; // fragment case
                    PopUntil("template");
                    ClearFormattingToMarker();
                    if (_templateModes.Count > 0) _templateModes.RemoveAt(_templateModes.Count - 1);
                    ResetInsertionMode();
                    continue;
                default:
                    return;
            }
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Helpers from the tree-construction section

    private void ResetInsertionMode()
    {
        for (int i = _openElements.Count - 1; i >= 0; i--)
        {
            var node = _openElements[i];
            bool last = i == 0;
            if (last && _context is not null) node = _context;
            if (node.Namespace == Html)
            {
                switch (node.TagName)
                {
                    case "td" or "th" when !last: _mode = Mode.InCell; return;
                    case "tr": _mode = Mode.InRow; return;
                    case "tbody" or "thead" or "tfoot": _mode = Mode.InTableBody; return;
                    case "caption": _mode = Mode.InCaption; return;
                    case "colgroup": _mode = Mode.InColumnGroup; return;
                    case "table": _mode = Mode.InTable; return;
                    case "template": _mode = _templateModes.Count > 0 ? _templateModes[^1] : Mode.InBody; return;
                    case "head" when !last: _mode = Mode.InHead; return;
                    case "body": _mode = Mode.InBody; return;
                    case "frameset": _mode = Mode.InFrameset; return;
                    case "html": _mode = _headElement is null ? Mode.BeforeHead : Mode.AfterHead; return;
                }
            }
            if (last)
            {
                _mode = Mode.InBody;
                return;
            }
        }
        _mode = Mode.InBody;
    }

    private void ClearStackBackToTableContext()
    {
        while (CurrentNode is { } node && !(node.Namespace == Html && node.TagName is "table" or "template" or "html")) Pop();
    }

    private void ClearStackBackToTableBodyContext()
    {
        while (CurrentNode is { } node && !(node.Namespace == Html && node.TagName is "tbody" or "tfoot" or "thead" or "template" or "html")) Pop();
    }

    private void ClearStackBackToTableRowContext()
    {
        while (CurrentNode is { } node && !(node.Namespace == Html && node.TagName is "tr" or "template" or "html")) Pop();
    }

    // Returns false (and does nothing) when no caption is in table scope (fragment case).
    private bool CloseCaption()
    {
        if (!InScope("caption", Scope.Table)) return false;
        GenerateImpliedEndTags();
        PopUntil("caption");
        ClearFormattingToMarker();
        _mode = Mode.InTable;
        return true;
    }

    private void CloseCell()
    {
        GenerateImpliedEndTags();
        while (_openElements.Count > 0)
        {
            var node = _openElements[^1];
            Pop();
            if (node.Namespace == Html && node.TagName is "td" or "th") break;
        }
        ClearFormattingToMarker();
        _mode = Mode.InRow;
    }

    private void ClosePInButtonScope()
    {
        if (_openParagraphs > 0 && InScope("p", Scope.Button)) CloseP();
    }

    private void CloseP()
    {
        GenerateImpliedEndTags(except: "p");
        PopUntil("p");
    }

    private void GenerateImpliedEndTags(string? except = null)
    {
        while (CurrentNode is { Namespace: Html } node
               && node.TagName is "dd" or "dt" or "li" or "optgroup" or "option" or "p" or "rb" or "rp" or "rt" or "rtc"
               && node.TagName != except)
            Pop();
    }

    private void GenerateImpliedEndTagsThoroughly()
    {
        while (CurrentNode is { Namespace: Html } node
               && node.TagName is "caption" or "colgroup" or "dd" or "dt" or "li" or "optgroup" or "option" or "p" or "rb" or "rp"
                   or "rt" or "rtc" or "tbody" or "td" or "tfoot" or "th" or "thead" or "tr")
            Pop();
    }

    // "Has a particular element in (list item / button / table) scope", by HTML tag name.
    private bool InScope(string name, Scope scope)
    {
        for (int i = _openElements.Count - 1; i >= 0; i--)
        {
            var node = _openElements[i];
            if (node.Namespace == Html && node.TagName == name) return true;
            if (IsScopeBoundary(node, scope)) return false;
        }
        return false;
    }

    private bool HasElementInScope(Element target)
    {
        for (int i = _openElements.Count - 1; i >= 0; i--)
        {
            var node = _openElements[i];
            if (ReferenceEquals(node, target)) return true;
            if (IsScopeBoundary(node, Scope.Default)) return false;
        }
        return false;
    }

    private bool HeadingInScope()
    {
        for (int i = _openElements.Count - 1; i >= 0; i--)
        {
            var node = _openElements[i];
            if (node.Namespace == Html && IsHeading(node.TagName)) return true;
            if (IsScopeBoundary(node, Scope.Default)) return false;
        }
        return false;
    }

    private static bool IsScopeBoundary(Element node, Scope scope)
    {
        string t = node.TagName;
        if (node.Namespace == Html)
        {
            if (scope == Scope.Table) return t is "html" or "table" or "template";
            if (t is "applet" or "caption" or "html" or "table" or "td" or "th" or "marquee" or "object" or "select" or "template") return true;
            return scope switch
            {
                Scope.ListItem => t is "ol" or "ul",
                Scope.Button => t == "button",
                _ => false,
            };
        }
        if (scope == Scope.Table) return false;
        return node.Namespace == ElementNamespace.MathMl
            ? t is "mi" or "mo" or "mn" or "ms" or "mtext" or "annotation-xml"
            : t is "foreignObject" or "desc" or "title";
    }

    private static bool IsHeading(string tag) =>
        tag.Length == 2 && tag[0] == 'h' && tag[1] is >= '1' and <= '6';

    private static bool IsSpecial(Element element)
    {
        string tag = element.TagName;
        if (element.Namespace == ElementNamespace.MathMl) return tag is "mi" or "mo" or "mn" or "ms" or "mtext" or "annotation-xml";
        if (element.Namespace == ElementNamespace.Svg) return tag is "foreignObject" or "desc" or "title";
        return tag is "address" or "applet" or "area" or "article" or "aside" or "base" or "basefont" or "bgsound" or "blockquote"
            or "body" or "br" or "button" or "caption" or "center" or "col" or "colgroup" or "dd" or "details" or "dir" or "div"
            or "dl" or "dt" or "embed" or "fieldset" or "figcaption" or "figure" or "footer" or "form" or "frame" or "frameset"
            or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "head" or "header" or "hgroup" or "hr" or "html" or "iframe"
            or "img" or "input" or "keygen" or "li" or "link" or "listing" or "main" or "marquee" or "menu" or "meta" or "nav"
            or "noembed" or "noframes" or "noscript" or "object" or "ol" or "p" or "param" or "plaintext" or "pre" or "script"
            or "search" or "section" or "select" or "source" or "style" or "summary" or "table" or "tbody" or "td" or "template"
            or "textarea" or "tfoot" or "th" or "thead" or "title" or "tr" or "track" or "ul" or "wbr" or "xmp";
    }

    // ---------------------------------------------------------------------------------------------
    // The list of active formatting elements

    private void PushFormatting(Element element)
    {
        // Noah's Ark clause: at most three identical entries after the last marker.
        int count = 0, earliest = -1;
        for (int i = _activeFormattingElements.Count - 1; i >= 0; i--)
        {
            var entry = _activeFormattingElements[i];
            if (entry == Marker) break;
            if (entry.TagName == element.TagName && entry.Namespace == element.Namespace && AttributesEqual(entry.ReadAttributes, element.ReadAttributes))
            {
                earliest = i;
                if (++count == 3) break; // the list never holds more than three, so this is the earliest
            }
        }
        if (count >= 3) _activeFormattingElements.RemoveAt(earliest);
        _activeFormattingElements.Add(element);
    }

    // Formatting elements sit near the top of the stack, so search it from the end: a forward search
    // made deeply nested formatting markup (50,000 <b> tags) quadratic.
    private bool IsOpen(Element element)
    {
        for (int i = _openElements.Count - 1; i >= 0; i--)
            if (ReferenceEquals(_openElements[i], element)) return true;
        return false;
    }

    private void ClearFormattingToMarker()
    {
        int marker = _activeFormattingElements.LastIndexOf(Marker);
        if (marker >= 0) _activeFormattingElements.RemoveRange(marker, _activeFormattingElements.Count - marker);
        else _activeFormattingElements.Clear();
    }

    private void ReconstructActiveFormattingElements()
    {
        int count = _activeFormattingElements.Count;
        if (count == 0) return;
        var last = _activeFormattingElements[count - 1];
        if (last == Marker || IsOpen(last)) return;

        int i = count - 1;
        while (i > 0)
        {
            var previous = _activeFormattingElements[i - 1];
            if (previous == Marker || IsOpen(previous)) break;
            i--;
        }
        for (; i < count; i++)
        {
            var entry = _activeFormattingElements[i];
            var clone = AllocateElement(entry.TagName);
            CopyAttributes(entry, clone);
            InsertElement(clone);
            _activeFormattingElements[i] = clone;
        }
    }

    // The adoption agency algorithm. Returns false when the caller must act as for "any other end tag".
    private bool RunAdoptionAgency(string subject)
    {
        var current = CurrentNode;
        if (current is not null && IsHtml(current, subject) && !_activeFormattingElements.Contains(current))
        {
            Pop();
            return true;
        }

        for (int outer = 0; outer < 8; outer++)
        {
            int formattingIndex = -1;
            for (int j = _activeFormattingElements.Count - 1; j >= 0; j--)
            {
                var entry = _activeFormattingElements[j];
                if (entry == Marker) break;
                if (IsHtml(entry, subject)) { formattingIndex = j; break; }
            }
            if (formattingIndex < 0) return false;

            var formattingElement = _activeFormattingElements[formattingIndex];
            int openIndex = _openElements.LastIndexOf(formattingElement);
            if (openIndex < 0)
            {
                _activeFormattingElements.RemoveAt(formattingIndex);
                return true;
            }
            if (!HasElementInScope(formattingElement)) return true;

            int furthestIndex = -1;
            for (int j = openIndex + 1; j < _openElements.Count; j++)
            {
                if (IsSpecial(_openElements[j])) { furthestIndex = j; break; }
            }
            if (furthestIndex < 0)
            {
                while (_openElements.Count > openIndex) Pop();
                _activeFormattingElements.Remove(formattingElement);
                return true;
            }

            var furthestBlock = _openElements[furthestIndex];
            var commonAncestor = _openElements[openIndex - 1];
            int bookmark = formattingIndex;
            var lastNode = furthestBlock;
            int nodeIndex = furthestIndex;
            for (int inner = 1; ; inner++)
            {
                nodeIndex--;
                var node = _openElements[nodeIndex];
                if (node == formattingElement) break;

                int entryIndex = _activeFormattingElements.IndexOf(node);
                if (inner > 3 && entryIndex >= 0)
                {
                    _activeFormattingElements.RemoveAt(entryIndex);
                    if (entryIndex < bookmark) bookmark--;
                    entryIndex = -1;
                }
                if (entryIndex < 0)
                {
                    _openElements.RemoveAt(nodeIndex);
                    Track(node, -1);
                    continue;
                }

                var clone = AllocateElement(node.TagName);
                CopyAttributes(node, clone);
                _activeFormattingElements[entryIndex] = clone;
                _openElements[nodeIndex] = clone;
                if (lastNode == furthestBlock) bookmark = entryIndex + 1;
                lastNode.Detach();
                clone.AppendChildUnchecked(lastNode);
                lastNode = clone;
            }

            lastNode.Detach();
            var (parent, before) = AppropriatePlace(commonAncestor);
            InsertAt(parent, before, lastNode);

            var newElement = AllocateElement(formattingElement.TagName);
            CopyAttributes(formattingElement, newElement);
            while (furthestBlock.FirstChild is { } child)
            {
                child.Detach();
                newElement.AppendChildUnchecked(child);
            }
            furthestBlock.AppendChildUnchecked(newElement);

            int oldIndex = _activeFormattingElements.IndexOf(formattingElement);
            _activeFormattingElements.RemoveAt(oldIndex);
            if (oldIndex < bookmark) bookmark--;
            _activeFormattingElements.Insert(Math.Min(bookmark, _activeFormattingElements.Count), newElement);

            RemoveFromStack(formattingElement);
            _openElements.Insert(_openElements.LastIndexOf(furthestBlock) + 1, newElement);
            Track(newElement, +1);
        }
        return true;
    }

    // ---------------------------------------------------------------------------------------------
    // <selectedcontent>

    // A <select> shows its selected option inside its <selectedcontent> elements: once the select's
    // children are parsed, each one holds a copy of that option's content. The parser does this once,
    // at the end, for every single-choice select that has one (a select with "multiple" is left alone).
    private static void FillSelectedContent(Node root)
    {
        for (Node? node = root; node is not null; node = NextInTree(node, root, skipChildren: false))
        {
            if (node is not Element { Namespace: Html, TagName: "select" } select || select.ReadAttributes.Contains("multiple")) continue;

            Element? lastSelected = null, firstEnabled = null;
            var contents = new List<Element>();
            for (Node? n = select.FirstChild; n is not null;)
            {
                bool skip = false;
                if (n is Element { Namespace: Html } e)
                {
                    switch (e.TagName)
                    {
                        case "option":
                            if (e.ReadAttributes.Contains("selected")) lastSelected = e;
                            if (firstEnabled is null && !IsDisabledOption(e, select)) firstEnabled = e;
                            skip = true;
                            break;
                        case "selectedcontent":
                            contents.Add(e);
                            skip = true;
                            break;
                        case "select" or "hr" or "datalist":
                            skip = true;
                            break;
                    }
                }
                n = NextInTree(n, select, skip);
            }

            var chosen = lastSelected ?? (DisplaySizeIsOne(select) ? firstEnabled : null);
            foreach (var target in contents)
            {
                while (target.FirstChild is { } old) old.Detach();
                if (chosen is null) continue;
                for (var child = chosen.FirstChild; child is not null; child = child.NextSibling)
                    target.AppendChildUnchecked(child.CloneNode(deep: true));
            }
        }
    }

    private static bool IsDisabledOption(Element option, Element select)
    {
        if (option.ReadAttributes.Contains("disabled")) return true;
        return option.Parent is Element { Namespace: Html, TagName: "optgroup" } group && group != select && group.ReadAttributes.Contains("disabled");
    }

    private static bool DisplaySizeIsOne(Element select)
    {
        if (!select.ReadAttributes.TryGetSpan("size", out var size)) return true;
        size = size.Trim();
        if (size.Length > 0 && size[0] == '+') size = size[1..];
        int digits = 0;
        while (digits < size.Length && char.IsAsciiDigit(size[digits])) digits++;
        if (digits == 0) return true;
        if (!int.TryParse(size[..digits], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int value))
            return false; // Overflow means display size > 1.
        return value <= 1; // 0 falls back to default display size 1.
    }

    // Pre-order successor of `node` within `root`, optionally without entering node's children.
    private static Node? NextInTree(Node node, Node root, bool skipChildren)
    {
        if (!skipChildren && node.FirstChild is { } first) return first;
        for (var n = node; n is not null && n != root; n = n.Parent)
            if (n.NextSibling is { } next) return next;
        return null;
    }
}
