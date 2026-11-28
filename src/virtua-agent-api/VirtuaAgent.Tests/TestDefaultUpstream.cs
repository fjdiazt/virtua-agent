using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VirtuaAgent.ModelEndpoints;

namespace VirtuaAgent.Tests;

internal static class TestDefaultUpstream
{
    public static ModelEndpointDefinition Endpoint { get; } = new()
    {
        Id = "test-upstream",
        Name = "Test upstream",
        BaseUrl = "http://upstream.test"
    };

    public static void Register(IServiceCollection services)
    {
        services.RemoveAll<IModelEndpointStore>();
        services.AddSingleton<IModelEndpointStore>(_ => CreateStore());
    }

    public static SqliteModelEndpointStore CreateStore()
    {
        var store = new SqliteModelEndpointStore("Data Source=:memory:");
        store.InitializeAsync().GetAwaiter().GetResult();
        store.SaveAsync(new()
        {
            Id = Endpoint.Id, Name = Endpoint.Name, BaseUrl = Endpoint.BaseUrl, UseAsDefaultUpstream = true
        }).GetAwaiter().GetResult();
        return store;
    }
}
