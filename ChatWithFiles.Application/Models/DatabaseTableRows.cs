namespace ChatWithFiles.Application.Models;

public sealed record DatabaseTableRows(
    string DatabaseName,
    string SchemaName,
    string TableName,
    IReadOnlyList<string> Columns,
    IReadOnlyList<string> Rows);
