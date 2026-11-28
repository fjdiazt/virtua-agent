using VirtuaAgent.OpenAi;
using VirtuaAgent.Upstream;

namespace VirtuaAgent.ModelEndpoints;

public static class ModelEndpointsEndpoint
{
    public static async Task<IResult> ListAsync(IModelEndpointStore store, CancellationToken cancellationToken)
    {
        var endpoints = await store.ListAsync(cancellationToken);
        var defaultId = (await store.GetDefaultUpstreamAsync(cancellationToken))?.Id;
        var codex = endpoints
            .Where(endpoint => endpoint.Type == ModelEndpointTypes.CodexSubscription)
            .MinBy(endpoint => endpoint.Id, StringComparer.Ordinal);
        return Results.Json(endpoints.Select(endpoint => endpoint == codex
            ? endpoint.ToDto() with { Name = "Codex", BuiltIn = true }
            : endpoint.ToDto() with { IsDefaultUpstream = endpoint.Id == defaultId }), JsonOptions.Default);
    }

    public static async Task<IResult> SaveAsync(
        SaveModelEndpointRequest request,
        IModelEndpointStore store,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return BadRequest("Endpoint name is required.", "name", "endpoint_name_required");
        }

        var type = string.IsNullOrWhiteSpace(request.Type)
            ? ModelEndpointTypes.OpenAiCompatible
            : request.Type.Trim().ToLowerInvariant();
        if (type is not ModelEndpointTypes.OpenAiCompatible and not ModelEndpointTypes.CodexSubscription)
        {
            return BadRequest("Endpoint type is not supported.", "type", "invalid_endpoint_type");
        }

        if (type == ModelEndpointTypes.CodexSubscription ||
            (!string.IsNullOrWhiteSpace(request.Id) &&
             (await store.GetAsync(request.Id.Trim(), cancellationToken))?.Type == ModelEndpointTypes.CodexSubscription))
        {
            return ManagedCodex();
        }

        if (!Uri.TryCreate(request.BaseUrl, UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
        {
            return BadRequest("Endpoint base_url must be an absolute HTTP URL.", "base_url", "invalid_endpoint_url");
        }

        var saved = await store.SaveAsync(request with { Type = type }, cancellationToken);
        var defaultId = (await store.GetDefaultUpstreamAsync(cancellationToken))?.Id;
        return Results.Json(saved.ToDto() with { IsDefaultUpstream = saved.Id == defaultId }, JsonOptions.Default);
    }

    public static async Task<IResult> DeleteAsync(string id, IModelEndpointStore store, CancellationToken cancellationToken)
    {
        if ((await store.GetAsync(id, cancellationToken))?.Type == ModelEndpointTypes.CodexSubscription)
            return ManagedCodex();

        var deleted = await store.DeleteAsync(id, cancellationToken);
        return deleted ? Results.NoContent() : Results.NotFound();
    }

    public static async Task<IResult> ListModelsAsync(
        string id,
        IModelEndpointStore store,
        ModelEndpointDispatcher endpointDispatcher,
        CancellationToken cancellationToken)
    {
        var endpoint = await store.GetAsync(id, cancellationToken);
        if (endpoint is null)
        {
            return Results.NotFound();
        }

        try
        {
            var models = await endpointDispatcher.ListModelsAsync(endpoint, cancellationToken);
            return Results.Json(models, JsonOptions.Default);
        }
        catch (Exception ex)
        {
            var error = new OpenAiErrorResponse(new OpenAiError
            {
                Message = ex is TaskCanceledException or TimeoutException
                    ? "Endpoint model list timed out. The endpoint may be offline or warming."
                    : ex.Message,
                Type = "server_error",
                Code = "upstream_error"
            });

            return Results.Json(error, JsonOptions.Default, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    private static IResult ManagedCodex() =>
        Results.Conflict(new OpenAiErrorResponse(new OpenAiError
        {
            Message = "Codex is a built-in endpoint.",
            Type = "invalid_request_error",
            Code = "managed_codex_endpoint"
        }));

    private static IResult BadRequest(string message, string param, string code) =>
        Results.BadRequest(new OpenAiErrorResponse(new OpenAiError
        {
            Message = message,
            Type = "invalid_request_error",
            Param = param,
            Code = code
        }));
}
