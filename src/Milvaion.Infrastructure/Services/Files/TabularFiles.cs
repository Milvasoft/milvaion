using ClosedXML.Excel;
using Milvaion.Application.Workflows;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Milvaion.Infrastructure.Services.Files;

/// <summary>
/// The rows of a file: its columns and one object per row.
/// </summary>
public sealed record TabularData(string Format, List<string> Columns, List<JsonObject> Rows, int TotalRows, bool Truncated, string Sheet, List<string> Sheets);

/// <summary>
/// Reads CSV, Excel and JSON files into rows and writes rows to them. No storage and no engine: bytes in, bytes out.
/// </summary>
public static partial class TabularFiles
{
    private static readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    static TabularFiles() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>
    /// The format of a file: the one asked for, else its extension, else what its first bytes look like.
    /// </summary>
    public static string DetectFormat(string requested, string fileName, ReadOnlySpan<byte> content)
    {
        if (!string.IsNullOrEmpty(requested) && requested != "auto")
            return requested;

        switch (Path.GetExtension(fileName ?? "").ToLowerInvariant())
        {
            case ".xlsx" or ".xlsm":
                return "xlsx";
            case ".csv" or ".tsv" or ".txt":
                return "csv";
            case ".json":
                return "json";
            case ".xls":
                throw new FormatException("Old Excel files (.xls) cannot be read. Save the file as .xlsx or .csv.");
        }

        // A zip (an xlsx is one) starts with PK\x03\x04.
        if (content.Length >= 4 && content[0] == 0x50 && content[1] == 0x4B && content[2] == 0x03 && content[3] == 0x04)
            return "xlsx";

        foreach (var b in SkipBom(content))
        {
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                continue;

            return b is (byte)'[' or (byte)'{' ? "json" : "csv";
        }

        return "csv";
    }

