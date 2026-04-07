namespace ChatWithFiles.API.Contracts;

public sealed record DatabaseIndexResponse(
    string SourceName,
    int RowsProcessed,
    int ChunksIndexed,
    IReadOnlyList<string> Warnings);
