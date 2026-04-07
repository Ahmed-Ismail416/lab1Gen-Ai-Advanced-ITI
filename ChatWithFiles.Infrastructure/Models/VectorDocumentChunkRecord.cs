using Microsoft.Extensions.VectorData;

namespace ChatWithFiles.Infrastructure.Models;

public sealed class VectorDocumentChunkRecord
{
    [VectorStoreKey]
    public string Id { get; init; } = string.Empty;

    [VectorStoreData(IsIndexed = true)]
    public string DocumentId { get; init; } = string.Empty;

    [VectorStoreData(IsIndexed = true)]
    public string ChunkId { get; init; } = string.Empty;

    [VectorStoreData(IsIndexed = true)]
    public string FileName { get; init; } = string.Empty;

    [VectorStoreData]
    public string Text { get; init; } = string.Empty;

    [VectorStoreVector(1536)]
    public ReadOnlyMemory<float> Embedding { get; init; }
}
