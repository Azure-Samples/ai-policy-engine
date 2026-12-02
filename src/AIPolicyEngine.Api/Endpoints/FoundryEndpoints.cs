using AIPolicyEngine.Api.Models;
using AIPolicyEngine.Api.Services;
using Microsoft.Extensions.Options;

namespace AIPolicyEngine.Api.Endpoints;

public static class FoundryEndpoints
{
    public static IEndpointRouteBuilder MapFoundryEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/foundry").RequireAuthorization("AdminPolicy");

        group.MapGet("/gateway-defaults", GetGatewayDefaults)
            .WithName("GetFoundryGatewayDefaults")
            .WithDescription("Suggested target, token URL, and scope for Foundry ModelGateway connections");
        group.MapGet("/projects", ListProjects)
            .WithName("ListFoundryProjects")
            .WithDescription("List Foundry projects on discovered AIServices accounts");
        group.MapGet("/connections", ListConnections)
            .WithName("ListFoundryGatewayConnections")
            .WithDescription("List ModelGateway connections on a Foundry project");
        group.MapPut("/connections", UpsertConnection)
            .WithName("UpsertFoundryGatewayConnection")
            .WithDescription("Create or update a ModelGateway connection pointing a Foundry project at this gateway");
        group.MapDelete("/connections/{name}", DeleteConnection)
            .WithName("DeleteFoundryGatewayConnection")
            .WithDescription("Delete a ModelGateway connection from a Foundry project");

        return routes;
    }

    private static IResult GetGatewayDefaults(IOptions<FoundryDiscoveryOptions> foundry, IConfiguration configuration)
    {
        var options = foundry.Value;
        var isKeycloak = string.Equals(configuration["AuthProvider"], "Keycloak", StringComparison.OrdinalIgnoreCase);
        var tenantId = configuration["AzureAd:TenantId"];
        var tokenUrl = isKeycloak
            ? $"{configuration["Keycloak:Authority"]?.TrimEnd('/')}/protocol/openid-connect/token"
            : string.IsNullOrWhiteSpace(tenantId) ? "" : $"https://login.microsoftonline.com/{tenantId}/oauth2/v2.0/token";
        var scopes = !isKeycloak && !string.IsNullOrWhiteSpace(options.GatewayAppId)
            ? new[] { $"api://{options.GatewayAppId}/.default" }
            : [];

        return Results.Json(new
        {
            target = options.GatewayUrl,
            authType = "OAuth2",
            tokenUrl,
            scopes,
            deploymentInPath = true,
            inferenceApiVersion = "2024-10-21"
        }, JsonConfig.Default);
    }

    private static Task<IResult> ListProjects(IDeploymentDiscoveryService discovery, ILogger<GatewayConnectionInfo> logger, CancellationToken ct) =>
        Run(logger, async () => Results.Json(await discovery.ListFoundryProjectsAsync(ct), JsonConfig.Default));

    private static Task<IResult> ListConnections(
        string projectId, IDeploymentDiscoveryService discovery, ILogger<GatewayConnectionInfo> logger, CancellationToken ct) =>
        Run(logger, async () => Results.Json(await discovery.ListGatewayConnectionsAsync(projectId, ct), JsonConfig.Default));

    private static Task<IResult> UpsertConnection(
        string projectId, GatewayConnectionRequest request, IDeploymentDiscoveryService discovery,
        ILogger<GatewayConnectionInfo> logger, CancellationToken ct) =>
        Run(logger, async () => Results.Json(
            await discovery.UpsertGatewayConnectionAsync(projectId, request, ct), JsonConfig.Default));

    private static Task<IResult> DeleteConnection(
        string name, string projectId, IDeploymentDiscoveryService discovery, ILogger<GatewayConnectionInfo> logger, CancellationToken ct) =>
        Run(logger, async () =>
        {
            await discovery.DeleteGatewayConnectionAsync(projectId, name, ct);
            return Results.NoContent();
        });

    private static async Task<IResult> Run(ILogger logger, Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (ArgumentException ex)
        {
            return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status400BadRequest);
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(ex, "Foundry ARM request failed");
            var status = ex.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized
                ? StatusCodes.Status403Forbidden
                : StatusCodes.Status502BadGateway;
            return Results.Json(new { error = ex.Message }, statusCode: status);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Azure.Identity.AuthenticationFailedException)
        {
            logger.LogError(ex, "Foundry request failed");
            return Results.Json(new { error = "Foundry request failed" }, statusCode: StatusCodes.Status500InternalServerError);
        }
    }
}
