using System.Data;
using System.Runtime.InteropServices;
using ChatWithFiles.Application.Interfaces;
using ChatWithFiles.Application.Models;
using ChatWithFiles.Domain.Entities;
using ChatWithFiles.Infrastructure.Options;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace ChatWithFiles.Infrastructure.Services;

public sealed class VectorStoreService : IVectorStoreService
{
    private readonly string _connectionString;
    private readonly string _databaseName;
    private readonly ILogger<VectorStoreService> _logger;

    public VectorStoreService(VectorDatabaseOptions options, ILogger<VectorStoreService> logger)
    {
        _connectionString = string.IsNullOrWhiteSpace(options.ConnectionString)
            ? VectorDatabaseOptions.DefaultConnectionString
            : options.ConnectionString;

        var connectionStringBuilder = new SqlConnectionStringBuilder(_connectionString);
        _databaseName = connectionStringBuilder.InitialCatalog;

        if (string.IsNullOrWhiteSpace(_databaseName))
        {
            throw new InvalidOperationException("VectorDatabase connection string must include a database name.");
        }

        _logger = logger;
        EnsureDatabaseAndSchema(connectionStringBuilder);
    }

    public async Task IndexDocumentChunksAsync(Document document, IReadOnlyList<DocumentChunk> chunks, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(chunks);

        if (chunks.Count == 0)
        {
            return;
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
        foreach (var chunk in chunks)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText =
                """
                UPDATE dbo.DocumentChunks
                SET DocumentId = @documentId,
                    FileName = @fileName,
                    Text = @text,
                    Embedding = @embedding,
                    CreatedAtUtc = @createdAtUtc
                WHERE Id = @id;

                IF @@ROWCOUNT = 0
                BEGIN
                    INSERT INTO dbo.DocumentChunks (Id, DocumentId, FileName, Text, Embedding, CreatedAtUtc)
                    VALUES (@id, @documentId, @fileName, @text, @embedding, @createdAtUtc);
                END
                """;

            command.Parameters.Add(new SqlParameter("@id", SqlDbType.UniqueIdentifier) { Value = chunk.Id });
            command.Parameters.Add(new SqlParameter("@documentId", SqlDbType.UniqueIdentifier) { Value = chunk.DocumentId });
            command.Parameters.Add(new SqlParameter("@fileName", SqlDbType.NVarChar, 260) { Value = document.FileName });
            command.Parameters.Add(new SqlParameter("@text", SqlDbType.NVarChar, -1) { Value = chunk.Text });
            command.Parameters.Add(new SqlParameter("@embedding", SqlDbType.VarBinary, -1) { Value = ToBytes(chunk.Embedding) });
            command.Parameters.Add(new SqlParameter("@createdAtUtc", SqlDbType.DateTime2) { Value = DateTime.UtcNow });

            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        _logger.LogInformation("Indexed {ChunkCount} chunks for source {FileName} into SQL Server vector database.", chunks.Count, document.FileName);
    }

    public async Task<IReadOnlyList<RetrievedChunk>> SearchSimilarChunksAsync(ReadOnlyMemory<float> queryEmbedding, int topK = 3, CancellationToken cancellationToken = default)
    {
        if (topK <= 0)
        {
            topK = 3;
        }

        var records = await ReadAllChunksAsync(cancellationToken);
        if (records.Count == 0)
        {
            return [];
        }

        var scored = new List<(StoredChunk Chunk, double Score)>(records.Count);
        foreach (var record in records)
        {
            var score = CosineSimilarity(queryEmbedding.Span, record.Embedding.Span);
            scored.Add((record, score));
        }

        var selected = scored
            .OrderByDescending(item => item.Score)
            .ThenByDescending(item => item.Chunk.CreatedAtUtc)
            .Take(topK)
            .Select(item => new RetrievedChunk(item.Chunk.Id, item.Chunk.DocumentId, item.Chunk.FileName, item.Chunk.Text))
            .ToList();

        _logger.LogInformation("Retrieved {ChunkCount} chunks from SQL Server vector database.", selected.Count);
        return selected;
    }

    private async Task<List<StoredChunk>> ReadAllChunksAsync(CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT Id, DocumentId, FileName, Text, Embedding, CreatedAtUtc
            FROM dbo.DocumentChunks;
            """;

        var records = new List<StoredChunk>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var id = reader.GetGuid(0);
            var documentId = reader.GetGuid(1);
            var fileName = reader.GetString(2);
            var text = reader.GetString(3);
            var embeddingBytes = (byte[])reader[4];
            var createdAtUtc = reader.GetDateTime(5);

            records.Add(new StoredChunk(
                id,
                documentId,
                fileName,
                text,
                ToEmbedding(embeddingBytes),
                createdAtUtc));
        }

        return records;
    }

    private static byte[] ToBytes(ReadOnlyMemory<float> embedding)
    {
        return MemoryMarshal.AsBytes(embedding.Span).ToArray();
    }

    private static ReadOnlyMemory<float> ToEmbedding(byte[] bytes)
    {
        if (bytes.Length == 0 || bytes.Length % sizeof(float) != 0)
        {
            return ReadOnlyMemory<float>.Empty;
        }

        var floats = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, floats, 0, bytes.Length);
        return floats;
    }

    private static double CosineSimilarity(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        if (left.IsEmpty || right.IsEmpty || left.Length != right.Length)
        {
            return double.MinValue;
        }

        double dot = 0;
        double leftMagnitude = 0;
        double rightMagnitude = 0;

        for (var i = 0; i < left.Length; i++)
        {
            dot += left[i] * right[i];
            leftMagnitude += left[i] * left[i];
            rightMagnitude += right[i] * right[i];
        }

        if (leftMagnitude == 0 || rightMagnitude == 0)
        {
            return double.MinValue;
        }

        return dot / (Math.Sqrt(leftMagnitude) * Math.Sqrt(rightMagnitude));
    }

    private void EnsureDatabaseAndSchema(SqlConnectionStringBuilder connectionStringBuilder)
    {
        var masterConnectionStringBuilder = new SqlConnectionStringBuilder(connectionStringBuilder.ConnectionString)
        {
            InitialCatalog = "master"
        };

        using (var masterConnection = new SqlConnection(masterConnectionStringBuilder.ConnectionString))
        {
            masterConnection.Open();

            using var createDatabaseCommand = masterConnection.CreateCommand();
            createDatabaseCommand.CommandText =
                """
                IF DB_ID(@databaseName) IS NULL
                BEGIN
                    DECLARE @sql NVARCHAR(MAX) = N'CREATE DATABASE ' + QUOTENAME(@databaseName);
                    EXEC(@sql);
                END
                """;

            createDatabaseCommand.Parameters.Add(
                new SqlParameter("@databaseName", SqlDbType.NVarChar, 128) { Value = _databaseName });

            createDatabaseCommand.ExecuteNonQuery();
        }

        EnsureSchema();
    }

    private void EnsureSchema()
    {
        using var connection = new SqlConnection(_connectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText =
            """
            IF OBJECT_ID(N'dbo.DocumentChunks', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.DocumentChunks (
                    Id UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_DocumentChunks PRIMARY KEY,
                    DocumentId UNIQUEIDENTIFIER NOT NULL,
                    FileName NVARCHAR(260) NOT NULL,
                    Text NVARCHAR(MAX) NOT NULL,
                    Embedding VARBINARY(MAX) NOT NULL,
                    CreatedAtUtc DATETIME2 NOT NULL
                );

                CREATE INDEX IX_DocumentChunks_CreatedAtUtc
                ON dbo.DocumentChunks (CreatedAtUtc DESC);
            END
            """;

        command.ExecuteNonQuery();
    }

    private sealed record StoredChunk(
        Guid Id,
        Guid DocumentId,
        string FileName,
        string Text,
        ReadOnlyMemory<float> Embedding,
        DateTime CreatedAtUtc);
}
