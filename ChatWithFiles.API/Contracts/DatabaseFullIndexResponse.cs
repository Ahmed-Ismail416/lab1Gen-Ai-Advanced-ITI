namespace ChatWithFiles.API.Contracts;

public sealed record DatabaseFullIndexResponse(
    string DatabaseName,
    int TablesScanned,
    int TablesIndexed,
    int RowsProcessed,
    int ChunksIndexed,
    IReadOnlyList<string> IndexedSources,
    IReadOnlyList<string> Warnings);
