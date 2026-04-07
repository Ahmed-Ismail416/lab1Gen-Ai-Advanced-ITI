namespace ChatWithFiles.API.Contracts;

public sealed record ChatResponse(string Answer, IReadOnlyList<string> Sources);
