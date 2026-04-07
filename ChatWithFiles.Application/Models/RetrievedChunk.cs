namespace ChatWithFiles.Application.Models;

public sealed record RetrievedChunk(Guid ChunkId, Guid DocumentId, string FileName, string Text);
