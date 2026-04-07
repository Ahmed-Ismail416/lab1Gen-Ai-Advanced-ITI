namespace ChatWithFiles.Application.Models;

public sealed record ChatResult(string Answer, IReadOnlyList<string> Sources);
