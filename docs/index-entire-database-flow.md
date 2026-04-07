# Index Entire Database - End-to-End Flow

## Purpose

This document explains exactly what was implemented for the **Index Entire Database** feature, how data flows through the system, and why some safeguards were added.

The goal is:

- Send only a database name (example: `ITI`)
- Automatically scan all user tables
- Read rows as text
- Chunk + embed + store in vector DB
- Ask questions over indexed DB data just like uploaded files

## Main Endpoint

- `POST /api/upload/database/full`

Request body:

```json
{
  "databaseName": "ITI",
  "maxRowsPerTable": 0
}
```

Notes:

- `maxRowsPerTable = 0` means no explicit TOP limit per table.
- Positive value means `TOP (@maxRows)` per table.

Response body (example):

```json
{
  "databaseName": "ITI",
  "tablesScanned": 20,
  "tablesIndexed": 13,
  "rowsProcessed": 3115,
  "chunksIndexed": 99,
  "indexedSources": ["sql:ITI.dbo.Student", "sql:ITI.dbo.Instructor"],
  "warnings": ["dbo.AspNetRoles: no rows to index."]
}
```

## What Was Implemented

### 1) API contract for full DB indexing

- `ChatWithFiles.API/Contracts/DatabaseFullIndexRequest.cs`
- `ChatWithFiles.API/Contracts/DatabaseFullIndexResponse.cs`

### 2) Data source abstraction update

- `ChatWithFiles.Application/Interfaces/IDataSourceService.cs`

Added method:

- `ReadDatabaseTablesAsTextAsync(databaseName, maxRowsPerTable, cancellationToken)`

### 3) SQL Server full-database reader

- `ChatWithFiles.Infrastructure/Services/SqlServerDataSourceService.cs`

Key behavior:

- Builds connection string with requested database name.
- Reads all user tables from `sys.tables` + `sys.schemas`.
- Reads table columns from metadata.
- Filters unsupported column types for text indexing.
- Reads rows and formats each row as `ColumnName: Value | ...`.

### 4) Full indexing pipeline in controller

- `ChatWithFiles.API/Controllers/UploadController.cs`

`IndexFullDatabase` flow:

- Validate `DatabaseName`.
- Call data source service to get all tables/rows as text.
- For each table:
  - Build `sourceName` as `sql:{db}.{schema}.{table}`
  - Convert rows into plain text content
  - Call `IndexContentAsync` (shared pipeline)
- Return aggregated counters and warnings.

### 5) Shared indexing pipeline (same as files)

Inside `IndexContentAsync`:

1. Build `Document` with source name.
2. Split content into chunks via `IChunkService`.
3. Generate embedding for each chunk via `IEmbeddingService`.
4. Persist chunks in vector storage via `IVectorStoreService`.

So DB data and file data are indexed into the same vector store and are queryable through the same chat endpoint.

## Safeguards Added

### A) SQL CLR/UDT assembly crashes

Problem seen:

- `Microsoft.SqlServer.Types` load error when some SQL types are read.

Fixes:

- Skip assembly-based types (`is_assembly_type = 1`).
- Skip known unsuitable types for text indexing:
  - `binary`, `varbinary`, `image`, `rowversion`, `timestamp`, `hierarchyid`, `sql_variant`
- Safe value read with guarded conversion to avoid request crash.

### B) Embedding max token error (8192)

Problem seen:

- OpenAI embedding request failed with `maximum input length is 8192 tokens`.

Fixes:

- Chunk service now enforces max safe chunk length by character window splitting.
- Very long field values are truncated before being added to row text.

Result:

- Full DB indexing no longer fails on huge rows/chunks.

## Vector Storage Details

- Vector data is stored in SQL Server table `dbo.DocumentChunks`.
- Storage contains:
  - chunk id
  - document id
  - source/file name
  - chunk text
  - embedding bytes
  - created timestamp

If vector DB does not exist, it is created automatically during startup by `VectorStoreService`.

## Query-Time Behavior

- Chat endpoint remains `POST /api/chat`.
- Retrieval now uses broader candidates and lexical reranking to improve relevance for DB questions (for example count questions like `how many instructors`).

## Known Limitations

- Exact counting still depends on retrieved context quality (RAG behavior), not direct SQL `COUNT(*)` execution.
- If strict deterministic counting is needed, add a dedicated SQL aggregation endpoint/tooling.

## How To Test Quickly

1. Start API.
2. Call `POST /api/upload/database/full` with:
   ```json
   { "databaseName": "ITI" }
   ```
3. Confirm response has non-zero `tablesIndexed` and `chunksIndexed`.
4. Ask chat questions such as:
   - `list instructor names`
   - `how many instructors`
5. Inspect `sources` in chat response to verify relevant table chunks are used.

## Relevant Files

- `ChatWithFiles.API/Controllers/UploadController.cs`
- `ChatWithFiles.API/Contracts/DatabaseFullIndexRequest.cs`
- `ChatWithFiles.API/Contracts/DatabaseFullIndexResponse.cs`
- `ChatWithFiles.Application/Interfaces/IDataSourceService.cs`
- `ChatWithFiles.Application/Models/DatabaseTableRows.cs`
- `ChatWithFiles.Infrastructure/Services/SqlServerDataSourceService.cs`
- `ChatWithFiles.Infrastructure/Services/ChunkService.cs`
- `ChatWithFiles.Infrastructure/Services/ChatService.cs`
- `ChatWithFiles.Infrastructure/Services/VectorStoreService.cs`
