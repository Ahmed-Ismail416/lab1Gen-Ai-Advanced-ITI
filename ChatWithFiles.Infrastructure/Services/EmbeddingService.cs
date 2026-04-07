using ChatWithFiles.Application.Interfaces;
using Microsoft.SemanticKernel.Embeddings;

namespace ChatWithFiles.Infrastructure.Services;

public sealed class EmbeddingService : IEmbeddingService
{
    private readonly ITextEmbeddingGenerationService _embeddingGenerationService;

    public EmbeddingService(ITextEmbeddingGenerationService embeddingGenerationService)
    {
        _embeddingGenerationService = embeddingGenerationService;
    }

    public async Task<ReadOnlyMemory<float>> GenerateEmbeddingAsync(string text, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("Text cannot be empty.", nameof(text));
        }

        return await _embeddingGenerationService.GenerateEmbeddingAsync(text, cancellationToken: cancellationToken);
    }
}
