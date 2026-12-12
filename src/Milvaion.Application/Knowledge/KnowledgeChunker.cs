namespace Milvaion.Application.Knowledge;

/// <summary>
/// Cuts a text into chunks for a knowledge base: pieces of at most a given length that end at a paragraph, a line, a
/// sentence or a word where they can, each repeating the end of the one before.
/// </summary>
public static class KnowledgeChunker
{
    /// <summary>Smallest chunk size that can be set.</summary>
    public const int MinChunkSize = 200;

    /// <summary>Largest chunk size that can be set.</summary>
    public const int MaxChunkSize = 8000;

    /// <summary>
    /// The chunks of a text. Blank chunks are left out.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="size">Most characters in a chunk.</param>
    /// <param name="overlap">Characters a chunk repeats from the end of the one before; less than half the size.</param>
    public static List<string> Split(string text, int size, int overlap)
    {
        var chunks = new List<string>();

        if (string.IsNullOrWhiteSpace(text))
            return chunks;

        size = Math.Clamp(size, MinChunkSize, MaxChunkSize);
        overlap = Math.Clamp(overlap, 0, size / 2);
        text = Normalize(text);

        var start = 0;

        while (start < text.Length)
        {
            var end = Math.Min(start + size, text.Length);

            if (end < text.Length)
                end = BreakAt(text, start + size / 2, end);

            var chunk = text[start..end].Trim();

            if (chunk.Length > 0)
                chunks.Add(chunk);

            if (end >= text.Length)
                break;

            var next = Math.Max(end - overlap, start + 1);

            // Start at a word, not in the middle of one.
            if (next < end && next > 0 && !char.IsWhiteSpace(text[next - 1]))
            {
                var space = text.IndexOfAny([' ', '\n'], next, end - next);

                next = space < 0 ? end : space + 1;
            }

            start = next;
        }

        return chunks;
    }

    /// <summary>
    /// Where a chunk that may end anywhere from <paramref name="from"/> to <paramref name="to"/> ends best: after a
    /// paragraph, a line, a sentence or a word, in that order; at <paramref name="to"/> when there is none.
    /// </summary>
    private static int BreakAt(string text, int from, int to)
    {
        var span = text.AsSpan(from, to - from);

        var paragraph = span.LastIndexOf("\n\n");

        if (paragraph >= 0)
            return from + paragraph + 2;

        var line = span.LastIndexOf('\n');

        if (line >= 0)
            return from + line + 1;

        for (var i = span.Length - 2; i >= 0; i--)
        {
            if (span[i] is '.' or '!' or '?' or ';' or '。' && char.IsWhiteSpace(span[i + 1]))
                return from + i + 2;
        }

        var space = span.LastIndexOf(' ');

        return space >= 0 ? from + space + 1 : to;
    }

    /// <summary>
    /// The text with one kind of line break, without trailing spaces on lines and with at most one blank line in a row.
    /// </summary>
    public static string Normalize(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var builder = new System.Text.StringBuilder(text.Length);
        var blank = 0;

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();

            if (line.Length == 0)
            {
                if (++blank > 1 || builder.Length == 0)
                    continue;
            }
            else
                blank = 0;

            builder.Append(line).Append('\n');
        }

        return builder.ToString().TrimEnd();
    }
}
