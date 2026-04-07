namespace ChatWithFiles.API.Contracts;

public sealed class DatabaseFullIndexRequest
{
    public string DatabaseName { get; init; } = string.Empty;

    public int MaxRowsPerTable { get; init; } = 0;
}
