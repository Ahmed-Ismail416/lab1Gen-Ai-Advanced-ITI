namespace ChatWithFiles.API.Contracts;

public sealed class DatabaseIndexRequest
{
    public string TableName { get; init; } = string.Empty;

    public IReadOnlyList<string> Columns { get; init; } = [];

    public int MaxRows { get; init; } = 200;

    public string SourceName { get; init; } = string.Empty;
}
