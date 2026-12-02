using System.Diagnostics;
using System.Text.Json;
using AIPolicyEngine.Api.Models;

namespace AIPolicyEngine.Api.Services.Tracing;

/// <summary>
/// Emits synthetic spans for the APIM gateway hop (and its Azure OpenAI backend call) using
/// timings the APIM policy reports to /api/log. APIM itself cannot export OTEL spans, so these
/// spans complete the waterfall around the engine's own precheck and log spans.
/// </summary>
public static class GatewayTelemetry
{
    public const string SourceName = "AIPolicyEngine.Gateway";
    public const string ConversationIdHeader = "X-Conversation-Id";
    public const string ConversationIdTag = "gen_ai.conversation.id";
    public const string ClientAppIdTag = "aipolicy.client_app_id";
    public const string TenantIdTag = "aipolicy.tenant_id";
    /// <summary>Span ID APIM propagated downstream; children with this parent belong under the gateway span.</summary>
    public const string ApimSpanIdTag = "apim.span_id";
    public const string CallerSpanIdTag = "apim.caller_span_id";
    private const int MaxContentLength = 8192;

    public static readonly ActivitySource Source = new(SourceName);

    public sealed record Usage(
        string Model,
        int PromptTokens,
        int CompletionTokens,
        int TotalTokens,
        decimal CostToUs,
        decimal CostToCustomer,
        string? PlanId);

    public static void RecordGatewayRequest(LogIngestRequest request, Usage usage, bool captureContent)
    {
        var trace = request.Trace;
        if (trace is null || !IsHex(trace.TraceId, 32) || trace.StartTime == default)
            return;

        var hasCaller = IsHex(trace.CallerSpanId, 16);
        var parent = new ActivityContext(
            ActivityTraceId.CreateFromString(trace.TraceId),
            hasCaller ? ActivitySpanId.CreateFromString(trace.CallerSpanId) : default,
            ActivityTraceFlags.Recorded,
            isRemote: true);

        var previous = Activity.Current;
        try
        {
            var start = trace.StartTime.UtcDateTime;
            using var gateway = Source.StartActivity(
                ActivityKind.Server, parent, startTime: start, name: $"{trace.Method} {trace.Path}".Trim());
            if (gateway is null)
                return;

            gateway.SetTag(ApimSpanIdTag, trace.GatewaySpanId);
            if (hasCaller)
                gateway.SetTag(CallerSpanIdTag, trace.CallerSpanId);
            gateway.SetTag("http.request.method", trace.Method);
            gateway.SetTag("url.path", trace.Path);
            gateway.SetTag("http.route", trace.Path);
            gateway.SetTag("http.response.status_code", trace.StatusCode);
            gateway.SetTag(ClientAppIdTag, request.ClientAppId);
            gateway.SetTag(TenantIdTag, request.TenantId);
            if (!string.IsNullOrWhiteSpace(request.ConversationId))
                gateway.SetTag(ConversationIdTag, request.ConversationId);
            gateway.SetTag("gen_ai.request.model", request.DeploymentId);
            gateway.SetTag("gen_ai.response.model", usage.Model);
            gateway.SetTag("gen_ai.usage.input_tokens", usage.PromptTokens);
            gateway.SetTag("gen_ai.usage.output_tokens", usage.CompletionTokens);
            gateway.SetTag("aipolicy.total_tokens", usage.TotalTokens);
            gateway.SetTag("aipolicy.cost_to_us", (double)usage.CostToUs);
            gateway.SetTag("aipolicy.cost_to_customer", (double)usage.CostToCustomer);
            gateway.SetTag("aipolicy.plan_id", usage.PlanId);
            gateway.SetTag("aipolicy.routing_policy_id", request.RoutingPolicyId);
            gateway.SetTag("aipolicy.precheck_ms", Math.Max(0, trace.PrecheckEndMs - trace.PrecheckStartMs));
            if (trace.StatusCode >= 400)
                gateway.SetStatus(ActivityStatusCode.Error, $"HTTP {trace.StatusCode}");

            if (trace.BackendEndMs > trace.BackendStartMs)
            {
                using var backend = Source.StartActivity(
                    ActivityKind.Client, gateway.Context, startTime: start.AddMilliseconds(trace.BackendStartMs),
                    name: $"chat {request.DeploymentId}");
                if (backend is not null)
                {
                    backend.SetTag("gen_ai.system", "az.ai.openai");
                    backend.SetTag("gen_ai.operation.name", "chat");
                    backend.SetTag("gen_ai.request.model", request.DeploymentId);
                    backend.SetTag("gen_ai.response.model", usage.Model);
                    backend.SetTag("gen_ai.usage.input_tokens", usage.PromptTokens);
                    backend.SetTag("gen_ai.usage.output_tokens", usage.CompletionTokens);
                    if (!string.IsNullOrWhiteSpace(request.ConversationId))
                        backend.SetTag(ConversationIdTag, request.ConversationId);
                    if (captureContent)
                    {
                        backend.SetTag("gen_ai.prompt", Truncate(PromptText(request.RequestBody)));
                        backend.SetTag("gen_ai.completion", Truncate(CompletionText(request.ResponseBody)));
                    }
                    if (trace.StatusCode >= 400)
                        backend.SetStatus(ActivityStatusCode.Error, $"HTTP {trace.StatusCode}");
                    backend.SetEndTime(start.AddMilliseconds(trace.BackendEndMs));
                }
            }

            gateway.SetEndTime(start.AddMilliseconds(Math.Max(trace.TotalMs, trace.BackendEndMs)));
        }
        finally
        {
            Activity.Current = previous;
        }
    }

    private static string PromptText(object? body)
    {
        try
        {
            return PurviewAuditService.ExtractPromptText(body);
        }
        catch (InvalidOperationException)
        {
            return body is JsonElement element ? element.GetRawText() : string.Empty;
        }
    }

    private static string CompletionText(OpenAiResponseBody? body) =>
        body?.Choices?.GetRawText() ?? body?.Output?.GetRawText() ?? string.Empty;

    private static string Truncate(string value) =>
        value.Length <= MaxContentLength ? value : value[..MaxContentLength] + "…";

    private static bool IsHex(string? value, int length) =>
        value is not null && value.Length == length && value.All(char.IsAsciiHexDigit) && value.Any(c => c != '0');
}
