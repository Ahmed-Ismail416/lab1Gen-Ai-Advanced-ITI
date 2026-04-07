namespace ChatWithFiles.API.Contracts;

public sealed class ChatRequest
{
    public string Question { get; init; } = string.Empty;

    public int TopK { get; init; } = 3;
}
