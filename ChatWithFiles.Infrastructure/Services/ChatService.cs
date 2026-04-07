using System.Text;
using System.Text.RegularExpressions;
using ChatWithFiles.Application.Interfaces;
using ChatWithFiles.Application.Models;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatWithFiles.Infrastructure.Services;

public sealed class ChatService : IChatService
{
    private const string SystemPrompt = "You are a helpful assistant. Use ONLY the provided context to answer the question. If context exists, provide the best grounded answer or a short summary from it. Say exactly 'I don't know based on the provided documents.' only when context is empty.";
    private const string UnknownAnswer = "I don't know based on the provided documents.";
    private static readonly Regex TokenRegex = new("[A-Za-z0-9_]+", RegexOptions.Compiled);
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "is", "are", "a", "an", "of", "to", "in", "on", "for", "and", "or", "with", "from",
        "what", "which", "who", "whom", "whose", "when", "where", "why", "how", "many", "much",
        "does", "do", "did", "can", "could", "would", "should", "will", "about", "tell", "me"
    };

    private readonly IEmbeddingService _embeddingService;
    private readonly IVectorStoreService _vectorStoreService;
    private readonly IChatCompletionService _chatCompletionService;
    private readonly ILogger<ChatService> _logger;

    public ChatService(
        IEmbeddingService embeddingService,
        IVectorStoreService vectorStoreService,
        IChatCompletionService chatCompletionService,
        ILogger<ChatService> logger)
    {
        _embeddingService = embeddingService;
        _vectorStoreService = vectorStoreService;
        _chatCompletionService = chatCompletionService;
        _logger = logger;
    }

    public async Task<ChatResult> AskAsync(string question, int topK = 3, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(question))
        {
            throw new ArgumentException("Question cannot be empty.", nameof(question));
        }

        var effectiveTopK = topK <= 0 ? 3 : Math.Min(topK, 12);
        if (IsBroadQuestion(question))
        {
            effectiveTopK = Math.Max(effectiveTopK, 6);
        }

        if (IsCountQuestion(question))
        {
            effectiveTopK = Math.Max(effectiveTopK, 6);
        }

        var candidateTopK = Math.Min(Math.Max(effectiveTopK * 8, 24), 120);

        var questionEmbedding = await _embeddingService.GenerateEmbeddingAsync(question, cancellationToken);
        var retrievedCandidates = await _vectorStoreService.SearchSimilarChunksAsync(questionEmbedding, candidateTopK, cancellationToken);
        var retrievedChunks = ReRankChunksForQuestion(question, retrievedCandidates, effectiveTopK);

        if (retrievedChunks.Count == 0)
        {
            _logger.LogInformation("No chunks were retrieved for question: {Question}", question);
            return new ChatResult(UnknownAnswer, []);
        }

        var contextChunks = retrievedChunks
            .Where(chunk => !string.IsNullOrWhiteSpace(chunk.Text))
            .Select(chunk => chunk.Text.Trim())
            .ToList();

        if (contextChunks.Count == 0)
        {
            _logger.LogWarning("Chunks were retrieved but all chunk texts were empty for question: {Question}", question);
            return new ChatResult(UnknownAnswer, []);
        }

        var context = string.Join("\n\n", contextChunks);

        _logger.LogInformation("Retrieved {ChunkCount} chunks for question: {Question}", retrievedChunks.Count, question);
        _logger.LogDebug("Context preview: {ContextPreview}", context.Length > 2000 ? context[..2000] : context);

        var sources = new List<string>();
        for (var index = 0; index < retrievedChunks.Count; index++)
        {
            var chunk = retrievedChunks[index];
            sources.Add($"{chunk.FileName} | {chunk.ChunkId}: {chunk.Text}");
        }

        var userPrompt = $"""
            Use ONLY the following context to answer the question.
            If the question is broad or vague (for example: "what in this file"), provide a concise summary of the key information from the context.
            If the question asks for a count, compute it strictly from the context rows.
            If context is empty, reply exactly: {UnknownAnswer}
            Do not ask for more context if context is already provided.

            Context:
            {context}

            Question:
            {question}

            Answer:
            """;

        var chatHistory = new ChatHistory();
        chatHistory.AddSystemMessage(SystemPrompt);
        chatHistory.AddUserMessage(userPrompt);

        var completion = await _chatCompletionService.GetChatMessageContentAsync(
            chatHistory,
            cancellationToken: cancellationToken);

        var answer = string.IsNullOrWhiteSpace(completion.Content)
            ? UnknownAnswer
            : completion.Content.Trim();

        return new ChatResult(answer, sources);
    }

    private static IReadOnlyList<RetrievedChunk> ReRankChunksForQuestion(
        string question,
        IReadOnlyList<RetrievedChunk> retrievedCandidates,
        int topK)
    {
        if (retrievedCandidates.Count == 0)
        {
            return [];
        }

        if (topK <= 0)
        {
            topK = 3;
        }

        var queryTerms = ExtractQueryTerms(question);
        if (queryTerms.Count == 0)
        {
            return retrievedCandidates.Take(topK).ToList();
        }

        var ranked = retrievedCandidates
            .Select((chunk, index) => new
            {
                Chunk = chunk,
                OriginalIndex = index,
                LexicalScore = CalculateLexicalScore(chunk, queryTerms)
            })
            .OrderByDescending(item => item.LexicalScore)
            .ThenBy(item => item.OriginalIndex)
            .Take(topK)
            .Select(item => item.Chunk)
            .ToList();

        return ranked;
    }

    private static HashSet<string> ExtractQueryTerms(string question)
    {
        var terms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in TokenRegex.Matches(question))
        {
            var token = match.Value.Trim().ToLowerInvariant();
            if (token.Length < 3 || StopWords.Contains(token))
            {
                continue;
            }

            terms.Add(token);

            if (token.EndsWith("ies", StringComparison.Ordinal) && token.Length > 4)
            {
                terms.Add($"{token[..^3]}y");
                continue;
            }

            if (token.EndsWith("s", StringComparison.Ordinal) && token.Length > 3)
            {
                terms.Add(token[..^1]);
            }
        }

        return terms;
    }

    private static double CalculateLexicalScore(RetrievedChunk chunk, IReadOnlySet<string> queryTerms)
    {
        var fileName = chunk.FileName ?? string.Empty;
        var text = chunk.Text ?? string.Empty;

        double score = 0;
        foreach (var term in queryTerms)
        {
            if (fileName.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                score += 3.0;
            }

            if (text.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                score += 1.0;
            }
        }

        return score;
    }

    private static bool IsBroadQuestion(string question)
    {
        var normalized = question.Trim().ToLowerInvariant();

        if (normalized.Length <= 18)
        {
            return true;
        }

        return normalized.Contains("what in this file")
               || normalized.Contains("what is in this file")
               || normalized.Contains("what's in this file")
               || normalized.Contains("summarize this file")
               || normalized.Contains("what does this file contain")
               || normalized.Contains("ايه في الملف")
               || normalized.Contains("ايه محتوى الملف")
               || normalized.Contains("ملخص الملف");
    }

    private static bool IsCountQuestion(string question)
    {
        var normalized = question.Trim().ToLowerInvariant();
        return normalized.Contains("how many")
               || normalized.Contains("count")
               || normalized.Contains("number of")
               || normalized.Contains("كام")
               || normalized.Contains("عدد");
    }
}
