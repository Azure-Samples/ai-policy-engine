using System.Diagnostics;
using Microsoft.Extensions.Options;
using OpenTelemetry;

namespace AIPolicyEngine.Api.Services.Tracing;

/// <summary>
/// Redacts string attributes, status descriptions and event attributes on gateway spans.
/// Must be registered before any exporter so it runs first in OnEnd.
/// </summary>
public sealed class TraceRedactionProcessor(IOptions<TracingOptions> options) : BaseProcessor<Activity>
{
    private static readonly HashSet<string> IdentifierKeys = new(StringComparer.Ordinal)
    {
        GatewayTelemetry.ApimSpanIdTag,
        GatewayTelemetry.ConversationIdTag,
        GatewayTelemetry.ClientAppIdTag,
        GatewayTelemetry.TenantIdTag,
        GatewayTelemetry.CallerSpanIdTag,
        "gen_ai.request.model",
        "gen_ai.response.model",
        "url.path",
        "http.route",
    };

    public override void OnEnd(Activity activity)
    {
        if (!options.Value.Redaction || activity.Source.Name != GatewayTelemetry.SourceName)
            return;

        foreach (var (key, value) in activity.TagObjects.ToList())
        {
            if (value is string text && !IdentifierKeys.Contains(key))
                activity.SetTag(key, TraceRedactor.Redact(text));
        }

        if (!string.IsNullOrEmpty(activity.StatusDescription))
            activity.SetStatus(activity.Status, TraceRedactor.Redact(activity.StatusDescription));
    }
}
