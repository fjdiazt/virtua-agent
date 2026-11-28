namespace VirtuaAgent.ModelEndpoints;

public interface IModelEndpointStore
{
    Task<(IReadOnlyList<ModelEndpointDefinition> Endpoints, string? DefaultId)> ListAsync(CancellationToken cancellationToken = default);
    Task<ModelEndpointDefinition?> GetAsync(string id, CancellationToken cancellationToken = default);
    Task<ModelEndpointDefinition?> GetDefaultUpstreamAsync(CancellationToken cancellationToken = default);
    Task<ModelEndpointDefinition> SaveAsync(SaveModelEndpointRequest request, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default);
}