    /// <summary>
    /// Reads the rows of a file.
    /// </summary>
    /// <exception cref="FormatException">The file is not of its format, or a setting does not fit it.</exception>
    public static TabularData Read(byte[] content, string fileName, WorkflowFileRequest request)
    {
        var format = DetectFormat(request.Format, fileName, content);

        try
        {
            var (columns, rows, sheet, sheets) = format switch
            {
                "xlsx" => ReadExcel(content, request),
                "json" => ReadJson(content),
                _ => ReadCsv(content, request),
            };

            return Limit(format, columns, rows, sheet, sheets, request.MaxRows);
        }
        catch (Exception ex) when (ex is not (FormatException or OperationCanceledException or OutOfMemoryException))
        {
            // A file the readers did not foresee fails the node with a message instead of failing the engine pass.
            throw new FormatException($"The file could not be read as {format}: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Writes rows to a file of a format: the bytes and the columns written.
    /// </summary>
    /// <exception cref="FormatException">The rows or a setting do not fit the format, such as a sheet name Excel refuses.</exception>
    public static (byte[] Content, List<string> Columns) Write(JsonArray rows, string format, WorkflowFileRequest request)
    {
        try
        {
            var columns = request.Columns ?? ColumnsOf(rows);

            // Rows that are lists have no names: their cells are written as they are, under no header unless columns were given.
            var header = request.Columns != null || rows.Any(r => r is JsonObject) ? columns : null;

            if (format == "json")
                return (WriteJson(rows, request.Columns), header ?? []);

            var table = rows.Select(row => Cells(row, columns)).ToList();

            return format switch
            {
                "xlsx" => (WriteExcel(header, table, request.Sheet), header ?? []),
                _ => (WriteCsv(header, table, WorkflowFileNodes.ParseDelimiter(request.Delimiter) ?? ','), header ?? []),
            };
        }
        catch (Exception ex) when (ex is not (FormatException or OperationCanceledException or OutOfMemoryException))
        {
            throw new FormatException($"The rows could not be written as {format}: {ex.Message}", ex);
        }
    }

    /// <summary>The content type of a format.</summary>
    public static string ContentTypeOf(string format) => format switch
    {
        "xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "json" => "application/json",
        _ => "text/csv",
    };

    /// <summary>
    /// A file name with the extension of the format: <c>report.v2</c> becomes <c>report.v2.csv</c>. A name that ends in the
    /// extension of another format this node writes (<c>report.csv</c> written as xlsx) has it replaced.
    /// </summary>
    public static string FileNameFor(string name, string format)
    {
        name = string.IsNullOrWhiteSpace(name) ? "export" : name.Trim();

        if (name.EndsWith("." + format, StringComparison.OrdinalIgnoreCase))
            return name;

        var extension = Path.GetExtension(name).TrimStart('.');

        if (extension.Length > 0 && WorkflowFileNodes.WriteFormats.Contains(extension.ToLowerInvariant()))
            name = name[..^(extension.Length + 1)];

        return name + "." + format;
    }

    #region CSV

    private static (List<string>, List<JsonObject>, string, List<string>) ReadCsv(byte[] content, WorkflowFileRequest request)
    {
        var text = Decode(content);

        // The separator is guessed from the first line that is read, not from a title line above the table.
        var delimiter = WorkflowFileNodes.ParseDelimiter(request.Delimiter) ?? GuessDelimiter(text.AsSpan(StartAfterLines(text, request.SkipRows)));
        var records = ParseCsv(text, delimiter).Skip(request.SkipRows).ToList();

        // Lines with no cells at all (a trailing empty line) are not rows.
        records.RemoveAll(r => r.Count == 1 && r[0].Length == 0);

        if (records.Count == 0)
            return ([], [], null, null);

        var width = records.Max(r => r.Count);
        var columns = request.HasHeader ? Names(records[0], width) : Names([], width);
        var data = request.HasHeader ? records.Skip(1) : records;

        var rows = data.Select(record =>
        {
            var row = new JsonObject();

            for (var i = 0; i < columns.Count; i++)
                row[columns[i]] = Value(i < record.Count ? record[i] : null, request.InferTypes);

            return row;
        }).ToList();

        return (columns, rows, null, null);
    }

    /// <summary>
    /// Splits CSV text into records (RFC 4180): quoted cells may hold the separator, line breaks and doubled quotes.
    /// </summary>
    public static IEnumerable<List<string>> ParseCsv(string text, char delimiter)
    {
        var record = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        var i = 0;

        while (i < text.Length)
        {
            var c = text[i];

            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        cell.Append('"');
                        i += 2;
                        continue;
                    }

                    quoted = false;
                }
                else
                    cell.Append(c);

                i++;
                continue;
            }

            if (c == '"' && cell.Length == 0)
                quoted = true;
            else if (c == delimiter)
            {
                record.Add(cell.ToString());
                cell.Clear();
            }
            else if (c is '\r' or '\n')
            {
                record.Add(cell.ToString());
                cell.Clear();

                yield return record;

                record = [];

                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
            }
            else
                cell.Append(c);

            i++;
        }

        if (cell.Length > 0 || record.Count > 0)
        {
            record.Add(cell.ToString());

            yield return record;
        }
    }

    // Where the text starts after a number of records: line breaks inside quoted cells do not end one, as in ParseCsv.
    private static int StartAfterLines(string text, int lines)
    {
        var quoted = false;
        var i = 0;

        for (; i < text.Length && lines > 0; i++)
        {
            var c = text[i];

            if (c == '"')
                quoted = !quoted;
            else if (!quoted && c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    i++;

                lines--;
            }
        }

        return i;
    }

    private static char GuessDelimiter(ReadOnlySpan<char> text)
    {
        var firstLine = text;
        var end = firstLine.IndexOfAny('\r', '\n');

        if (end >= 0)
            firstLine = firstLine[..end];

        char[] candidates = [',', ';', '\t', '|'];
        var best = ',';
        var bestCount = 0;

        foreach (var candidate in candidates)
        {
            var count = 0;
            var quoted = false;

            foreach (var c in firstLine)
            {
                if (c == '"')
                    quoted = !quoted;
                else if (c == candidate && !quoted)
                    count++;
            }

            if (count > bestCount)
            {
                best = candidate;
                bestCount = count;
            }
        }

        return best;
    }

