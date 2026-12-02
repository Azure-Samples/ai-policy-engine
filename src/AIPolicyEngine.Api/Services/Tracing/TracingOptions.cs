namespace AIPolicyEngine.Api.Services.Tracing;

public sealed class TracingOptions
{
    /// <summary>Log Analytics workspace (customer) ID backing Application Insights; enables the trace dashboard.</summary>
    public string LogAnalyticsWorkspaceId { get; set; } = string.Empty;

    /// <summary>Capture prompt/completion content on gateway spans (always redacted when <see cref="Redaction"/> is on).</summary>
    public bool CaptureContent { get; set; } = true;

    /// <summary>Redact secrets and PII from gateway span attributes before export.</summary>
    public bool Redaction { get; set; } = true;
}
