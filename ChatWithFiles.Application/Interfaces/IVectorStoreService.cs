using ChatWithFiles.Application.Models;
using ChatWithFiles.Domain.Entities;

namespace ChatWithFiles.Application.Interfaces;

public interface IVectorStoreService
{
    Task IndexDocumentChunksAsync(Document document, IReadOnlyList<DocumentChunk> chunks, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RetrievedChunk>> SearchSimilarChunksAsync(ReadOnlyMemory<float> queryEmbedding, int topK = 3, CancellationToken cancellationToken = default);
}
