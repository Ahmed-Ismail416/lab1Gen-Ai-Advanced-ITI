using ChatWithFiles.API.Contracts;
using ChatWithFiles.Application.Interfaces;
using ChatWithFiles.Domain.Entities;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.Mvc;
using System.IO;
using System.Text;

namespace ChatWithFiles.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class UploadController : ControllerBase
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf",
        ".docx",
        ".txt"
    };

    private readonly IFileService _fileService;
    private readonly IDataSourceService _dataSourceService;
    private readonly IChunkService _chunkService;
    private readonly IEmbeddingService _embeddingService;
    private readonly IVectorStoreService _vectorStoreService;

    public UploadController(
        IFileService fileService,
        IDataSourceService dataSourceService,
        IChunkService chunkService,
        IEmbeddingService embeddingService,
        IVectorStoreService vectorStoreService)
    {
        _fileService = fileService;
        _dataSourceService = dataSourceService;
        _chunkService = chunkService;
        _embeddingService = embeddingService;
        _vectorStoreService = vectorStoreService;
    }

    [HttpPost]
    [Consumes("multipart/form-data")]
    [ProducesResponseType(typeof(UploadResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<UploadResponse>> Upload([FromForm] List<IFormFile> files, CancellationToken cancellationToken)
    {
        if (files is null || files.Count == 0)
        {
            return BadRequest("At least one file is required.");
        }

        var indexedFiles = new List<string>();
        var skippedFiles = new List<string>();
        var totalChunks = 0;

        foreach (var file in files)
        {
            if (file.Length == 0)
            {
                skippedFiles.Add($"{file.FileName} (empty file)");
                continue;
            }

            var extension = Path.GetExtension(file.FileName);
            if (!SupportedExtensions.Contains(extension))
            {
                skippedFiles.Add($"{file.FileName} (unsupported extension)");
                continue;
            }

            await using var stream = file.OpenReadStream();
            var content = await _fileService.ExtractTextAsync(stream, file.FileName, cancellationToken);
            if (string.IsNullOrWhiteSpace(content))
            {
                skippedFiles.Add($"{file.FileName} (no extractable text)");
                continue;
            }

            var indexedChunks = await IndexContentAsync(file.FileName, content, cancellationToken);
            if (indexedChunks == 0)
            {
                skippedFiles.Add($"{file.FileName} (no chunks generated)");
                continue;
            }

            indexedFiles.Add(file.FileName);
            totalChunks += indexedChunks;
        }

        var response = new UploadResponse(indexedFiles.Count, totalChunks, indexedFiles, skippedFiles);
        return Ok(response);
    }

    [HttpPost("database")]
    [ProducesResponseType(typeof(DatabaseIndexResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<DatabaseIndexResponse>> IndexDatabaseData([FromBody] DatabaseIndexRequest request, CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return BadRequest("Request body is required.");
        }

        if (string.IsNullOrWhiteSpace(request.TableName))
        {
            return BadRequest("TableName is required.");
        }

        var columns = request.Columns
            .Where(column => !string.IsNullOrWhiteSpace(column))
            .Select(column => column.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (columns.Count == 0)
        {
            return BadRequest("At least one column is required.");
        }

        var maxRows = request.MaxRows <= 0 ? 200 : Math.Min(request.MaxRows, 5000);
        IReadOnlyList<string> rows;

        try
        {
            rows = await _dataSourceService.ReadRowsAsTextAsync(request.TableName, columns, maxRows, cancellationToken);
        }
        catch (ArgumentException exception)
        {
            return BadRequest(exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(exception.Message);
        }
        catch (SqlException exception)
        {
            return BadRequest($"Unable to read SQL Server data: {exception.Message}");
        }
        catch (FileNotFoundException exception)
        {
            return BadRequest($"Unable to read SQL Server data type assembly: {exception.Message}");
        }
        catch (TypeLoadException exception)
        {
            return BadRequest($"Unable to map SQL Server data type: {exception.Message}");
        }

        var sourceName = ResolveSourceName(request.SourceName, request.TableName);

        if (rows.Count == 0)
        {
            return Ok(new DatabaseIndexResponse(sourceName, 0, 0, ["No rows were returned from SQL Server."]));
        }

        var contentBuilder = new StringBuilder();
        for (var index = 0; index < rows.Count; index++)
        {
            contentBuilder.AppendLine($"Row {index + 1}: {rows[index]}");
        }

        var chunksIndexed = await IndexContentAsync(sourceName, contentBuilder.ToString(), cancellationToken);

        var warnings = chunksIndexed == 0
            ? (IReadOnlyList<string>)["Rows were loaded but no chunks were generated."]
            : [];

        return Ok(new DatabaseIndexResponse(sourceName, rows.Count, chunksIndexed, warnings));
    }

    [HttpPost("database/full")]
    [ProducesResponseType(typeof(DatabaseFullIndexResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<DatabaseFullIndexResponse>> IndexFullDatabase(
        [FromBody] DatabaseFullIndexRequest request,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.DatabaseName))
        {
            return BadRequest("DatabaseName is required.");
        }

        var maxRowsPerTable = request.MaxRowsPerTable < 0
            ? 0
            : request.MaxRowsPerTable;

        IReadOnlyList<ChatWithFiles.Application.Models.DatabaseTableRows> tables;
        try
        {
            tables = await _dataSourceService.ReadDatabaseTablesAsTextAsync(
                request.DatabaseName,
                maxRowsPerTable,
                cancellationToken);
        }
        catch (ArgumentException exception)
        {
            return BadRequest(exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(exception.Message);
        }
        catch (SqlException exception)
        {
            return BadRequest($"Unable to read SQL Server data: {exception.Message}");
        }
        catch (FileNotFoundException exception)
        {
            return BadRequest($"Unable to read SQL Server data type assembly: {exception.Message}");
        }
        catch (TypeLoadException exception)
        {
            return BadRequest($"Unable to map SQL Server data type: {exception.Message}");
        }

        if (tables.Count == 0)
        {
            return Ok(new DatabaseFullIndexResponse(
                request.DatabaseName.Trim(),
                0,
                0,
                0,
                0,
                [],
                ["No user tables were found in this database."]));
        }

        var warnings = new List<string>();
        var indexedSources = new List<string>();
        var rowsProcessed = 0;
        var chunksIndexed = 0;
        var tablesIndexed = 0;

        foreach (var table in tables)
        {
            rowsProcessed += table.Rows.Count;

            if (table.Rows.Count == 0)
            {
                warnings.Add($"{table.SchemaName}.{table.TableName}: no rows to index.");
                continue;
            }

            var sourceName = $"sql:{table.DatabaseName}.{table.SchemaName}.{table.TableName}";
            var contentBuilder = new StringBuilder();
            for (var index = 0; index < table.Rows.Count; index++)
            {
                contentBuilder.AppendLine($"Row {index + 1}: {table.Rows[index]}");
            }

            var indexedChunkCount = await IndexContentAsync(sourceName, contentBuilder.ToString(), cancellationToken);
            if (indexedChunkCount == 0)
            {
                warnings.Add($"{table.SchemaName}.{table.TableName}: no chunks generated.");
                continue;
            }

            chunksIndexed += indexedChunkCount;
            tablesIndexed++;
            indexedSources.Add(sourceName);
        }

        if (indexedSources.Count == 0)
        {
            warnings.Add("Tables were discovered but no data was indexed.");
        }

        return Ok(new DatabaseFullIndexResponse(
            request.DatabaseName.Trim(),
            tables.Count,
            tablesIndexed,
            rowsProcessed,
            chunksIndexed,
            indexedSources,
            warnings));
    }

    private async Task<int> IndexContentAsync(string sourceName, string content, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return 0;
        }

        var document = new Document
        {
            FileName = NormalizeSourceName(sourceName),
            Content = content
        };

        var chunkTexts = _chunkService.SplitIntoChunks(content);
        if (chunkTexts.Count == 0)
        {
            return 0;
        }

        var chunks = new List<DocumentChunk>(chunkTexts.Count);
        foreach (var chunkText in chunkTexts)
        {
            var embedding = await _embeddingService.GenerateEmbeddingAsync(chunkText, cancellationToken);
            chunks.Add(new DocumentChunk
            {
                DocumentId = document.Id,
                Text = chunkText,
                Embedding = embedding
            });
        }

        await _vectorStoreService.IndexDocumentChunksAsync(document, chunks, cancellationToken);
        return chunks.Count;
    }

    private static string ResolveSourceName(string sourceName, string tableName)
    {
        if (!string.IsNullOrWhiteSpace(sourceName))
        {
            return sourceName.Trim();
        }

        return $"sql:{tableName.Trim()}";
    }

    private static string NormalizeSourceName(string sourceName)
    {
        if (string.IsNullOrWhiteSpace(sourceName))
        {
            return "unknown-source";
        }

        var trimmed = sourceName.Trim();
        return trimmed.Length <= 260 ? trimmed : trimmed[..260];
    }
}
