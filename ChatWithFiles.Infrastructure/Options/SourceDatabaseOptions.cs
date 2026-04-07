namespace ChatWithFiles.Infrastructure.Options;

public sealed class SourceDatabaseOptions
{
    public const string SectionName = "SourceDatabase";

    public string ConnectionString { get; init; } = string.Empty;

    public int CommandTimeoutSeconds { get; init; } = 60;
}
