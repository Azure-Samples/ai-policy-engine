using AIPolicyEngine.Api.Services;
using AIPolicyEngine.Api.Services.Tracing;

namespace AIPolicyEngine.Api.Endpoints;

public static class TraceEndpoints
{
    public static IEndpointRouteBuilder MapTraceEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/traces", ListTraces)
            .WithName("ListTraces")
            .WithDescription("List recent gateway traces from Application Insights")
            .RequireAuthorization("AdminPolicy");

        routes.MapGet("/api/traces/{traceId}", GetTrace)
            .WithName("GetTrace")
            .WithDescription("Get all spans for a trace")
            .RequireAuthorization("AdminPolicy");

        routes.MapGet("/api/conversations/{conversationId}", GetConversation)
            .WithName("GetConversation")
            .WithDescription("Get all spans for every trace in an X-Conversation-Id conversation")
            .RequireAuthorization("AdminPolicy");

        return routes;
    }

    private static Task<IResult> ListTraces(
        ITraceQueryService traces, ILogger<TraceQueryService> logger, CancellationToken ct,
        string? clientAppId = null, string? conversationId = null, int hours = 24) =>
        Run(traces, logger, async () => Results.Json(
            new { configured = true, traces = await traces.ListTracesAsync(clientAppId, conversationId, ClampHours(hours), ct) },
            JsonConfig.Default));

    private static Task<IResult> GetTrace(
        string traceId, ITraceQueryService traces, ILogger<TraceQueryService> logger, CancellationToken ct, int hours = 168) =>
        Run(traces, logger, async () => Results.Json(
            new { configured = true, traceId, spans = await traces.GetTraceAsync(traceId.ToLowerInvariant(), ClampHours(hours), ct) },
            JsonConfig.Default));

    private static Task<IResult> GetConversation(
        string conversationId, ITraceQueryService traces, ILogger<TraceQueryService> logger, CancellationToken ct, int hours = 168) =>
        Run(traces, logger, async () => Results.Json(
            new { configured = true, conversationId, spans = await traces.GetConversationAsync(conversationId, ClampHours(hours), ct) },
            JsonConfig.Default));

    private static int ClampHours(int hours) => Math.Clamp(hours, 1, 24 * 30);

    private static async Task<IResult> Run(ITraceQueryService traces, ILogger logger, Func<Task<IResult>> action)
    {
        if (!traces.IsConfigured)
            return Results.Json(new
            {
                configured = false,
                message = "Tracing:LogAnalyticsWorkspaceId is not configured. Use the Aspire dashboard for local traces."
            }, JsonConfig.Default);

        try
        {
            return await action();
        }
        catch (ArgumentException ex)
        {
            return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status400BadRequest);
        }
        catch (Exception ex) when (ex is HttpRequestException or Azure.Identity.AuthenticationFailedException)
        {
            logger.LogError(ex, "Trace query failed");
            return Results.Json(new { error = "Trace query failed" }, statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