    private static byte[] WriteCsv(List<string> header, List<List<JsonNode>> table, char delimiter)
    {
        var text = new StringBuilder();

        void Line(IEnumerable<string> cells) => text.Append(string.Join(delimiter, cells.Select(c => Quote(c, delimiter)))).Append("\r\n");

        if (header != null)
            Line(header.Select(NoFormula));

        foreach (var row in table)
            Line(row.Select(cell => cell is JsonValue value && value.GetValueKind() == JsonValueKind.String ? NoFormula(value.GetValue<string>()) : CellText(cell)));

        // With a BOM, Excel opens Turkish and other non-ASCII text correctly.
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    /// <summary>
    /// Text of a CSV cell that a spreadsheet would run as a formula (it starts with = + - @, a tab or a carriage return)
    /// gets a leading apostrophe, so a value such as <c>=HYPERLINK(...)</c> from an API opens as text. Numbers are
    /// written as numbers and are not changed.
    /// </summary>
    public static string NoFormula(string text)
        => !string.IsNullOrEmpty(text) && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + text : text;

    private static string Quote(string cell, char delimiter)
    {
        cell ??= "";

        return cell.IndexOfAny([delimiter, '"', '\r', '\n']) >= 0 || cell.StartsWith(' ') || cell.EndsWith(' ')
            ? "\"" + cell.Replace("\"", "\"\"") + "\""
            : cell;
    }

    // UTF-8 (with or without a BOM) or UTF-16 with a BOM; otherwise Windows-1254, how Excel in Turkish saves CSV.
    private static string Decode(byte[] content)
    {
        if (content.Length >= 2 && (content[0] == 0xFF && content[1] == 0xFE || content[0] == 0xFE && content[1] == 0xFF))
            return new StreamReader(new MemoryStream(content), Encoding.Unicode, detectEncodingFromByteOrderMarks: true).ReadToEnd();

        var body = SkipBom(content);

        try
        {
            return _strictUtf8.GetString(body);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(1254).GetString(body);
        }
    }

    private static ReadOnlySpan<byte> SkipBom(ReadOnlySpan<byte> content)
        => content.Length >= 3 && content[0] == 0xEF && content[1] == 0xBB && content[2] == 0xBF ? content[3..] : content;

    #endregion

    #region Excel

    private static (List<string>, List<JsonObject>, string, List<string>) ReadExcel(byte[] content, WorkflowFileRequest request)
    {
        XLWorkbook workbook;

        try
        {
            workbook = new XLWorkbook(new MemoryStream(content));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new FormatException("The file is not an Excel (.xlsx) workbook that can be read: " + ex.Message, ex);
        }

        using (workbook)
        {
            var sheets = workbook.Worksheets.Select(w => w.Name).ToList();
            var sheet = PickSheet(workbook, request.Sheet, sheets);
            var used = sheet.RangeUsed();

            if (used == null)
                return ([], [], sheet.Name, sheets);

            var firstColumn = used.FirstColumn().ColumnNumber();
            var lastColumn = used.LastColumn().ColumnNumber();
            var firstRow = used.FirstRow().RowNumber() + request.SkipRows;
            var lastRow = used.LastRow().RowNumber();

            if (firstRow > lastRow)
                return ([], [], sheet.Name, sheets);

            var width = lastColumn - firstColumn + 1;

            var columns = request.HasHeader
                ? Names([.. Enumerable.Range(firstColumn, width).Select(c => sheet.Cell(firstRow, c).GetFormattedString())], width)
                : Names([], width);

            var rows = new List<JsonObject>();

            // Rows are read past the most a result returns only to count them.
            for (var r = request.HasHeader ? firstRow + 1 : firstRow; r <= lastRow; r++)
            {
                var row = new JsonObject();
                var empty = true;

                for (var c = 0; c < width; c++)
                {
                    var value = CellValue(sheet.Cell(r, firstColumn + c), request.InferTypes);

                    empty &= value == null;
                    row[columns[c]] = value;
                }

                if (!empty)
                    rows.Add(row);
            }

            return (columns, rows, sheet.Name, sheets);
        }
    }

    private static IXLWorksheet PickSheet(XLWorkbook workbook, string requested, List<string> sheets)
    {
        if (string.IsNullOrWhiteSpace(requested))
            return workbook.Worksheet(1);

        if (workbook.TryGetWorksheet(requested.Trim(), out var named))
            return named;

        if (int.TryParse(requested, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= 1 && number <= sheets.Count)
            return workbook.Worksheet(number);

        throw new FormatException($"Config.sheet: The workbook has no sheet '{requested}'. Its sheets: {string.Join(", ", sheets)}.");
    }

    private static JsonNode CellValue(IXLCell cell, bool inferTypes)
    {
        if (cell.IsEmpty())
            return null;

        if (!inferTypes)
            return JsonValue.Create(cell.GetFormattedString());

        var value = cell.Value;

        return value.Type switch
        {
            XLDataType.Number => JsonValue.Create(ToDecimal(value.GetNumber())),
            XLDataType.Boolean => JsonValue.Create(value.GetBoolean()),
            XLDataType.DateTime => JsonValue.Create(value.GetDateTime() is var date && date.TimeOfDay == TimeSpan.Zero ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : date.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)),
            XLDataType.TimeSpan => JsonValue.Create(value.GetTimeSpan().ToString("c", CultureInfo.InvariantCulture)),
            XLDataType.Error => null,
            _ => cell.GetFormattedString() is { Length: > 0 } text ? JsonValue.Create(text) : null,
        };
    }

    private static byte[] WriteExcel(List<string> header, List<List<JsonNode>> table, string sheetName)
    {
        using var workbook = new XLWorkbook();

        if (WorkflowFileNodes.SheetNameProblem(sheetName) is { } problem)
            throw new FormatException("Config.sheet: " + problem);

        var name = string.IsNullOrWhiteSpace(sheetName) ? "Sheet1" : sheetName.Trim();
        var sheet = workbook.AddWorksheet(name);
        var row = 1;

        if (header != null)
        {
            for (var c = 0; c < header.Count; c++)
                SetCell(sheet.Cell(row, c + 1), CheckLength(header[c], row, c));

            sheet.Row(row).Style.Font.Bold = true;
            sheet.SheetView.FreezeRows(1);
            row++;
        }

        foreach (var cells in table)
        {
            for (var c = 0; c < cells.Count; c++)
                SetCell(sheet.Cell(row, c + 1), ExcelValue(cells[c], row, c));

            row++;
        }

        // Fitting the widths reads every cell; on large sheets only the first rows count.
        if (row > 1)
            sheet.Columns().AdjustToContents(1, Math.Min(row - 1, 500));

        using var output = new MemoryStream();

        workbook.SaveAs(output);

        return output.ToArray();
    }

    private static XLCellValue ExcelValue(JsonNode node, int row, int column) => node switch
    {
        null => Blank.Value,
        JsonValue value when value.GetValueKind() == JsonValueKind.Number => value.TryGetValue<double>(out var number) ? number : value.ToJsonString(),
        JsonValue value when value.GetValueKind() is JsonValueKind.True or JsonValueKind.False => value.GetValue<bool>(),
        JsonValue value when value.GetValueKind() == JsonValueKind.String => CheckLength(value.GetValue<string>(), row, column),
        _ => CheckLength(node.ToJsonString(), row, column),
    };

    // Text that Excel would take for a formula if someone edits the cell is marked as text with Excel's own quote
    // prefix; the value itself is not changed. A text cell of an xlsx is never run as a formula when the file opens.
    private static void SetCell(IXLCell cell, XLCellValue value)
    {
        cell.Value = value;

        if (value.IsText && NoFormula(value.GetText()) is var text && text.Length != value.GetText().Length)
            cell.Style.IncludeQuotePrefix = true;
    }

    private static string CheckLength(string text, int row, int column)
        => text?.Length > WorkflowFileNodes.MaxExcelCellLength
            ? throw new FormatException($"Row {row}, column {column + 1}: The text is {text.Length} characters; an Excel cell holds at most {WorkflowFileNodes.MaxExcelCellLength}. Shorten it or write CSV or JSON.")
            : text;

    #endregion

    #region JSON

    private static (List<string>, List<JsonObject>, string, List<string>) ReadJson(byte[] content)
    {
        JsonNode root;

        try
        {
            root = JsonNode.Parse(SkipBom(content));
        }
        catch (JsonException ex)
        {
            throw new FormatException("The file is not valid JSON: " + ex.Message, ex);
        }

        // An object that wraps the list (rows, items, data, results) is read for the list.
        if (root is JsonObject wrapper && new[] { "rows", "items", "data", "results", "records" }.Select(k => wrapper[k]).OfType<JsonArray>().FirstOrDefault() is { } inner)
            root = inner;

        var list = root as JsonArray ?? [root?.DeepClone()];
        var rows = list.Select(item => item is JsonObject obj ? (JsonObject)obj.DeepClone() : new JsonObject { ["value"] = item?.DeepClone() }).ToList();

        // The columns are found by walking the rows: putting them in a JsonArray would give them a parent, and the result
        // that lists them later could not take them.
        return (ColumnsOf(rows), rows, null, null);
    }

    private static readonly JsonSerializerOptions _jsonWrite = new()
    {
        WriteIndented = true,

        // Turkish and other non-ASCII letters, '+' and quotes stay as they are; the file is UTF-8, not HTML.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // With columns, each row holds those properties in that order (a missing one is null); a row that is a list gets its
    // cells named by position. Without columns the rows are written as they are.
    private static byte[] WriteJson(JsonArray rows, List<string> columns)
    {
        var output = rows;

        if (columns != null)
        {
            output = [.. rows.Select(row => (JsonNode)(row switch
            {
                JsonObject obj => new JsonObject(columns.Select(c => KeyValuePair.Create(c, obj[c]?.DeepClone()))),
                JsonArray array => new JsonObject(columns.Select((c, i) => KeyValuePair.Create(c, i < array.Count ? array[i]?.DeepClone() : null))),
                _ => row?.DeepClone(),
            }))];
        }

        return Encoding.UTF8.GetBytes(output.ToJsonString(_jsonWrite));
    }

    #endregion

    private static TabularData Limit(string format, List<string> columns, List<JsonObject> rows, string sheet, List<string> sheets, int maxRows)
    {
        var kept = new List<JsonObject>();
        var size = 0;

        foreach (var row in rows)
        {
            if (kept.Count >= maxRows)
                break;

            // A row is counted with its separator; the rest of the result is small beside the rows.
            size += Encoding.UTF8.GetByteCount(row.ToJsonString()) + 1;

            if (size > WorkflowFileNodes.MaxResultBytes)
                break;

            kept.Add(row);
        }

        return new TabularData(format, columns, kept, rows.Count, kept.Count < rows.Count, sheet, sheets);
    }

    // Header cells as column names: an empty one is columnN, a repeated one gets _2, _3.
    private static List<string> Names(List<string> header, int width)
    {
        var names = new List<string>(width);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < width; i++)
        {
            var name = i < header.Count ? Whitespace().Replace(header[i] ?? "", " ").Trim() : "";

            if (name.Length == 0)
                name = $"column{i + 1}";

            var unique = name;

            for (var n = 2; !seen.Add(unique); n++)
                unique = $"{name}_{n}";

            names.Add(unique);
        }

        return names;
    }

    private static JsonNode Value(string text, bool inferTypes)
    {
        if (string.IsNullOrEmpty(text))
            return null;

        if (!inferTypes)
            return JsonValue.Create(text);

        var trimmed = text.Trim();

        if (trimmed.Equals("true", StringComparison.OrdinalIgnoreCase))
            return JsonValue.Create(true);

        if (trimmed.Equals("false", StringComparison.OrdinalIgnoreCase))
            return JsonValue.Create(false);

        // Plain numbers only: "007" and "+90 555" stay text, so ids and phone numbers keep their form.
        if (PlainNumber().IsMatch(trimmed) && decimal.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            return JsonValue.Create(number);

        return JsonValue.Create(text);
    }

    // Through the shortest text that reads back as the same double: a cell of 9.99 is 9.99, not 9.990000000000000213.
    private static decimal ToDecimal(double number)
        => decimal.TryParse(number.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;

    private static List<string> ColumnsOf(IEnumerable<JsonNode> rows)
    {
        var columns = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var row in rows.OfType<JsonObject>())
            foreach (var (name, _) in row)
                if (seen.Add(name))
                    columns.Add(name);

        return columns;
    }

    private static List<JsonNode> Cells(JsonNode row, List<string> columns) => row switch
    {
        JsonObject obj => [.. columns.Select(c => obj[c])],
        JsonArray array => [.. array],
        _ => [row],
    };

    private static string CellText(JsonNode node) => node switch
    {
        null => "",
        JsonValue value when value.GetValueKind() == JsonValueKind.String => value.GetValue<string>(),
        JsonValue value => value.ToJsonString(),
        _ => node.ToJsonString(),
    };

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"^-?(0|[1-9]\d{0,27})(\.\d+)?([eE][-+]?\d+)?$")]
    private static partial Regex PlainNumber();
}
