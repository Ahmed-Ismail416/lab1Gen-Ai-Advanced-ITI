using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using ChatWithFiles.Application.Interfaces;
using ChatWithFiles.Application.Models;
using ChatWithFiles.Infrastructure.Options;
using Microsoft.Data.SqlClient;

namespace ChatWithFiles.Infrastructure.Services;

public sealed class SqlServerDataSourceService : IDataSourceService
{
    private static readonly Regex SafeIdentifierRegex = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);
    private static readonly HashSet<string> UnsupportedTextIndexTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "binary",
        "varbinary",
        "image",
        "rowversion",
        "timestamp",
        "hierarchyid",
        "sql_variant"
    };

    private const int MaxFieldTextLength = 2000;

    private readonly SourceDatabaseOptions _options;

    /// <summary>
    /// Initializes the service and validates configuration needed for SQL reads.
    /// </summary>
    /// <remarks>
    /// Flow order:
    /// 1) Runs first when dependency injection creates the service.
    /// 2) Stores the provided options instance.
    /// 3) Stops startup early if no connection string is configured.
    /// </remarks>
    /// <example>
    /// Input: options.ConnectionString = "Server=.;Database=ITI;Trusted_Connection=True;"
    /// Output: Service is ready to execute ReadRowsAsTextAsync and ReadDatabaseTablesAsTextAsync.
    /// </example>
    public SqlServerDataSourceService(SourceDatabaseOptions options)
    {
        _options = options;

        if (string.IsNullOrWhiteSpace(_options.ConnectionString))
        {
            throw new InvalidOperationException(
                "SourceDatabase connection string is required. Configure SourceDatabase:ConnectionString in appsettings.");
        }
    }

    /// <summary>
    /// Reads all user tables from a database and formats each table as text rows for indexing.
    /// </summary>
    /// <remarks>
    /// Flow order:
    /// 1) Validate databaseName and maxRowsPerTable.
    /// 2) Build a connection string that points to the requested database.
    /// 3) Open SQL connection.
    /// 4) Read user tables using ReadUserTablesAsync.
    /// 5) For each table: read supported columns, then read rows as text.
    /// 6) Return one DatabaseTableRows item per table.
    /// </remarks>
    /// <example>
    /// Input: databaseName = "ITI", maxRowsPerTable = 100
    /// Output: [
    ///   { DatabaseName = "ITI", SchemaName = "dbo", TableName = "Student", Rows = ["St_Id: 1 | St_Fname: Ahmed"] },
    ///   { DatabaseName = "ITI", SchemaName = "dbo", TableName = "Instructor", Rows = ["Ins_Id: 1 | Ins_Name: Sara"] }
    /// ]
    /// </example>
    public async Task<IReadOnlyList<DatabaseTableRows>> ReadDatabaseTablesAsTextAsync(
        string databaseName,
        int maxRowsPerTable = 0,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(databaseName))
        {
            throw new ArgumentException("DatabaseName is required.", nameof(databaseName));
        }

        if (maxRowsPerTable < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRowsPerTable), "MaxRowsPerTable cannot be negative.");
        }

        var cleanDatabaseName = databaseName.Trim();
        var connectionString = BuildConnectionStringForDatabase(cleanDatabaseName);

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        var tablePairs = await ReadUserTablesAsync(connection, cancellationToken);
        var result = new List<DatabaseTableRows>(tablePairs.Count);

        foreach (var (schemaName, tableName) in tablePairs)
        {
            var columns = await ReadTableColumnsAsync(connection, schemaName, tableName, cancellationToken);
            if (columns.Count == 0)
            {
                continue;
            }

            var rows = await ReadTableRowsAsTextAsync(
                connection,
                schemaName,
                tableName,
                columns,
                maxRowsPerTable,
                cancellationToken);

            result.Add(new DatabaseTableRows(cleanDatabaseName, schemaName, tableName, columns, rows));
        }

        return result;
    }

    /// <summary>
    /// Reads selected columns from one table and returns row text lines.
    /// </summary>
    /// <remarks>
    /// Flow order:
    /// 1) Validate table name, column list, and maxRows.
    /// 2) Parse schema/table and open SQL connection.
    /// 3) Load metadata and confirm requested columns exist.
    /// 4) Filter unsupported SQL types (for example CLR/UDT, binary).
    /// 5) Execute SELECT TOP query.
    /// 6) Convert each value to text and build "Column: Value" rows.
    /// </remarks>
    /// <example>
    /// Input: tableName = "dbo.Student", columns = ["St_Id", "St_Fname"], maxRows = 2
    /// Output: [
    ///   "St_Id: 1 | St_Fname: Ahmed",
    ///   "St_Id: 2 | St_Fname: Amr"
    /// ]
    /// </example>
    public async Task<IReadOnlyList<string>> ReadRowsAsTextAsync(
        string tableName,
        IReadOnlyList<string> columns,
        int maxRows = 200,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tableName))
        {
            throw new ArgumentException("TableName is required.", nameof(tableName));
        }

        if (columns is null || columns.Count == 0)
        {
            throw new ArgumentException("At least one column is required.", nameof(columns));
        }

        if (maxRows <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRows), "MaxRows must be greater than zero.");
        }

        var cleanColumns = columns
            .Where(column => !string.IsNullOrWhiteSpace(column))
            .Select(column => column.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (cleanColumns.Count == 0)
        {
            throw new ArgumentException("At least one non-empty column is required.", nameof(columns));
        }

        var (schemaName, normalizedTableName) = ParseTableName(tableName.Trim());
        var safeTableName = $"{QuoteFlexibleIdentifier(schemaName)}.{QuoteFlexibleIdentifier(normalizedTableName)}";

        await using var connection = new SqlConnection(_options.ConnectionString);
        await connection.OpenAsync(cancellationToken);

        var tableColumns = await ReadTableColumnInfosAsync(connection, schemaName, normalizedTableName, cancellationToken);
        if (tableColumns.Count == 0)
        {
            throw new ArgumentException($"Table '{schemaName}.{normalizedTableName}' was not found.", nameof(tableName));
        }

        var tableColumnsByName = tableColumns.ToDictionary(column => column.Name, StringComparer.OrdinalIgnoreCase);
        var missingColumns = cleanColumns
            .Where(column => !tableColumnsByName.ContainsKey(column))
            .ToList();

        if (missingColumns.Count > 0)
        {
            throw new ArgumentException($"Unknown columns: {string.Join(", ", missingColumns)}", nameof(columns));
        }

        var supportedColumns = cleanColumns
            .Where(column => tableColumnsByName[column].IsSupported)
            .ToList();

        if (supportedColumns.Count == 0)
        {
            throw new ArgumentException(
                "None of the selected columns are supported for text indexing (SQL CLR/UDT columns require external type assemblies).",
                nameof(columns));
        }

        var projectedColumns = string.Join(", ", supportedColumns.Select(QuoteFlexibleIdentifier));

        await using var command = connection.CreateCommand();
        command.CommandTimeout = Math.Max(1, _options.CommandTimeoutSeconds);
        command.CommandText = $"SELECT TOP (@maxRows) {projectedColumns} FROM {safeTableName};";
        command.Parameters.Add(new SqlParameter("@maxRows", System.Data.SqlDbType.Int) { Value = maxRows });

        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var values = new List<string>(reader.FieldCount);

            for (var index = 0; index < reader.FieldCount; index++)
            {
                if (reader.IsDBNull(index))
                {
                    continue;
                }

                if (!TryReadFieldAsText(reader, index, out var text))
                {
                    continue;
                }

                text = NormalizeFieldText(text);

                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                var columnName = reader.GetName(index);
                values.Add($"{columnName}: {text}");
            }

            if (values.Count > 0)
            {
                rows.Add(string.Join(" | ", values));
            }
        }

        return rows;
    }

    /// <summary>
    /// Returns all non-system tables from the current database connection.
    /// </summary>
    /// <remarks>
    /// Flow order:
    /// 1) Query sys.tables joined with sys.schemas.
    /// 2) Exclude Microsoft-shipped tables.
    /// 3) Return ordered pairs (SchemaName, TableName).
    /// </remarks>
    /// <example>
    /// Input: connection points to ITI database
    /// Output: [("dbo", "Student"), ("dbo", "Instructor"), ("dbo", "Department")]
    /// </example>
    private async Task<List<(string SchemaName, string TableName)>> ReadUserTablesAsync(
        SqlConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandTimeout = Math.Max(1, _options.CommandTimeoutSeconds);
        command.CommandText =
            """
            SELECT s.name AS SchemaName, t.name AS TableName
            FROM sys.tables AS t
            INNER JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            WHERE t.is_ms_shipped = 0
            ORDER BY s.name, t.name;
            """;

        var tables = new List<(string SchemaName, string TableName)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            tables.Add((reader.GetString(0), reader.GetString(1)));
        }

        return tables;
    }

    /// <summary>
    /// Returns only indexable columns for a table.
    /// </summary>
    /// <remarks>
    /// Flow order:
    /// 1) Read full column metadata with ReadTableColumnInfosAsync.
    /// 2) Keep columns where IsSupported is true.
    /// 3) Return column names only.
    /// </remarks>
    /// <example>
    /// Input: schemaName = "dbo", tableName = "Student"
    /// Output: ["St_Id", "St_Fname", "St_Lname", "St_Address"]
    /// </example>
    private async Task<List<string>> ReadTableColumnsAsync(
        SqlConnection connection,
        string schemaName,
        string tableName,
        CancellationToken cancellationToken)
    {
        var columnInfos = await ReadTableColumnInfosAsync(connection, schemaName, tableName, cancellationToken);
        return columnInfos
            .Where(column => column.IsSupported)
            .Select(column => column.Name)
            .ToList();
    }

    /// <summary>
    /// Executes a table query and converts each row into compact text for indexing.
    /// </summary>
    /// <remarks>
    /// Flow order:
    /// 1) Build a safe SELECT statement with optional TOP limit.
    /// 2) Execute query.
    /// 3) For each field: skip null, read safely, normalize text length.
    /// 4) Build row string in format "Column: Value | Column: Value".
    /// 5) Return all row strings.
    /// </remarks>
    /// <example>
    /// Input: tableName = "Student", columns = ["St_Id", "St_Fname"], maxRowsPerTable = 2
    /// Output: ["St_Id: 1 | St_Fname: Ahmed", "St_Id: 2 | St_Fname: Amr"]
    /// </example>
    private async Task<IReadOnlyList<string>> ReadTableRowsAsTextAsync(
        SqlConnection connection,
        string schemaName,
        string tableName,
        IReadOnlyList<string> columns,
        int maxRowsPerTable,
        CancellationToken cancellationToken)
    {
        var projectedColumns = string.Join(", ", columns.Select(QuoteFlexibleIdentifier));
        var safeTableName = $"{QuoteFlexibleIdentifier(schemaName)}.{QuoteFlexibleIdentifier(tableName)}";
        var topClause = maxRowsPerTable > 0 ? "TOP (@maxRows) " : string.Empty;

        await using var command = connection.CreateCommand();
        command.CommandTimeout = Math.Max(1, _options.CommandTimeoutSeconds);
        command.CommandText = $"SELECT {topClause}{projectedColumns} FROM {safeTableName};";

        if (maxRowsPerTable > 0)
        {
            command.Parameters.Add(new SqlParameter("@maxRows", System.Data.SqlDbType.Int) { Value = maxRowsPerTable });
        }

        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var values = new List<string>(reader.FieldCount);
            for (var index = 0; index < reader.FieldCount; index++)
            {
                if (reader.IsDBNull(index))
                {
                    continue;
                }

                if (!TryReadFieldAsText(reader, index, out var text))
                {
                    continue;
                }

                text = NormalizeFieldText(text);

                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                values.Add($"{reader.GetName(index)}: {text}");
            }

            if (values.Count > 0)
            {
                rows.Add(string.Join(" | ", values));
            }
        }

        return rows;
    }

    /// <summary>
    /// Reads column metadata and maps SQL type support flags for indexing.
    /// </summary>
    /// <remarks>
    /// Flow order:
    /// 1) Query sys.columns + sys.types.
    /// 2) For each column, detect assembly type and SQL type name.
    /// 3) Compute IsSupported via IsSupportedTextType.
    /// 4) Return TableColumnInfo list.
    /// </remarks>
    /// <example>
    /// Input: schemaName = "dbo", tableName = "Student"
    /// Output: [
    ///   { Name = "St_Id", IsSupported = true, TypeName = "int" },
    ///   { Name = "Photo", IsSupported = false, TypeName = "varbinary" }
    /// ]
    /// </example>
    private async Task<List<TableColumnInfo>> ReadTableColumnInfosAsync(
        SqlConnection connection,
        string schemaName,
        string tableName,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandTimeout = Math.Max(1, _options.CommandTimeoutSeconds);
        command.CommandText =
            """
            SELECT c.name, ty.is_assembly_type, ty.name
            FROM sys.columns AS c
            INNER JOIN sys.tables AS t ON t.object_id = c.object_id
            INNER JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            INNER JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
            WHERE s.name = @schemaName AND t.name = @tableName
            ORDER BY c.column_id;
            """;

        command.Parameters.Add(new SqlParameter("@schemaName", System.Data.SqlDbType.NVarChar, 128) { Value = schemaName });
        command.Parameters.Add(new SqlParameter("@tableName", System.Data.SqlDbType.NVarChar, 128) { Value = tableName });

        var columns = new List<TableColumnInfo>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var typeName = reader.GetString(2);
            columns.Add(new TableColumnInfo(
                reader.GetString(0),
                IsSupportedTextType(reader.GetBoolean(1), typeName),
                typeName));
        }

        return columns;
    }

    /// <summary>
    /// Safely reads one SQL field as text and skips problematic runtime type cases.
    /// </summary>
    /// <remarks>
    /// Flow order:
    /// 1) Try reader.GetValue(index).
    /// 2) Convert to text via ConvertToText.
    /// 3) If known type-loading/casting exception occurs, return false.
    /// </remarks>
    /// <example>
    /// Input: field value = 42
    /// Output: returns true, text = "42"
    ///
    /// Input: field value needs missing SQL CLR assembly
    /// Output: returns false, text = ""
    /// </example>
    private static bool TryReadFieldAsText(SqlDataReader reader, int index, out string text)
    {
        text = string.Empty;

        try
        {
            var raw = reader.GetValue(index);
            text = ConvertToText(raw);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (TypeLoadException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
        catch (InvalidCastException)
        {
            return false;
        }
    }

    /// <summary>
    /// Decides if a SQL type is eligible for text indexing.
    /// </summary>
    /// <remarks>
    /// Flow order:
    /// 1) Reject assembly-based SQL types immediately.
    /// 2) Reject types from UnsupportedTextIndexTypes.
    /// 3) Accept the remaining types.
    /// </remarks>
    /// <example>
    /// Input: isAssemblyType = false, typeName = "nvarchar"
    /// Output: true
    ///
    /// Input: isAssemblyType = false, typeName = "varbinary"
    /// Output: false
    /// </example>
    private static bool IsSupportedTextType(bool isAssemblyType, string typeName)
    {
        if (isAssemblyType)
        {
            return false;
        }

        return !UnsupportedTextIndexTypes.Contains(typeName);
    }

    /// <summary>
    /// Cleans and truncates field text to keep embedding inputs controlled.
    /// </summary>
    /// <remarks>
    /// Flow order:
    /// 1) Trim whitespace.
    /// 2) If length is within limit, return as is.
    /// 3) Otherwise truncate and append marker.
    /// </remarks>
    /// <example>
    /// Input: "   Ahmed   "
    /// Output: "Ahmed"
    ///
    /// Input: 2500-char string
    /// Output: first 2000 chars + " ...(truncated)"
    /// </example>
    private static string NormalizeFieldText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var trimmed = text.Trim();
        if (trimmed.Length <= MaxFieldTextLength)
        {
            return trimmed;
        }

        return $"{trimmed[..MaxFieldTextLength]} ...(truncated)";
    }

    /// <summary>
    /// Creates a connection string for the requested database using existing server/auth settings.
    /// </summary>
    /// <remarks>
    /// Flow order:
    /// 1) Copy base connection string from configuration.
    /// 2) Replace InitialCatalog with requested databaseName.
    /// 3) Return final connection string.
    /// </remarks>
    /// <example>
    /// Input: base="Server=.;Database=MasterDb;Trusted_Connection=True;", databaseName="ITI"
    /// Output: "Server=.;Database=ITI;Trusted_Connection=True;"
    /// </example>
    private string BuildConnectionStringForDatabase(string databaseName)
    {
        var builder = new SqlConnectionStringBuilder(_options.ConnectionString)
        {
            InitialCatalog = databaseName
        };

        return builder.ConnectionString;
    }

    /// <summary>
    /// Converts SQL runtime values into invariant text for indexable row strings.
    /// </summary>
    /// <remarks>
    /// Flow order:
    /// 1) Handle DateTime/DateTimeOffset with round-trip format.
    /// 2) Handle byte[] as Base64.
    /// 3) Fallback to invariant string conversion.
    /// </remarks>
    /// <example>
    /// Input: DateTime(2026-04-07 12:30:00Z)
    /// Output: "2026-04-07T12:30:00.0000000Z"
    ///
    /// Input: byte[] {1,2,3}
    /// Output: "AQID"
    /// </example>
    private static string ConvertToText(object value)
    {
        return value switch
        {
            DateTime dateTime => dateTime.ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("O", CultureInfo.InvariantCulture),
            byte[] bytes => Convert.ToBase64String(bytes),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
        };
    }

    /// <summary>
    /// Validates and quotes a qualified name in the form Table or Schema.Table.
    /// </summary>
    /// <remarks>
    /// Flow order:
    /// 1) Split incoming name by '.'.
    /// 2) Validate parts count (1 or 2 only).
    /// 3) Quote each part with QuoteIdentifier.
    /// </remarks>
    /// <example>
    /// Input: "dbo.Student"
    /// Output: "[dbo].[Student]"
    /// </example>
    private static string QuoteQualifiedName(string name)
    {
        var parts = name.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is 0 or > 2)
        {
            throw new ArgumentException("TableName must be in the format Table or Schema.Table.", nameof(name));
        }

        return string.Join('.', parts.Select(QuoteIdentifier));
    }

    /// <summary>
    /// Quotes a strict SQL identifier after regex validation.
    /// </summary>
    /// <remarks>
    /// Flow order:
    /// 1) Validate identifier with SafeIdentifierRegex.
    /// 2) Throw if invalid.
    /// 3) Return bracket-quoted identifier.
    /// </remarks>
    /// <example>
    /// Input: "Student"
    /// Output: "[Student]"
    /// </example>
    private static string QuoteIdentifier(string identifier)
    {
        if (!SafeIdentifierRegex.IsMatch(identifier))
        {
            throw new ArgumentException($"Invalid identifier '{identifier}'. Use letters, digits, and underscore only.");
        }

        return $"[{identifier}]";
    }

    /// <summary>
    /// Quotes an identifier while escaping closing brackets to avoid SQL syntax breaks.
    /// </summary>
    /// <remarks>
    /// Flow order:
    /// 1) Validate non-empty identifier.
    /// 2) Escape ']' by replacing with ']]'.
    /// 3) Wrap with '[' and ']'.
    /// </remarks>
    /// <example>
    /// Input: "My]Table"
    /// Output: "[My]]Table]"
    /// </example>
    private static string QuoteFlexibleIdentifier(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            throw new ArgumentException("Identifier cannot be empty.", nameof(identifier));
        }

        return $"[{identifier.Replace("]", "]]", StringComparison.Ordinal)}]";
    }

    /// <summary>
    /// Parses table input into schema/table parts and applies dbo default schema.
    /// </summary>
    /// <remarks>
    /// Flow order:
    /// 1) Split incoming name by '.'.
    /// 2) If one part, map to ("dbo", table).
    /// 3) If two parts, map to (schema, table).
    /// 4) Otherwise throw validation exception.
    /// </remarks>
    /// <example>
    /// Input: "Student"
    /// Output: ("dbo", "Student")
    ///
    /// Input: "sales.Order"
    /// Output: ("sales", "Order")
    /// </example>
    private static (string SchemaName, string TableName) ParseTableName(string tableName)
    {
        var parts = tableName.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length switch
        {
            1 => ("dbo", parts[0]),
            2 => (parts[0], parts[1]),
            _ => throw new ArgumentException("TableName must be in the format Table or Schema.Table.", nameof(tableName))
        };
    }

    private sealed record TableColumnInfo(string Name, bool IsSupported, string TypeName);
}
