using ChatWithFiles.Application.Interfaces;
using ChatWithFiles.Infrastructure.Options;
using ChatWithFiles.Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.SemanticKernel;

namespace ChatWithFiles.Infrastructure.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var openAiSection = configuration.GetSection(OpenAiOptions.SectionName);
        var vectorDatabaseSection = configuration.GetSection(VectorDatabaseOptions.SectionName);
        var sourceDatabaseSection = configuration.GetSection(SourceDatabaseOptions.SectionName);

        var configuredApiKey = openAiSection["ApiKey"] ?? string.Empty;
        var environmentApiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY")
                                ?? Environment.GetEnvironmentVariable("OpenAI__ApiKey")
                                ?? string.Empty;

        var resolvedApiKey = !IsPlaceholderOrMissingApiKey(configuredApiKey)
            ? configuredApiKey
            : environmentApiKey;

        var openAiOptions = new OpenAiOptions
        {
            ApiKey = resolvedApiKey,
            ChatModel = openAiSection["ChatModel"] ?? "gpt-4o-mini",
            EmbeddingModel = openAiSection["EmbeddingModel"] ?? "text-embedding-3-small"
        };

        var vectorDatabaseOptions = new VectorDatabaseOptions
        {
            ConnectionString = vectorDatabaseSection["ConnectionString"] ?? VectorDatabaseOptions.DefaultConnectionString
        };

        var sourceDatabaseOptions = new SourceDatabaseOptions
        {
            ConnectionString = sourceDatabaseSection["ConnectionString"] ?? vectorDatabaseOptions.ConnectionString,
            CommandTimeoutSeconds = ParsePositiveInt(sourceDatabaseSection["CommandTimeoutSeconds"], 60)
        };

        if (IsPlaceholderOrMissingApiKey(openAiOptions.ApiKey))
        {
            throw new InvalidOperationException(
                "OpenAI API key is missing or still a placeholder. " +
                "Set OpenAI:ApiKey in appsettings.Development.json or set environment variable OPENAI_API_KEY.");
        }

        services.AddSingleton(openAiOptions);
        services.AddSingleton(vectorDatabaseOptions);
        services.AddSingleton(sourceDatabaseOptions);

        services.AddOpenAIChatCompletion(openAiOptions.ChatModel, openAiOptions.ApiKey);
        services.AddOpenAITextEmbeddingGeneration(openAiOptions.EmbeddingModel, openAiOptions.ApiKey);

        services.AddScoped<IFileService, FileService>();
        services.AddScoped<IDataSourceService, SqlServerDataSourceService>();
        services.AddSingleton<IChunkService, ChunkService>();
        services.AddScoped<IEmbeddingService, EmbeddingService>();
        services.AddSingleton<IVectorStoreService, VectorStoreService>();
        services.AddScoped<IChatService, ChatService>();

        return services;
    }

    private static bool IsPlaceholderOrMissingApiKey(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return true;
        }

        return apiKey.Contains("YOUR_OPENAI_API_KEY", StringComparison.OrdinalIgnoreCase)
               || apiKey.StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase)
               || apiKey.Equals("CHANGE_ME", StringComparison.OrdinalIgnoreCase)
               || apiKey.Equals("OPENAI_API_KEY", StringComparison.OrdinalIgnoreCase);
    }

    private static int ParsePositiveInt(string? value, int fallback)
    {
        return int.TryParse(value, out var parsed) && parsed > 0
            ? parsed
            : fallback;
    }
}
