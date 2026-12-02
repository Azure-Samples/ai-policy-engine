namespace AIPolicyEngine.Api.Models;

/// <summary>
/// Represents the log data received from the APIM outbound policy.
/// Contains Entra JWT claims (tid, aud, azp) for tenant-based chargeback tracking.
/// </summary>
public sealed class LogIngestRequest
{
    /// <summary>Entra tenant ID (tid claim from JWT).</summary>
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Client application ID (azp claim from JWT).</summary>
    public string ClientAppId { get; set; } = string.Empty;

    /// <summary>Token audience (aud claim from JWT).</summary>
    public string Audience { get; set; } = string.Empty;

    /// <summary>Azure OpenAI deployment ID from the request URL path.</summary>
    public string DeploymentId { get; set; } = string.Empty;

    /// <summary>Raw request body forwarded from APIM (for Purview evaluation).</summary>
    public object? RequestBody { get; set; }

    /// <summary>Parsed response body from Azure OpenAI.</summary>
    public OpenAiResponseBody? ResponseBody { get; set; }

    /// <summary>Routing policy ID from precheck (persisted to audit trail).</summary>
    public string? RoutingPolicyId { get; set; }

    /// <summary>APIM request ID (context.RequestId) for correlation and deduplication.</summary>
    public string? CorrelationId { get; set; }

    /// <summary>Resolved access profile ID from precheck.</summary>
    public string? AccessProfileId { get; set; }

    /// <summary>Resolved plan ID from precheck.</summary>
    public string? PlanId { get; set; }

    /// <summary>API identifier used during precheck resolution.</summary>
    public string? ApiId { get; set; }

    /// <summary>Operation identifier used during precheck resolution.</summary>
    public string? OperationId { get; set; }

    /// <summary>Caller-supplied X-Conversation-Id header grouping multiple requests into one conversation.</summary>
    public string? ConversationId { get; set; }

    /// <summary>W3C trace context and gateway timings captured by the APIM policy.</summary>
    public GatewayTraceInfo? Trace { get; set; }
}

/// <summary>
/// Gateway timings (milliseconds since the APIM request started) used to emit synthetic gateway spans.
/// </summary>
public sealed class GatewayTraceInfo
{
    public string TraceId { get; set; } = string.Empty;
    /// <summary>Span ID APIM propagated downstream in its traceparent header.</summary>
    public string GatewaySpanId { get; set; } = string.Empty;
    /// <summary>Caller's span ID when the client sent a traceparent header.</summary>
    public string? CallerSpanId { get; set; }
    public DateTimeOffset StartTime { get; set; }
    public string Method { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public int StatusCode { get; set; }
    public double PrecheckStartMs { get; set; }
    public double PrecheckEndMs { get; set; }
    public double BackendStartMs { get; set; }
    public double BackendEndMs { get; set; }
    public double TotalMs { get; set; }
}
