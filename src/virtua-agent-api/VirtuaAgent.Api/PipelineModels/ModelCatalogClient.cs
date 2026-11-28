using VirtuaAgent.ModelEndpoints;
using VirtuaAgent.OpenAi;
using VirtuaAgent.Upstream;

namespace VirtuaAgent.PipelineModels;

public sealed class ModelCatalogClient(
    IOpenAiCompatibleUpstreamClient upstreamClient,
    IModelEndpointStore endpoints,
    PipelinePresetCatalog presetCatalog)
{
    public async Task<ModelListResponse> ListModelsAsync(CancellationToken cancellationToken = default)
    {
        var endpoint = await endpoints.GetDefaultUpstreamAsync(cancellationToken);
        var models = endpoint is null
            ? new ModelListResponse()
            : await upstreamClient.ListModelsAsync(endpoint, cancellationToken);
        return await presetCatalog.AddToAsync(models, cancellationToken);
    }
}
