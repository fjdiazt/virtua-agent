using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using VirtuaAgent.Codex;
using VirtuaAgent.OpenAi;

namespace VirtuaAgent.Tests;

public sealed class CodexAccountEndpointTests
{
    [Theory]
    [InlineData("valid", CodexAccountStatuses.Disconnected)]
    [InlineData("wrong", CodexAccountStatuses.Unavailable)]
    [InlineData("missing", CodexAccountStatuses.Unavailable)]
    [InlineData("stall", CodexAccountStatuses.Unavailable)]
    [InlineData("stopped", CodexAccountStatuses.Unavailable)]
    [InlineData("remote", CodexAccountStatuses.Unavailable)]
    public async Task LoopbackWebSocketRequiresTokenAndBoundsInitialization(string scenario, string expected)
    {
        const string token = "test-sidecar-token";
        var tokenFile = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(tokenFile, scenario == "wrong" ? "wrong-token" : token);
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            await using var app = builder.Build();
            app.UseWebSockets();
            var requests = 0;
            app.MapGet("/", async context =>
            {
                Interlocked.Increment(ref requests);
                if (context.Request.Headers.Authorization != $"Bearer {token}")
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }

                using var socket = await context.WebSockets.AcceptWebSocketAsync();
                if (scenario == "stall")
                {
                    await Task.Delay(TimeSpan.FromSeconds(4), context.RequestAborted);
                    return;
                }

                await InitializeAsync(socket);
                await RespondAsync(socket, "account/read", """{"account":null}""");
            });
            await app.StartAsync();
            var url = app.Urls.Single().Replace("http:", "ws:", StringComparison.Ordinal);
            if (scenario == "stopped") await app.StopAsync();
            if (scenario == "remote") url = "ws://192.0.2.1:5021";
            await using var factory = Factory("unused", url, scenario == "missing" ? null : tokenFile);
            using var client = factory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(3);

            var json = await client.GetStringAsync("/v1/codex/account");
            var state = JsonSerializer.Deserialize<CodexAccountState>(json, JsonOptions.Default);
            Assert.Equal(expected, state!.Status);
            Assert.DoesNotContain(token, json, StringComparison.Ordinal);
            Assert.DoesNotContain("wrong-token", json, StringComparison.Ordinal);
            Assert.Equal(scenario is "valid" or "wrong" or "stall" ? 1 : 0, requests);
            var diagnostic = scenario switch
            {
                "wrong" => "rejected the WebSocket upgrade (HTTP 401)",
                "missing" or "remote" => "Invalid Codex loopback WebSocket URL or capability-token file",
                "stall" => "initialization failed or timed out",
                "stopped" => "Could not connect to the Codex loopback listener",
                _ => null
            };
            if (diagnostic is not null) Assert.Contains(diagnostic, state.Error, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(tokenFile);
        }
    }

    [Fact]
    public async Task GetReturnsConnectedStateWithOpenAiStyleNames()
    {
        await using var server = await ScriptedUnixWebSocketServer.StartAsync(async socket =>
        {
            await InitializeAsync(socket);
            await RespondAsync(socket, "account/read", """{"account":{"type":"chatgpt","email":"user@example.com","planType":"plus"}}""");
        });
        await using var factory = Factory(server.Path);

        var response = await factory.CreateClient().GetAsync("/v1/codex/account");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"status\":\"connected\"", json, StringComparison.Ordinal);
        Assert.Contains("\"plan_type\":\"plus\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("planType", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoginRequiresJsonContentType()
    {
        await using var factory = Factory(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.sock"));
        using var content = new StringContent("{}", Encoding.UTF8, "text/plain");

        var response = await factory.CreateClient().PostAsync("/v1/codex/account/login", content);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task LoginUnavailableReturnsStateWithServiceUnavailable()
    {
        await using var factory = Factory(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.sock"));

        var response = await factory.CreateClient().PostAsJsonAsync("/v1/codex/account/login", new { });
        var state = await response.Content.ReadFromJsonAsync<CodexAccountState>(JsonOptions.Default);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(CodexAccountStatuses.Unavailable, state!.Status);
    }

    [Fact]
    public async Task CancelWithoutAttemptIsIdempotent()
    {
        await using var factory = Factory(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.sock"));

        var response = await factory.CreateClient().DeleteAsync("/v1/codex/account/login");
        var state = await response.Content.ReadFromJsonAsync<CodexAccountState>(JsonOptions.Default);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(CodexAccountStatuses.Disconnected, state!.Status);
    }

    [Fact]
    public async Task LogoutReturnsDisconnected()
    {
        await using var server = await ScriptedUnixWebSocketServer.StartAsync(async socket =>
        {
            await InitializeAsync(socket);
            await RespondAsync(socket, "account/logout", "{}");
        });
        await using var factory = Factory(server.Path);

        var response = await factory.CreateClient().DeleteAsync("/v1/codex/account");
        var state = await response.Content.ReadFromJsonAsync<CodexAccountState>(JsonOptions.Default);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(CodexAccountStatuses.Disconnected, state!.Status);
    }

    private static WebApplicationFactory<Program> Factory(string socketPath, string? webSocketUrl = null, string? tokenFile = null) =>
        new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration((_, configuration) =>
                {
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Codex:SocketPath"] = socketPath,
                        ["Codex:WebSocketUrl"] = webSocketUrl,
                        ["Codex:WebSocketTokenFile"] = tokenFile,
                        ["Codex:ConnectTimeoutSeconds"] = "1",
                        ["Codex:InterruptTimeoutSeconds"] = "1",
                        ["Codex:LoginTimeoutSeconds"] = "2"
                    });
                });
            });

    private static async Task InitializeAsync(WebSocket socket)
    {
        await RespondAsync(socket, "initialize", "{}");
        using var initialized = await ScriptedUnixWebSocketServer.ReceiveJsonAsync(socket);
        Assert.Equal("initialized", initialized.RootElement.GetProperty("method").GetString());
    }

    private static async Task RespondAsync(WebSocket socket, string method, string result)
    {
        using var request = await ScriptedUnixWebSocketServer.ReceiveJsonAsync(socket);
        Assert.Equal(method, request.RootElement.GetProperty("method").GetString());
        var id = request.RootElement.GetProperty("id").GetInt32();
        await ScriptedUnixWebSocketServer.SendJsonAsync(socket, $"{{\"id\":{id},\"result\":{result}}}");
    }
}
