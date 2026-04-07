namespace ChatWithFiles.Application.Interfaces;

public interface IFileService
{
    Task<string> ExtractTextAsync(Stream fileStream, string fileName, CancellationToken cancellationToken = default);
}
