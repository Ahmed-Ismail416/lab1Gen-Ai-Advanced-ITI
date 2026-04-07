namespace ChatWithFiles.Infrastructure.Options;

public sealed class VectorDatabaseOptions
{
    public const string SectionName = "VectorDatabase";

    public const string DefaultConnectionString = "Server=(localdb)\\MSSQLLocalDB;Database=ChatWithFilesVectors;Trusted_Connection=True;TrustServerCertificate=True;";

    public string ConnectionString { get; init; } = DefaultConnectionString;
}
