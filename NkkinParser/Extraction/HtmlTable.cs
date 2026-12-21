using System.Text;

namespace NkkinParser.Extraction;

/// <summary>
/// A <c>&lt;table&gt;</c> read into a grid of cell texts. <c>rowspan</c> and <c>colspan</c> are
/// expanded, so every row has <see cref="ColumnCount"/> cells and a spanning cell's text repeats in
/// each slot it covers. Nested tables are not read into their parent (each is a table of its own).
/// </summary>
public sealed class HtmlTable
{
    private const int MaxSpan = 1000;
    private const int MaxColumns = 10_000;

    private HtmlTable(Element element, string? caption, IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string>> headerRows,
        IReadOnlyList<IReadOnlyList<string>> rows, int columnCount)
    {
        Element = element;
        Caption = caption;
        Headers = headers;
        HeaderRows = headerRows;
        Rows = rows;
        ColumnCount = columnCount;
    }

    /// <summary>The <c>table</c> element.</summary>
    public Element Element { get; }

    /// <summary>The text of the table's <c>caption</c>, or <see langword="null"/>.</summary>
    public string? Caption { get; }

    /// <summary>
    /// One name per column, from the header rows (the rows of <c>thead</c>, or leading rows made only of
    /// <c>th</c> cells). When several header rows label a column differently, their texts are joined with
    /// a space. Empty when the table has no header row.
    /// </summary>
    public IReadOnlyList<string> Headers { get; }

    /// <summary>The header rows as they are, one list of <see cref="ColumnCount"/> texts per row.</summary>
    public IReadOnlyList<IReadOnlyList<string>> HeaderRows { get; }

    /// <summary>The other rows (<c>tbody</c>, rows directly in the table, then <c>tfoot</c>), each with <see cref="ColumnCount"/> texts.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Rows { get; }

    /// <summary>The number of columns of the widest row.</summary>
    public int ColumnCount { get; }

    /// <summary>
    /// The rows as dictionaries keyed by <see cref="Headers"/>. Columns without a header are named
    /// <c>Column1</c>, <c>Column2</c>…, and a repeated header gets a <c>_2</c>, <c>_3</c>… suffix.
    /// </summary>
    public IReadOnlyList<IReadOnlyDictionary<string, string>> ToDictionaries()
    {
        var keys = new string[ColumnCount];
        var used = new HashSet<string>(StringComparer.Ordinal);
        for (int c = 0; c < ColumnCount; c++)
        {
            string key = c < Headers.Count && Headers[c].Length > 0 ? Headers[c] : $"Column{c + 1}";
            string unique = key;
            for (int n = 2; !used.Add(unique); n++) unique = $"{key}_{n}";
            keys[c] = unique;
        }

        var result = new List<IReadOnlyDictionary<string, string>>(Rows.Count);
        foreach (var row in Rows)
        {
            var dictionary = new Dictionary<string, string>(ColumnCount, StringComparer.Ordinal);
            for (int c = 0; c < ColumnCount; c++) dictionary[keys[c]] = row[c];
            result.Add(dictionary);
        }
        return result;
    }

    /// <summary>The table as CSV (RFC 4180: comma-separated, quoted when needed, CRLF line ends), header rows first.</summary>
    public string ToCsv()
    {
        var sb = new StringBuilder();
        foreach (var row in HeaderRows) AppendCsvRow(sb, row);
        foreach (var row in Rows) AppendCsvRow(sb, row);
        return sb.ToString();
    }

    private static void AppendCsvRow(StringBuilder sb, IReadOnlyList<string> row)
    {
        for (int i = 0; i < row.Count; i++)
        {
            if (i > 0) sb.Append(',');
            var cell = row[i];
            if (cell.AsSpan().IndexOfAny(",\"\r\n") >= 0) sb.Append('"').Append(cell.Replace("\"", "\"\"")).Append('"');
            else sb.Append(cell);
        }
        sb.Append("\r\n");
    }

    /// <summary>Reads <paramref name="table"/> (an HTML <c>table</c> element).</summary>
    /// <exception cref="ArgumentException"><paramref name="table"/> is not a <c>table</c> element.</exception>
    public static HtmlTable Read(Element table)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (table.Namespace != ElementNamespace.Html || table.TagName != "table")
            throw new ArgumentException("The element is not a <table>.", nameof(table));

