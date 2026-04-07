namespace ChatWithFiles.API.Contracts;

public sealed record UploadResponse(
    int FilesProcessed,
    int ChunksIndexed,
    IReadOnlyList<string> IndexedFiles,
    IReadOnlyList<string> SkippedFiles);
