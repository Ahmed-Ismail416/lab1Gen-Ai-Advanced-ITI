# ChatWithFiles

ASP.NET Core Web API (.NET 9) implementing Retrieval-Augmented Generation (RAG) with Microsoft Semantic Kernel.

## Architecture

- ChatWithFiles.API
- ChatWithFiles.Application
- ChatWithFiles.Domain
- ChatWithFiles.Infrastructure

## Features

- Upload files (PDF, DOCX, TXT) and index them for chat
- Index SQL Server rows directly (table + selected columns)
- Index an entire SQL Server database using database name only
- Generate embeddings using OpenAI (text-embedding-3-small)
- Persist vectors in SQL Server
- Retrieve top-K relevant chunks for grounded chat answers
- Web UI at /
- Swagger UI for API testing

## Configuration

Update ChatWithFiles.API/appsettings.Development.json:

```json
{
  "OpenAI": {
    "ApiKey": "YOUR_OPENAI_API_KEY",
    "ChatModel": "gpt-4o-mini",
    "EmbeddingModel": "text-embedding-3-small"
  },
  "VectorDatabase": {
    "ConnectionString": "Server=(localdb)\\MSSQLLocalDB;Database=ChatWithFilesVectors;Trusted_Connection=True;TrustServerCertificate=True;"
  },
  "SourceDatabase": {
    "ConnectionString": "Server=(localdb)\\MSSQLLocalDB;Database=ITI;Trusted_Connection=True;TrustServerCertificate=True;",
    "CommandTimeoutSeconds": 60
  }
}
```

Notes:

- SourceDatabase is where your business data exists (for example ITI).
- SourceDatabase connection string should point to the SQL Server instance and credentials; the API can override only the database name per request.
- VectorDatabase is where indexed chunks and embeddings are stored.
- If VectorDatabase does not exist, the app creates it automatically.

## Run

```bash
dotnet restore
dotnet run --project ChatWithFiles.API
```

Open the UI using the URL shown in the terminal (usually https://localhost:xxxx/).

## API

### Upload files

- POST /api/upload
- Content-Type: multipart/form-data
- Form field: files (supports multiple)

### Index data from SQL Server

- POST /api/upload/database

Request body:

```json
{
  "tableName": "dbo.Employees",
  "columns": ["Name", "Department", "Skills"],
  "maxRows": 200,
  "sourceName": "iti-employees"
}
```

Response body:

```json
{
  "sourceName": "iti-employees",
  "rowsProcessed": 200,
  "chunksIndexed": 85,
  "warnings": []
}
```

### Index full database (database name only)

- POST /api/upload/database/full

Request body:

```json
{
  "databaseName": "ITI"
}
```

Response body:

```json
{
  "databaseName": "ITI",
  "tablesScanned": 12,
  "tablesIndexed": 10,
  "rowsProcessed": 4870,
  "chunksIndexed": 1420,
  "indexedSources": ["sql:ITI.dbo.Students", "sql:ITI.dbo.Courses"],
  "warnings": []
}
```

### Chat

- POST /api/chat

Request body:

```json
{
  "question": "What are the key skills in the ITI employee data?",
  "topK": 3
}
```

Response body:

```json
{
  "answer": "...",
  "sources": [
    "iti-employees | 1d2f...: Row 1: Name: Ahmed | Department: AI | Skills: ..."
  ]
}
```