        string? caption = null;
        var head = new List<Element>();
        var bodyGroups = new List<List<Element>>();
        List<Element>? looseRows = null; // rows directly in the table, between sections
        var foot = new List<Element>();
        for (var child = table.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is not Element { Namespace: ElementNamespace.Html } section) continue;
            switch (section.TagName)
            {
                case "caption":
                    caption ??= section.ToPlainText().Trim();
                    break;
                case "thead":
                    AddRows(section, head);
                    looseRows = null;
                    break;
                case "tfoot":
                    AddRows(section, foot);
                    break;
                case "tbody":
                    var group = new List<Element>();
                    AddRows(section, group);
                    bodyGroups.Add(group);
                    looseRows = null;
                    break;
                case "tr":
                    if (looseRows is null) bodyGroups.Add(looseRows = []);
                    looseRows.Add(section);
                    break;
            }
        }

        // Grids are built per row group, since a rowspan never crosses from one group into the next.
        var headerGrid = BuildGrid(head);
        var bodyGrids = new List<List<string?>>();
        var body = new List<Element>();
        foreach (var group in bodyGroups)
        {
            bodyGrids.AddRange(BuildGrid(group));
            body.AddRange(group);
        }
        var footGrid = BuildGrid(foot);

        // Without a thead, leading rows made only of th cells are the header.
        int leadingHeaderRows = 0;
        if (headerGrid.Count == 0)
        {
            while (leadingHeaderRows < body.Count && body[leadingHeaderRows].Children.Any()
                && body[leadingHeaderRows].Children.All(c => c.TagName == "th"))
                leadingHeaderRows++;
        }

        int columns = 0;
        foreach (var grid in (List<List<string?>>[])[headerGrid, bodyGrids, footGrid])
            foreach (var row in grid) columns = Math.Max(columns, row.Count);

        var headerRows = new List<IReadOnlyList<string>>();
        foreach (var row in headerGrid) headerRows.Add(Pad(row, columns));
        for (int i = 0; i < leadingHeaderRows; i++) headerRows.Add(Pad(bodyGrids[i], columns));

        var rows = new List<IReadOnlyList<string>>();
        for (int i = leadingHeaderRows; i < bodyGrids.Count; i++) rows.Add(Pad(bodyGrids[i], columns));
        foreach (var row in footGrid) rows.Add(Pad(row, columns));

        return new HtmlTable(table, caption, CombineHeaders(headerRows, columns), headerRows, rows, columns);
    }

    private static void AddRows(Element section, List<Element> rows)
    {
        for (var child = section.FirstChild; child is not null; child = child.NextSibling)
            if (child is Element { Namespace: ElementNamespace.Html, TagName: "tr" } row) rows.Add(row);
    }

    private static List<List<string?>> BuildGrid(List<Element> rows)
    {
        var grid = new List<List<string?>>(rows.Count);
        // Active rowspans per column: UntilRow is exclusive (applies while r < UntilRow).
        // O(C) memory and O(R * C) time even for rowspan="0" over large tables.
        var active = new List<(int UntilRow, string Text)>();

        for (int r = 0; r < rows.Count; r++)
        {
            var line = new List<string?>();
            grid.Add(line);
            for (int c = 0; c < active.Count; c++)
            {
                if (active[c].UntilRow > r) Set(line, c, active[c].Text);
            }

            int col = 0;
            for (var child = rows[r].FirstChild; child is not null; child = child.NextSibling)
            {
                if (child is not Element { Namespace: ElementNamespace.Html, TagName: "td" or "th" } cell) continue;
                while (col < line.Count && line[col] is not null) col++;
                if (col >= MaxColumns) break;

                string text = cell.ToPlainText().Trim();
                int colspan = Span(cell, "colspan", 1);
                int rowspan = Span(cell, "rowspan", 1);
                if (cell.GetAttribute("rowspan")?.Trim() == "0") rowspan = rows.Count - r; // to the end of the group
                colspan = Math.Min(colspan, MaxColumns - col);

                int untilRow = Math.Min(rows.Count, r + rowspan);
                if (rowspan > 1 && col + colspan > active.Count)
                {
                    while (active.Count < col + colspan) active.Add((0, string.Empty));
                }

                for (int c = 0; c < colspan; c++)
                {
                    int targetCol = col + c;
                    Set(line, targetCol, text);
                    if (rowspan > 1 && active[targetCol].UntilRow <= r)
                        active[targetCol] = (untilRow, text);
                }
                col += colspan;
            }
        }
        return grid;
    }

    private static void Set(List<string?> line, int column, string text)
    {
        while (line.Count <= column) line.Add(null);
        line[column] ??= text;
    }

    private static int Span(Element cell, string attribute, int fallback)
    {
        var value = cell.GetAttribute(attribute);
        if (value is null) return fallback;
        // Browsers read the leading digits ("3px" is 3) and ignore 0 or junk.
        var span = value.AsSpan().Trim();
        int digits = 0;
        while (digits < span.Length && char.IsAsciiDigit(span[digits])) digits++;
        if (digits == 0 || !int.TryParse(span[..Math.Min(digits, 6)], out int n) || n < 1) return fallback;
        return Math.Min(n, MaxSpan);
    }

    private static string[] Pad(List<string?> row, int columns)
    {
        var result = new string[columns];
        for (int i = 0; i < columns; i++) result[i] = i < row.Count ? row[i] ?? string.Empty : string.Empty;
        return result;
    }

    private static string[] CombineHeaders(List<IReadOnlyList<string>> headerRows, int columns)
    {
        if (headerRows.Count == 0) return [];
        var headers = new string[columns];
        for (int c = 0; c < columns; c++)
        {
            string combined = string.Empty;
            foreach (var row in headerRows)
            {
                var text = row[c];
                if (text.Length == 0 || combined == text || combined.EndsWith(" " + text, StringComparison.Ordinal)) continue;
                combined = combined.Length == 0 ? text : combined + " " + text;
            }
            headers[c] = combined;
        }
        return headers;
    }
}
