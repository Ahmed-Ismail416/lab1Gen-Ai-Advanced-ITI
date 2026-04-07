namespace ChatWithFiles.Domain.Entities;

public sealed class Document
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public required string FileName { get; init; }

    public required string Content { get; init; }
}
