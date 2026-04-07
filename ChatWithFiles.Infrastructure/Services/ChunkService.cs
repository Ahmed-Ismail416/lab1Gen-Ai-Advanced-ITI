using ChatWithFiles.Application.Interfaces;

public sealed class ChunkService : IChunkService
{
    private const int MaxEmbeddingInputChars = 3000;
    private const int OversizeChunkOverlapChars = 200;

    public IReadOnlyList<string> SplitIntoChunks(string content, int targetTokens = 400)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return [];
        }

        if (targetTokens <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetTokens), "Target tokens must be greater than zero.");
        }

        var words = content.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return [];
        }

        int overlap = Math.Min(50, targetTokens / 2);
        int step = targetTokens - overlap;

        if (step <= 0)
        {
            step = targetTokens;
        }

        var chunks = new List<string>();

        for (var index = 0; index < words.Length; index += step)
        {
            var chunkSize = Math.Min(targetTokens, words.Length - index);
            var chunkWords = words.Skip(index).Take(chunkSize);
            chunks.Add(string.Join(' ', chunkWords).Trim());
        }

        return EnsureEmbeddingSafeChunks(chunks);
    }

    private static IReadOnlyList<string> EnsureEmbeddingSafeChunks(IReadOnlyList<string> chunks)
    {
        var safeChunks = new List<string>(chunks.Count);

        foreach (var chunk in chunks)
        {
            if (string.IsNullOrWhiteSpace(chunk))
            {
                continue;
            }

            if (chunk.Length <= MaxEmbeddingInputChars)
            {
                safeChunks.Add(chunk);
                continue;
            }

            var step = Math.Max(1, MaxEmbeddingInputChars - OversizeChunkOverlapChars);
            for (var start = 0; start < chunk.Length; start += step)
            {
                var length = Math.Min(MaxEmbeddingInputChars, chunk.Length - start);
                var segment = chunk.Substring(start, length).Trim();
                if (!string.IsNullOrWhiteSpace(segment))
                {
                    safeChunks.Add(segment);
                }

                if (start + length >= chunk.Length)
                {
                    break;
                }
            }
        }

        return safeChunks;
    }
}