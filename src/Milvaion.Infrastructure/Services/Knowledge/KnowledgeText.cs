using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Milvaion.Infrastructure.Services.Knowledge;

/// <summary>
/// Reads the text of a file for a knowledge base: plain text, Markdown, CSV, JSON, HTML, Excel, Word and PDF.
/// </summary>
public static partial class KnowledgeText
{
    /// <summary>Extensions of the files whose text can be read.</summary>
    public static readonly string[] Extensions = [".txt", ".md", ".markdown", ".csv", ".tsv", ".json", ".html", ".htm", ".xml", ".xlsx", ".xlsm", ".docx", ".pdf"];

    /// <summary>
    /// The text of a file.
    /// </summary>
    /// <exception cref="FormatException">The file is of a kind that cannot be read, or it is damaged.</exception>
    public static string Extract(byte[] content, string fileName)
    {
        var extension = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();

        try
        {
            return extension switch
            {
                ".pdf" => Pdf(content),
                ".docx" => Word(content),
                ".xlsx" or ".xlsm" => Excel(content),
                ".html" or ".htm" => Html(Decode(content)),
                "" or ".txt" or ".md" or ".markdown" or ".csv" or ".tsv" or ".json" or ".xml" or ".log" => Decode(content),
                _ => throw new FormatException($"Text cannot be read from {extension} files. Use one of: {string.Join(", ", Extensions)}."),
            };
        }
        catch (Exception ex) when (ex is not FormatException)
        {
            throw new FormatException($"{fileName} could not be read: {ex.Message}", ex);
        }
    }

    private static string Decode(byte[] content)
    {
        using var reader = new StreamReader(new MemoryStream(content), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

        return reader.ReadToEnd();
    }

    private static string Pdf(byte[] content)
    {
        using var document = UglyToad.PdfPig.PdfDocument.Open(content);
        var builder = new StringBuilder();

        foreach (var page in document.GetPages())
        {
            var text = UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor.ContentOrderTextExtractor.GetText(page);

            builder.AppendLine(text).AppendLine();
        }

        var result = builder.ToString();

        return string.IsNullOrWhiteSpace(result)
            ? throw new FormatException("The PDF has no text; a scanned PDF needs to be put through text recognition (OCR) first.")
            : result;
    }

    private static string Word(byte[] content)
    {
        using var stream = new MemoryStream(content);
        using var document = WordprocessingDocument.Open(stream, false);
        var body = document.MainDocumentPart?.Document?.Body;

        if (body == null)
            return string.Empty;

        var builder = new StringBuilder();

        foreach (var paragraph in body.Descendants<DocumentFormat.OpenXml.Wordprocessing.Paragraph>())
            builder.AppendLine(paragraph.InnerText);

        return builder.ToString();
    }

    private static string Excel(byte[] content)
    {
        using var stream = new MemoryStream(content);
        using var workbook = new XLWorkbook(stream);
        var builder = new StringBuilder();

        foreach (var sheet in workbook.Worksheets)
        {
            builder.Append("# ").AppendLine(sheet.Name);

            foreach (var row in sheet.RowsUsed())
                builder.AppendLine(string.Join('\t', row.CellsUsed(XLCellsUsedOptions.Contents).Select(c => c.GetFormattedString())));

            builder.AppendLine();
        }

        return builder.ToString();
    }

    private static string Html(string html)
    {
        var text = HiddenRegex().Replace(html, " ");

        text = BlockRegex().Replace(text, "\n");
        text = TagRegex().Replace(text, string.Empty);

        return WebUtility.HtmlDecode(text);
    }

    [GeneratedRegex(@"<(script|style|noscript|head)[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HiddenRegex();

    [GeneratedRegex(@"<\s*(br|/p|/div|/li|/h[1-6]|/tr|/section|/article)[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();
}
