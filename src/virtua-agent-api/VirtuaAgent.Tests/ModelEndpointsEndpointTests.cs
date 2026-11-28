using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VirtuaAgent.ModelEndpoints;
using VirtuaAgent.OpenAi;
using VirtuaAgent.Upstream;

namespace VirtuaAgent.Tests;

public sealed class ModelEndpointsEndpointTests
{
    [Fact]
    public async Task EndpointResponsesDeriveTheDefaultBadge()
    {
        await using var store = new SqliteModelEndpointStore("Data Source=:memory:");
        await store.InitializeAsync();
        await using var factory = FactoryWith(store);
        var client = factory.CreateClient();
        var selected = await client.PostAsJsonAsync("/v1/model-endpoints",
            new { id = "a", name = "A", base_url = "http://localhost:8080", api_key = "test-key", use_as_default_upstream = true });
        selected.EnsureSuccessStatusCode();
        var saved = await selected.Content.ReadAsStringAsync();
        Assert.Contains("\"is_default_upstream\":true", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("test-key", saved, StringComparison.Ordinal);

        (await client.PostAsJsonAsync("/v1/model-endpoints",
            new { id = "a", name = "A edited", base_url = "http://localhost:8080" })).EnsureSuccessStatusCode();
        var codex = await client.PostAsJsonAsync("/v1/model-endpoints",
            new { id = "builtin:codex", name = "Codex", type = "codex_subscription", use_as_default_upstream = true });
        Assert.Equal(HttpStatusCode.Conflict, codex.StatusCode);
        Assert.Contains("managed_codex_endpoint", await codex.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var json = await client.GetStringAsync("/v1/model-endpoints");
        Assert.DoesNotContain("test-key", json, StringComparison.Ordinal);
        using var list = System.Text.Json.JsonDocument.Parse(json);
        var marked = Assert.Single(list.RootElement.EnumerateArray(), row => row.GetProperty("is_default_upstream").GetBoolean());
        Assert.Equal("a", marked.GetProperty("id").GetString());
    }

    [Fact]
    public async Task EndpointListKeepsTheDefaultFromItsSnapshot()
    {
        var store = new InMemoryModelEndpointStore { DefaultId = "a" };
        await store.SaveAsync(new() { Id = "a", Name = "A", BaseUrl = "http://a.test" });
        store.AfterList = async () =>
        {
            await store.SaveAsync(new() { Id = "b", Name = "B", BaseUrl = "http://b.test" });
            store.DefaultId = "b";
        };

        await using var factory = FactoryWith(store);
        using var response = System.Text.Json.JsonDocument.Parse(
            await factory.CreateClient().GetStringAsync("/v1/model-endpoints"));
        var row = Assert.Single(response.RootElement.EnumerateArray());
        Assert.Equal("a", row.GetProperty("id").GetString());
        Assert.True(row.GetProperty("is_default_upstream").GetBoolean());
    }

    [Fact]
    public async Task ListMarksOneCodexEndpointAndProtectsAllCodexIds()
    {
        var store = new InMemoryModelEndpointStore();
        foreach (var id in new[] { "old-z", "old-a" })
            await store.SaveAsync(new() { Id = id, Name = id, Type = ModelEndpointTypes.CodexSubscription });

        await using var factory = FactoryWith(store);
        var client = factory.CreateClient();
        using var response = System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/v1/model-endpoints"));
        var rows = response.RootElement.EnumerateArray().ToArray();
        var builtIn = Assert.Single(rows, row => row.TryGetProperty("built_in", out var marker) && marker.GetBoolean());
        Assert.Equal("old-a", builtIn.GetProperty("id").GetString());
        Assert.Equal("Codex", builtIn.GetProperty("name").GetString());
        Assert.Contains(rows, row => row.GetProperty("id").GetString() == "old-z");

        var create = await client.PostAsJsonAsync("/v1/model-endpoints", new { name = "Extra", type = "codex_subscription" });
        var overwrite = await client.PostAsJsonAsync("/v1/model-endpoints", new { id = "old-a", name = "HTTP", base_url = "http://localhost:8080" });
        var delete = await client.DeleteAsync("/v1/model-endpoints/old-z");
        foreach (var rejected in new[] { create, overwrite, delete })
        {
            Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
            Assert.Contains("managed_codex_endpoint", await rejected.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task MissingTypeDefaultsToOpenAiCompatible()
    {
        await using var factory = FactoryWith(new InMemoryModelEndpointStore());
        var response = await factory.CreateClient().PostAsJsonAsync("/v1/model-endpoints", new
        {
            name = "llama.cpp",
            base_url = "http://localhost:8080"
        });
        var body = await response.Content.ReadFromJsonAsync<ModelEndpointDto>(JsonOptions.Default);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ModelEndpointTypes.OpenAiCompatible, body!.Type);
    }

    [Fact]
    public async Task UnknownTypeIsRejected()
    {
        await using var factory = FactoryWith(new InMemoryModelEndpointStore());
        var response = await factory.CreateClient().PostAsJsonAsync("/v1/model-endpoints", new
        {
            name = "Unknown",
            type = "unknown"
        });
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("invalid_endpoint_type", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveAndListEndpointDoesNotReturnApiKey()
    {
        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IModelEndpointStore>();
                    services.AddSingleton<IModelEndpointStore>(new InMemoryModelEndpointStore());
                });
            });

        var client = factory.CreateClient();
        var saveResponse = await client.PostAsJsonAsync("/v1/model-endpoints", new SaveModelEndpointRequest
        {
            Name = "llama.cpp",
            BaseUrl = "http://localhost:8080",
            ApiKey = "secret"
        }, JsonOptions.Default);
        var savedText = await saveResponse.Content.ReadAsStringAsync();

        var listResponse = await client.GetAsync("/v1/model-endpoints");
        var listText = await listResponse.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, saveResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        Assert.Contains("llama.cpp", listText, StringComparison.Ordinal);
        Assert.Contains("has_api_key", listText, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", savedText, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", listText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EndpointModelsUseSelectedEndpoint()
    {
        var store = new InMemoryModelEndpointStore();
        await store.SaveAsync(new SaveModelEndpointRequest
        {
            Id = "llamacpp",
            Name = "llama.cpp",
            BaseUrl = "http://llama.test",
            ApiKey = "secret"
        });
        var upstream = new RecordingEndpointUpstreamClient();

        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IModelEndpointStore>();
                    services.RemoveAll<IOpenAiCompatibleUpstreamClient>();
                    services.AddSingleton<IModelEndpointStore>(store);
                    services.AddSingleton<IOpenAiCompatibleUpstreamClient>(upstream);
                });
            });

        var response = await factory.CreateClient().GetAsync("/v1/model-endpoints/llamacpp/models");
        var body = await response.Content.ReadFromJsonAsync<ModelListResponse>(JsonOptions.Default);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("llama-model", body!.Data[0].Id);
        Assert.Equal("llamacpp", upstream.EndpointIds.Single());
    }

