using System.Text;

namespace Milvaion.Application.Interfaces.Files;

/// <summary>
/// Content-Disposition values for downloads.
/// </summary>
public static class FileContentDisposition
{
    /// <summary>
    /// <c>attachment; filename="ascii"; filename*=UTF-8''encoded</c>. Files are always sent as attachments, so a stored HTML
    /// file never runs as a page of the API's origin.
    /// </summary>
    public static string Attachment(string name)
    {
        var fileName = FileKeys.FileNameOf(name);

        if (fileName.Length == 0)
            fileName = "file";

        var ascii = new StringBuilder(fileName.Length);

        foreach (var c in fileName)
            ascii.Append(c is >= ' ' and < (char)127 and not '"' and not '\\' ? c : '_');

        return $"attachment; filename=\"{ascii}\"; filename*=UTF-8''{Uri.EscapeDataString(fileName)}";
    }
}
