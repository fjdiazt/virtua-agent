namespace VirtuaAgent.Storage;

internal static class SqliteAppSettingsSchema
{
    public const string CreateTable = """
        CREATE TABLE IF NOT EXISTS app_settings (
          key TEXT PRIMARY KEY,
          value TEXT NULL,
          updated_at TEXT NOT NULL
        );
        """;
}
