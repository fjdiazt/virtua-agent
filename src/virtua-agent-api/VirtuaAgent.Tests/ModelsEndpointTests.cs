using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using RichardSzalay.MockHttp;
using VirtuaAgent.ModelEndpoints;
using VirtuaAgent.PipelineModels;
using VirtuaAgent.OpenAi;
using VirtuaAgent.Upstream;

namespace VirtuaAgent.Tests;

public sealed class ModelsEndpointTests
{
    [Fact]
    public async Task ModelDiscoveryWorksWithoutADefaultAndTracksEndpointEdits()
    {
        await using var endpoints = new SqliteModelEndpointStore("Data Source=:memory:");
        await endpoints.InitializeAsync();
        using var mock = new MockHttpMessageHandler();
        mock.Expect("http://a.test/v1/models").WithHeaders("Authorization", "Bearer key-a")
            .Respond("application/json", """{"data":[{"id":"from-a"}]}""");
        mock.Expect("http://a-edited.test/v1/models").WithHeaders("Authorization", "Bearer edited-key")
            .Respond("application/json", """{"data":[{"id":"from-edited-a"}]}""");
        mock.Expect("http://b.test/v1/models").WithHeaders("Authorization", "Bearer key-b")
            .Respond("application/json", """{"data":[{"id":"from-b"}]}""");
        mock.Expect("http://b.test/v1/models").Respond(HttpStatusCode.ServiceUnavailable);

        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IModelEndpointStore>();
                services.AddSingleton<IModelEndpointStore>(endpoints);
                services.RemoveAll<IOpenAiCompatibleUpstreamClient>();
                services.AddSingleton<IOpenAiCompatibleUpstreamClient>(
                    new OpenAiCompatibleUpstreamClient(new HttpClient(mock), Options.Create(new UpstreamOptions())));
            }));
        var client = factory.CreateClient();
        async Task<List<ModelDto>> GetModels() =>
            (await client.GetFromJsonAsync<ModelListResponse>("/v1/models", JsonOptions.Default))!.Data;

        Assert.Contains(await GetModels(), model => model.Id == "virtua-agent-test");
        await endpoints.SaveAsync(new() { Id = "a", Name = "A", BaseUrl = "http://a.test", ApiKey = "key-a", UseAsDefaultUpstream = true });
        var selectedModels = await GetModels();
        Assert.Contains(selectedModels, model => model.Id == "from-a");
        Assert.Contains(selectedModels, model => model.Id == "virtua-agent-test");
        await endpoints.SaveAsync(new() { Id = "a", Name = "A", BaseUrl = "http://a-edited.test", ApiKey = "edited-key" });
        Assert.Contains(await GetModels(), model => model.Id == "from-edited-a");
        await endpoints.SaveAsync(new() { Id = "b", Name = "B", BaseUrl = "http://b.test", ApiKey = "key-b", UseAsDefaultUpstream = true });
        Assert.Contains(await GetModels(), model => model.Id == "from-b");
        Assert.Equal(HttpStatusCode.BadGateway, (await client.GetAsync("/v1/models")).StatusCode);
        mock.VerifyNoOutstandingExpectation();
    }

    [Fact]
    public async Task GetModelsProxiesUpstreamModels()
    {
        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IOpenAiCompatibleUpstreamClient>();
                    TestDefaultUpstream.Register(services);
                    services.AddSingleton<IOpenAiCompatibleUpstreamClient>(new FakeUpstreamClient());
                });
            });

        var response = await factory.CreateClient().GetAsync("/v1/models");
        var body = await response.Content.ReadFromJsonAsync<ModelListResponse>(JsonOptions.Default);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("local-model", body!.Data[0].Id);
    }

    [Fact]
    public async Task GetModelsIncludesConfiguredPipelinePresetModels()
    {
        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["PipelinePresets:0:Id"] = "virtua-agent/editor",
                        ["PipelinePresets:0:OwnedBy"] = "virtua-agent",
                        ["PipelinePresets:0:Pipeline:Stages:0:Type"] = "single_agent",
                        ["PipelinePresets:0:Pipeline:Stages:0:Agent:Model"] = "local-model"
                    });
                });
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IOpenAiCompatibleUpstreamClient>();
                    TestDefaultUpstream.Register(services);
                    services.AddSingleton<IOpenAiCompatibleUpstreamClient>(new FakeUpstreamClient());
                });
            });

        var response = await factory.CreateClient().GetAsync("/v1/models");
        var body = await response.Content.ReadFromJsonAsync<ModelListResponse>(JsonOptions.Default);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(body!.Data, model => model.Id == "local-model" && model.OwnedBy == "local");
        Assert.Contains(body.Data, model => model.Id == "virtua-agent/editor" && model.OwnedBy == "virtua-agent");
    }

    [Fact]
    public async Task GetModelsIncludesSqliteVirtuaAgentModels()
    {
        var store = new InMemoryPipelineModelStore();
        await store.SaveAsync(new PipelineModelDefinition
        {
            Id = "virtua-agent/sqlite-editor",
            OwnedBy = "virtua-agent",
            Pipeline = new PipelineRequestDto
            {
                Stages = [new PipelineStageRequestDto { Type = "single_agent" }]
            }
        });
        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IOpenAiCompatibleUpstreamClient>();
                    TestDefaultUpstream.Register(services);
                    services.RemoveAll<IPipelineModelStore>();
                    services.AddSingleton<IOpenAiCompatibleUpstreamClient>(new FakeUpstreamClient());
                    services.AddSingleton<IPipelineModelStore>(store);
                });
            });

        var response = await factory.CreateClient().GetAsync("/v1/models");
        var body = await response.Content.ReadFromJsonAsync<ModelListResponse>(JsonOptions.Default);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(body!.Data, model => model.Id == "local-model" && model.OwnedBy == "local");
        Assert.Contains(body.Data, model => model.Id == "virtua-agent/sqlite-editor" && model.OwnedBy == "virtua-agent");
    }

    private sealed class FakeUpstreamClient : IOpenAiCompatibleUpstreamClient
    {
        public Task<ModelListResponse> ListModelsAsync(ModelEndpointDefinition endpoint, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ModelListResponse
            {
                Data = [new ModelDto { Id = "local-model", OwnedBy = "local" }]
            });

        public Task<ChatCompletionResponse> ChatAsync(ChatCompletionRequest request, ModelEndpointDefinition endpoint, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task StreamChatAsync(ChatCompletionRequest request, Stream output, ModelEndpointDefinition endpoint, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class InMemoryPipelineModelStore : IPipelineModelStore
    {
        private readonly Dictionary<string, PipelineModelDefinition> _models = new(StringComparer.OrdinalIgnoreCase);

        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<PipelineModelDefinition>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<PipelineModelDefinition>>(_models.Values.ToList());
        public Task<PipelineModelDefinition?> GetAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_models.GetValueOrDefault(id));
        public Task SaveAsync(PipelineModelDefinition model, CancellationToken cancellationToken = default)
        {
            _models[model.Id] = model;
            return Task.CompletedTask;
        }
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_models.Remove(id));
    }
}
