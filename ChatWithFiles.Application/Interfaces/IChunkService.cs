namespace ChatWithFiles.Application.Interfaces;

public interface IChunkService
{
    IReadOnlyList<string> SplitIntoChunks(string content, int targetTokens = 400);
}
