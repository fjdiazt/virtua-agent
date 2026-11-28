using Microsoft.Data.Sqlite;
using VirtuaAgent.ModelEndpoints;
using VirtuaAgent.Settings;

namespace VirtuaAgent.Tests;

public sealed class SqliteModelEndpointStoreTests
{
    [Fact]
    public async Task SaveDefaultUpstreamSupportsGeneratedIdsAndPreservesOtherSettings()
    {
        var path = Path.Combine(Path.GetTempPath(), $"virtua-agent-endpoints-{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={path};Pooling=False";
        try
        {
            await using var settings = new SqlitePipelineSettingsStore(connectionString);
            await settings.InitializeAsync();
            await settings.SaveAsync(new() { PipelineProtocol = "Keep this protocol" });
            await using var store = new SqliteModelEndpointStore(connectionString);
            await store.InitializeAsync();
            await store.SaveAsync(HttpEndpoint("legacy"));
            Assert.Null(await store.GetDefaultUpstreamAsync());
            var created = await store.SaveAsync(HttpEndpoint(null, true));
            await using var reopened = new SqliteModelEndpointStore(connectionString);
            await reopened.InitializeAsync();
            Assert.StartsWith("endpoint_", created.Id);
            Assert.Equal(created.Id, (await reopened.GetDefaultUpstreamAsync())?.Id);
            Assert.NotNull(await reopened.GetAsync("legacy"));
            Assert.Equal("Keep this protocol", (await settings.GetAsync()).PipelineProtocol);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task DefaultUpstreamChangesAreAtomicAndConditional()
    {
        var path = Path.Combine(Path.GetTempPath(), $"virtua-agent-endpoints-{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={path};Pooling=False";
        try
        {
            await using var first = new SqliteModelEndpointStore(connectionString);
            await using var second = new SqliteModelEndpointStore(connectionString);
            await first.InitializeAsync();
            await first.SaveAsync(HttpEndpoint("a", true));
            await second.SaveAsync(HttpEndpoint("b", true));
            await first.SaveAsync(HttpEndpoint("a", false));
            await second.SaveAsync(HttpEndpoint("b") with { Name = "Still default" });
            Assert.Equal("Still default", (await first.GetDefaultUpstreamAsync())?.Name);
            await second.SaveAsync(HttpEndpoint("b", false));
            Assert.Null(await first.GetDefaultUpstreamAsync());
            await Task.WhenAll(Task.Run(() => first.SaveAsync(HttpEndpoint("a", true))),
                Task.Run(() => second.SaveAsync(HttpEndpoint("b", true))));
            var selected = Assert.IsType<ModelEndpointDefinition>(await first.GetDefaultUpstreamAsync());
            Assert.Contains(selected.Id, new[] { "a", "b" });
            await first.DeleteAsync(selected.Id);
            Assert.Null(await second.GetDefaultUpstreamAsync());

            await first.SaveAsync(HttpEndpoint("a", true));
            await second.SaveAsync(HttpEndpoint("b"));
            await using var db = new SqliteConnection(connectionString);
            await db.OpenAsync();
            await using var trigger = db.CreateCommand();
            trigger.CommandText = """
                CREATE TRIGGER fail_default BEFORE UPDATE ON app_settings
                WHEN NEW.key = 'default_upstream_endpoint_id'
                BEGIN SELECT RAISE(ABORT, 'test rollback'); END;
                """;
            await trigger.ExecuteNonQueryAsync();
            await Assert.ThrowsAsync<SqliteException>(() =>
                second.SaveAsync(HttpEndpoint("b", true) with { Name = "Must roll back" }));
            Assert.Equal("Endpoint b", (await first.GetAsync("b"))?.Name);
            Assert.Equal("a", (await second.GetDefaultUpstreamAsync())?.Id);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static SaveModelEndpointRequest HttpEndpoint(string? id, bool? useAsDefault = null) => new()
    {
        Id = id, Name = $"Endpoint {id}", BaseUrl = "http://localhost:8080", UseAsDefaultUpstream = useAsDefault
    };

    [Fact]
    public async Task InitializeProvisionsCodexWithoutOverwritingHttpEndpoint()
    {
        var path = Path.Combine(Path.GetTempPath(), $"virtua-agent-endpoints-{Guid.NewGuid():N}.db");
        try
        {
            var connection = $"Data Source={path};Pooling=False";
            await using var store = new SqliteModelEndpointStore(connection);
            await using var otherStore = new SqliteModelEndpointStore(connection);
            await Task.WhenAll(
                Task.Run(() => store.InitializeAsync()),
                Task.Run(() => otherStore.InitializeAsync()));
            Assert.Equal("builtin:codex", Assert.Single((await otherStore.ListAsync()).Endpoints).Id);

            await store.DeleteAsync("builtin:codex");
            await store.SaveAsync(new() { Id = "builtin:codex", Name = "HTTP", BaseUrl = "http://localhost:8080" });
            await store.InitializeAsync();
            var codex = Assert.Single((await store.ListAsync()).Endpoints, row => row.Type == ModelEndpointTypes.CodexSubscription);
            Assert.NotEqual("builtin:codex", codex.Id);
            Assert.Equal("http://localhost:8080", (await otherStore.GetAsync("builtin:codex"))!.BaseUrl);
            await otherStore.InitializeAsync();
            Assert.Equal(codex.Id, Assert.Single((await otherStore.ListAsync()).Endpoints, row => row.Type == ModelEndpointTypes.CodexSubscription).Id);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task InitializeAddsTypeToLegacyRowsWithoutDiscriminator()
    {
        var path = Path.Combine(Path.GetTempPath(), $"virtua-agent-endpoints-{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={path};Pooling=False";
        try
        {
            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE model_endpoints (
                      id TEXT PRIMARY KEY,
                      name TEXT NOT NULL,
                      base_url TEXT NOT NULL,
                      api_key TEXT NULL,
                      created_at TEXT NOT NULL,
                      updated_at TEXT NOT NULL
                    );
                    INSERT INTO model_endpoints VALUES (
                      'legacy', 'Legacy', 'http://localhost:8080', NULL,
                      '2026-01-01T00:00:00.0000000+00:00', '2026-01-01T00:00:00.0000000+00:00'
                    );
                    """;
                await command.ExecuteNonQueryAsync();
            }

            await using (var store = new SqliteModelEndpointStore(connectionString))
            {
                await store.InitializeAsync();
                var endpoint = await store.GetAsync("legacy");

                Assert.Equal(ModelEndpointTypes.OpenAiCompatible, endpoint!.Type);

                await using var connection = new SqliteConnection(connectionString);
                await connection.OpenAsync();
                var columns = connection.CreateCommand();
                columns.CommandText = "PRAGMA table_info(model_endpoints);";
                var names = new List<string>();
                await using var reader = await columns.ExecuteReaderAsync();
                while (await reader.ReadAsync()) names.Add(reader.GetString(1));
                Assert.Contains("type", names);
                Assert.DoesNotContain("kind", names);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task InitializeRenamesKindColumnAndPreservesValue()
    {
        var path = Path.Combine(Path.GetTempPath(), $"virtua-agent-endpoints-{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={path};Pooling=False";
        try
        {
            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE model_endpoints (
                      id TEXT PRIMARY KEY,
                      name TEXT NOT NULL,
                      kind TEXT NOT NULL DEFAULT 'openai_compatible',
                      base_url TEXT NOT NULL,
                      api_key TEXT NULL,
                      created_at TEXT NOT NULL,
                      updated_at TEXT NOT NULL
                    );
                    INSERT INTO model_endpoints VALUES (
                      'codex', 'Codex', 'codex_subscription', '', NULL,
                      '2026-01-01T00:00:00.0000000+00:00', '2026-01-01T00:00:00.0000000+00:00'
                    );
                    """;
                await command.ExecuteNonQueryAsync();
            }

            await using var store = new SqliteModelEndpointStore(connectionString);
            await store.InitializeAsync();

            var endpoint = await store.GetAsync("codex");

            Assert.Equal(ModelEndpointTypes.CodexSubscription, endpoint!.Type);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SaveAndReloadCodexEndpointClearsHttpCredentials()
    {
        await using var store = new SqliteModelEndpointStore("Data Source=:memory:");
        await store.InitializeAsync();

        var endpoint = await store.SaveAsync(new SaveModelEndpointRequest
        {
            Id = "codex",
            Name = "Codex",
            Type = ModelEndpointTypes.CodexSubscription,
            BaseUrl = "http://ignored",
            ApiKey = "ignored"
        });

        Assert.Equal(ModelEndpointTypes.CodexSubscription, endpoint.Type);
        Assert.Equal("", endpoint.BaseUrl);
        Assert.Null(endpoint.ApiKey);
    }
}
