using System.Text;

namespace ContainerWorker.Services;

/// <summary>
/// Turns a byte stream that arrives in chunks into UTF-8 lines. A character or line split across two chunks is put
/// back together; <c>\r\n</c> and <c>\n</c> both end a line.
/// </summary>
public sealed class LineSplitter(Action<string> onLine, int maxLineChars = 64 * 1024)
{
    private readonly Decoder _decoder = new UTF8Encoding(false, false).GetDecoder();
    private readonly StringBuilder _line = new();
    private char[] _chars = new char[4096];

    /// <summary>
    /// Adds a chunk of bytes.
    /// </summary>
    public void Append(byte[] buffer, int offset, int count)
    {
        if (count <= 0)
            return;

        var needed = _decoder.GetCharCount(buffer, offset, count, flush: false);

        if (needed > _chars.Length)
            _chars = new char[Math.Max(needed, _chars.Length * 2)];

        var decoded = _decoder.GetChars(buffer, offset, count, _chars, 0, flush: false);

        for (var i = 0; i < decoded; i++)
        {
            var c = _chars[i];

            if (c == '\n')
            {
                Emit();
                continue;
            }

            if (_line.Length < maxLineChars)
                _line.Append(c);
        }
    }

    /// <summary>
    /// Emits what is left as a last line, if anything.
    /// </summary>
    public void Flush()
    {
        var decoded = _decoder.GetChars([], 0, 0, _chars, 0, flush: true);

        for (var i = 0; i < decoded; i++)
            _line.Append(_chars[i]);

        if (_line.Length > 0)
            Emit();
    }

    private void Emit()
    {
        if (_line.Length > 0 && _line[^1] == '\r')
            _line.Length--;

        var text = _line.ToString();
        _line.Clear();
        onLine(text);
    }
}
