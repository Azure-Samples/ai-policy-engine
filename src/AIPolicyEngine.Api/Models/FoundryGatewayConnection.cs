using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIPolicyEngine.Api.Models;

public sealed class FoundryProjectInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public string AccountName { get; set; } = string.Empty;
    public string ResourceGroup { get; set; } = string.Empty;
    public string SubscriptionId { get; set; } = string.Empty;
    public string? Location { get; set; }
}

public sealed class GatewayConnectionInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string? Target { get; set; }
    public string? AuthType { get; set; }
    public bool IsSharedToAll { get; set; }
    public Dictionary<string, string> Metadata { get; set; } = [];
}

public sealed class GatewayModel
{
    public string Name { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string? Version { get; set; }
    public string Format { get; set; } = "OpenAI";
}

public sealed class GatewayModelDiscovery
{
    public string ListModelsEndpoint { get; set; } = string.Empty;
    public string GetModelEndpoint { get; set; } = string.Empty;
    public string DeploymentProvider { get; set; } = "OpenAI";
}

public sealed class GatewayConnectionRequest
{
    public string Name { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    /// <summary>"OAuth2" or "ApiKey".</summary>
    public string AuthType { get; set; } = "OAuth2";
    public string? ApiKey { get; set; }
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }
    public string? TokenUrl { get; set; }
    public List<string> Scopes { get; set; } = [];
    public bool IsSharedToAll { get; set; } = true;
    public bool DeploymentInPath { get; set; } = true;
    public string InferenceApiVersion { get; set; } = "2024-10-21";
    public string? DeploymentApiVersion { get; set; }
    public Dictionary<string, string>? CustomHeaders { get; set; }
    public List<GatewayModel>? Models { get; set; }
    public GatewayModelDiscovery? ModelDiscovery { get; set; }
}

/// <summary>Builds Foundry <c>ModelGateway</c> connection ARM bodies (BYO model gateway).</summary>
public static partial class FoundryGatewayConnection
{
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]{2,63}$")]
    public static partial Regex NameFormat();

    [GeneratedRegex("^/subscriptions/[0-9a-fA-F-]{36}/resourceGroups/[^/]+/providers/Microsoft\\.CognitiveServices/accounts/[^/]+/projects/[^/]+$", RegexOptions.IgnoreCase)]
    public static partial Regex ProjectIdFormat();

    /// <summary>Returns validation errors; empty when the request is valid.</summary>
    public static List<string> Validate(GatewayConnectionRequest request)
    {
        var errors = new List<string>();
        if (!NameFormat().IsMatch(request.Name))
            errors.Add("Name must be 3-64 characters: letters, digits, '-' or '_'.");
        if (!Uri.TryCreate(request.Target, UriKind.Absolute, out var target) || target.Scheme != Uri.UriSchemeHttps)
            errors.Add("Target must be an absolute https URL.");
        if (string.IsNullOrWhiteSpace(request.InferenceApiVersion))
            errors.Add("InferenceApiVersion is required.");

        switch (request.AuthType)
        {
            case "ApiKey":
                if (string.IsNullOrWhiteSpace(request.ApiKey))
                    errors.Add("ApiKey is required for ApiKey auth.");
                break;
            case "OAuth2":
                if (string.IsNullOrWhiteSpace(request.ClientId) || string.IsNullOrWhiteSpace(request.ClientSecret))
                    errors.Add("ClientId and ClientSecret are required for OAuth2 auth.");
                if (!Uri.TryCreate(request.TokenUrl, UriKind.Absolute, out _))
                    errors.Add("TokenUrl must be an absolute URL for OAuth2 auth.");
                break;
            default:
                errors.Add("AuthType must be 'OAuth2' or 'ApiKey'.");
                break;
        }

        var hasModels = request.Models is { Count: > 0 };
        if (hasModels == (request.ModelDiscovery is not null))
            errors.Add("Specify exactly one of Models or ModelDiscovery.");
        if (request.Models?.Any(model => string.IsNullOrWhiteSpace(model.Name) || string.IsNullOrWhiteSpace(model.Model)) == true)
            errors.Add("Every model needs a deployment name and model name.");

        return errors;
    }

    public static Dictionary<string, string> BuildMetadata(GatewayConnectionRequest request)
    {
        var metadata = new Dictionary<string, string>
        {
            ["deploymentInPath"] = request.DeploymentInPath ? "true" : "false",
            ["inferenceAPIVersion"] = request.InferenceApiVersion
        };
        if (!string.IsNullOrWhiteSpace(request.DeploymentApiVersion))
            metadata["deploymentAPIVersion"] = request.DeploymentApiVersion;
        if (request.CustomHeaders is { Count: > 0 })
            metadata["customHeaders"] = JsonSerializer.Serialize(request.CustomHeaders);

        if (request.Models is { Count: > 0 })
        {
            metadata["models"] = JsonSerializer.Serialize(request.Models.Select(model => new
            {
                name = model.Name,
                properties = new
                {
                    model = new { name = model.Model, version = model.Version ?? string.Empty, format = model.Format }
                }
            }));
        }
        else if (request.ModelDiscovery is { } discovery)
        {
            metadata["modelDiscovery"] = JsonSerializer.Serialize(new
            {
                listModelsEndpoint = discovery.ListModelsEndpoint,
                getModelEndpoint = discovery.GetModelEndpoint,
                deploymentProvider = discovery.DeploymentProvider
            });
        }

        return metadata;
    }

    public static Dictionary<string, object> BuildBody(GatewayConnectionRequest request)
    {
        var properties = new Dictionary<string, object>
        {
            ["category"] = "ModelGateway",
            ["target"] = request.Target,
            ["authType"] = request.AuthType,
            ["isSharedToAll"] = request.IsSharedToAll,
            ["metadata"] = BuildMetadata(request)
        };

        if (request.AuthType == "ApiKey")
        {
            properties["credentials"] = new Dictionary<string, string> { ["key"] = request.ApiKey! };
        }
        else
        {
            properties["credentials"] = new Dictionary<string, string>
            {
                ["clientId"] = request.ClientId!,
                ["clientSecret"] = request.ClientSecret!
            };
            properties["tokenUrl"] = request.TokenUrl!;
            properties["scopes"] = request.Scopes;
        }

        return new Dictionary<string, object> { ["properties"] = properties };
    }

    public static GatewayConnectionInfo Map(JsonElement connection)
    {
        var properties = connection.GetProperty("properties");
        var metadata = new Dictionary<string, string>();
        if (properties.TryGetProperty("metadata", out var metadataElement) && metadataElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var item in metadataElement.EnumerateObject())
                metadata[item.Name] = item.Value.ValueKind == JsonValueKind.String ? item.Value.GetString() ?? "" : item.Value.GetRawText();
        }

        return new GatewayConnectionInfo
        {
            Id = connection.GetProperty("id").GetString() ?? string.Empty,
            Name = connection.GetProperty("name").GetString() ?? string.Empty,
            Category = String(properties, "category") ?? string.Empty,
            Target = String(properties, "target"),
            AuthType = String(properties, "authType"),
            IsSharedToAll = properties.TryGetProperty("isSharedToAll", out var shared) && shared.ValueKind == JsonValueKind.True,
            Metadata = metadata
        };
    }

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
