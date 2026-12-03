namespace CrmSync.Infrastructure.Sql;

/// <summary>Connection to the database that holds the source tables (and the sync schema).</summary>
public sealed class SourceDbOptions
{
    public const string SectionName = "SourceDb";

    public string ConnectionString { get; set; } = "";
}

/// <summary>Sync settings. Only tables on the allow-list can ever be read.</summary>
public sealed class SyncOptions
{
    public const string SectionName = "Sync";

    public List<string> AllowedSourceTables { get; set; } = new();
}