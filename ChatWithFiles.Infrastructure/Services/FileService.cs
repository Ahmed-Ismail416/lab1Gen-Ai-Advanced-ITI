using System.Text;
using ChatWithFiles.Application.Interfaces;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using UglyToad.PdfPig;

namespace ChatWithFiles.Infrastructure.Services;

public sealed class FileService : IFileService
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf",
        ".docx",
        ".txt"
    };

    public async Task<string> ExtractTextAsync(Stream fileStream, string fileName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fileStream);

        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ArgumentException("File name cannot be empty.", nameof(fileName));
        }

        var extension = Path.GetExtension(fileName);
        if (!SupportedExtensions.Contains(extension))
        {
            throw new NotSupportedException($"Unsupported file extension '{extension}'. Supported extensions: .pdf, .docx, .txt.");
        }

        await using var memoryStream = new MemoryStream();
        await fileStream.CopyToAsync(memoryStream, cancellationToken);
        memoryStream.Position = 0;

        return extension.ToLowerInvariant() switch
        {
            ".pdf" => ExtractPdfText(memoryStream),
            ".docx" => ExtractDocxText(memoryStream),
            ".txt" => await ExtractTxtTextAsync(memoryStream),
            _ => throw new NotSupportedException($"Unsupported file extension '{extension}'.")
        };
    }

    private static string ExtractPdfText(Stream stream)
    {
        stream.Position = 0;
        using var document = PdfDocument.Open(stream);

        var builder = new StringBuilder();
        foreach (var page in document.GetPages())
        {
            builder.AppendLine(page.Text);
        }

        return builder.ToString().Trim();
    }

    private static string ExtractDocxText(Stream stream)
    {
        stream.Position = 0;
        using var wordDocument = WordprocessingDocument.Open(stream, false);

        var body = wordDocument.MainDocumentPart?.Document?.Body;
        if (body is null)
        {
            return string.Empty;
        }

        var textParts = body.Descendants<Text>()
            .Select(text => text.Text)
            .Where(text => !string.IsNullOrWhiteSpace(text));

        return string.Join(' ', textParts).Trim();
    }

    private static async Task<string> ExtractTxtTextAsync(Stream stream)
    {
        stream.Position = 0;
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        return (await reader.ReadToEndAsync()).Trim();
    }
}
