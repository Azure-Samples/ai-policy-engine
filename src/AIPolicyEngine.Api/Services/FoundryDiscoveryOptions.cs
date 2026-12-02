namespace AIPolicyEngine.Api.Services;

public sealed class FoundryDiscoveryOptions
{
    public string TenantId { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public bool DiscoverAllSubscriptions { get; set; }
    public List<string> SubscriptionIds { get; set; } = [];
    /// <summary>Gateway base URL that Foundry ModelGateway connections target (e.g. https://{apim}.azure-api.net/jwt/openai).</summary>
    public string GatewayUrl { get; set; } = string.Empty;
    /// <summary>Entra Gateway app ID; the OAuth2 scope for Foundry connections is api://{GatewayAppId}/.default.</summary>
    public string GatewayAppId { get; set; } = string.Empty;
}
