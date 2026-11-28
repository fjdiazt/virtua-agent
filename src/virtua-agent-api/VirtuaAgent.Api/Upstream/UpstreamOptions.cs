namespace VirtuaAgent.Upstream;

public sealed record UpstreamOptions
{
    public int RequestTimeoutSeconds { get; init; } = 600;
    public int ModelListTimeoutSeconds { get; init; } = 30;
}
