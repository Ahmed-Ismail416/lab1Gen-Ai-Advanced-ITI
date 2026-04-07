using ChatWithFiles.Application.Models;

namespace ChatWithFiles.Application.Interfaces;

public interface IChatService
{
    Task<ChatResult> AskAsync(string question, int topK = 3, CancellationToken cancellationToken = default);
}
