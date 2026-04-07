using ChatWithFiles.Application.Models;

namespace ChatWithFiles.Application.Interfaces;

public interface IDataSourceService
{
    Task<IReadOnlyList<string>> ReadRowsAsTextAsync(
        string tableName,
        IReadOnlyList<string> columns,
        int maxRows = 200,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DatabaseTableRows>> ReadDatabaseTablesAsTextAsync(
        string databaseName,
        int maxRowsPerTable = 0,
        CancellationToken cancellationToken = default);
}
