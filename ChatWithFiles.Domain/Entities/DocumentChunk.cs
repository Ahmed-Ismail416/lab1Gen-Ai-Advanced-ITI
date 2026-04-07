namespace ChatWithFiles.Domain.Entities;

public sealed class DocumentChunk
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public Guid DocumentId { get; init; }

    public required string Text { get; init; }

    public ReadOnlyMemory<float> Embedding { get; init; }
}