    private sealed class RecordingEndpointUpstreamClient : IOpenAiCompatibleUpstreamClient
    {
        public List<string> EndpointIds { get; } = [];

        public Task<ModelListResponse> ListModelsAsync(ModelEndpointDefinition endpoint, CancellationToken cancellationToken = default)
        {
            EndpointIds.Add(endpoint.Id);
            return Task.FromResult(new ModelListResponse
            {
                Data = [new ModelDto { Id = "llama-model", OwnedBy = endpoint.Name }]
            });
        }

        public Task<ChatCompletionResponse> ChatAsync(ChatCompletionRequest request, ModelEndpointDefinition endpoint, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task StreamChatAsync(ChatCompletionRequest request, Stream output, ModelEndpointDefinition endpoint, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private static WebApplicationFactory<Program> FactoryWith(IModelEndpointStore store) =>
        new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IModelEndpointStore>();
                    services.AddSingleton(store);
                });
            });

    private sealed class InMemoryModelEndpointStore : IModelEndpointStore
    {
        public string? DefaultId { get; set; }
        public Func<Task>? AfterList { get; set; }

        public Task<ModelEndpointDefinition?> GetDefaultUpstreamAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(DefaultId is null ? null : _endpoints.GetValueOrDefault(DefaultId));

        private readonly Dictionary<string, ModelEndpointDefinition> _endpoints = new(StringComparer.OrdinalIgnoreCase);

        public async Task<(IReadOnlyList<ModelEndpointDefinition> Endpoints, string? DefaultId)> ListAsync(
            CancellationToken cancellationToken = default)
        {
            var snapshot = (_endpoints.Values.OrderBy(endpoint => endpoint.Name).ToList(), DefaultId);
            if (AfterList is not null)
                await AfterList();
            return snapshot;
        }

        public Task<ModelEndpointDefinition?> GetAsync(string id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_endpoints.GetValueOrDefault(id));

        public Task<ModelEndpointDefinition> SaveAsync(SaveModelEndpointRequest request, CancellationToken cancellationToken = default)
        {
            var endpoint = new ModelEndpointDefinition
            {
                Id = request.Id ?? "endpoint_test",
                Name = request.Name,
                Type = string.IsNullOrWhiteSpace(request.Type) ? ModelEndpointTypes.OpenAiCompatible : request.Type,
                BaseUrl = request.Type == ModelEndpointTypes.CodexSubscription ? "" : request.BaseUrl ?? "",
                ApiKey = request.Type == ModelEndpointTypes.CodexSubscription ? null : request.ApiKey,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            _endpoints[endpoint.Id] = endpoint;
            return Task.FromResult(endpoint);
        }

        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_endpoints.Remove(id));
    }
}
