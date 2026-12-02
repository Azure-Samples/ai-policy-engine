using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;

namespace AIPolicyEngine.Api.Services.Tracing;

public sealed class TraceSpan
{
    public string TraceId { get; set; } = string.Empty;
    public string SpanId { get; set; } = string.Empty;
    public string? ParentId { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>"request" (server span) or "dependency" (client/internal span).</summary>
    public string Kind { get; set; } = string.Empty;
    public DateTime Start { get; set; }
    public double DurationMs { get; set; }
    public bool Success { get; set; }
    public string? ResultCode { get; set; }
    public string? Target { get; set; }
    public string? DependencyType { get; set; }
    public string? Role { get; set; }
    public Dictionary<string, string> Properties { get; set; } = [];
}

public sealed class TraceSummary
{
    public string TraceId { get; set; } = string.Empty;
    public DateTime Start { get; set; }
    public double DurationMs { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Requests { get; set; }
    public int Errors { get; set; }
    public long TotalTokens { get; set; }
    public double CostToUs { get; set; }
    public string? ConversationId { get; set; }
    public string? ClientAppId { get; set; }
    public string? TenantId { get; set; }
    public string? ResultCode { get; set; }
}

public interface ITraceQueryService
{
    bool IsConfigured { get; }
    Task<List<TraceSummary>> ListTracesAsync(string? clientAppId, string? conversationId, int hours, CancellationToken ct);
    Task<List<TraceSpan>> GetTraceAsync(string traceId, int hours, CancellationToken ct);
    Task<List<TraceSpan>> GetConversationAsync(string conversationId, int hours, CancellationToken ct);
}

/// <summary>
/// Reads OTEL spans exported to Application Insights from the backing Log Analytics workspace.
/// </summary>
public sealed partial class TraceQueryService(
    HttpClient httpClient,
    IOptions<TracingOptions> options) : ITraceQueryService
{
    private static readonly TokenCredential Credential = new DefaultAzureCredential();
    private const string Scope = "https://api.loganalytics.io/.default";
    private const string SpanColumns =
        "TimeGenerated, OperationId, Id, ParentId, Name, DurationMs, Success, ResultCode, Target, DependencyType, Properties, AppRoleName, Type";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.Value.LogAnalyticsWorkspaceId);

    [GeneratedRegex("^[A-Za-z0-9._:@\\-]{1,128}$")]
    public static partial Regex SafeValue();

    [GeneratedRegex("^[0-9a-f]{32}$")]
    public static partial Regex TraceIdFormat();

    public async Task<List<TraceSummary>> ListTracesAsync(string? clientAppId, string? conversationId, int hours, CancellationToken ct)
    {
        var filters = "";
        if (!string.IsNullOrWhiteSpace(clientAppId))
            filters += $"| where clientAppId == '{Safe(clientAppId)}'\n";
        if (!string.IsNullOrWhiteSpace(conversationId))
            filters += $"| where conversationId == '{Safe(conversationId)}'\n";

        var kql = $$"""
            AppRequests
            | where TimeGenerated > ago({{hours}}h)
            | extend isGateway = isnotempty(tostring(Properties["{{GatewayTelemetry.ApimSpanIdTag}}"]))
            | where isGateway or (Name has "/api/precheck/" and toint(ResultCode) >= 400)
            | extend conversationId = tostring(Properties["{{GatewayTelemetry.ConversationIdTag}}"]),
                     clientAppId = tostring(Properties["{{GatewayTelemetry.ClientAppIdTag}}"]),
                     tenantId = tostring(Properties["{{GatewayTelemetry.TenantIdTag}}"]),
                     tokens = tolong(Properties["aipolicy.total_tokens"]),
                     cost = todouble(Properties["aipolicy.cost_to_us"])
            {{filters}}| summarize start = min(TimeGenerated),
                        finish = max(TimeGenerated + DurationMs * 1ms),
                        name = take_any(Name),
                        requests = countif(isGateway),
                        errors = countif(Success == false),
                        totalTokens = sum(tokens),
                        costToUs = sum(cost),
                        conversationId = take_anyif(conversationId, isnotempty(conversationId)),
                        clientAppId = take_anyif(clientAppId, isnotempty(clientAppId)),
                        tenantId = take_anyif(tenantId, isnotempty(tenantId)),
                        resultCode = max(ResultCode)
                by OperationId
            | top 200 by start desc
            """;

        var rows = await QueryAsync(kql, ct);
        return rows.Select(row => new TraceSummary
        {
            TraceId = Str(row, "OperationId") ?? string.Empty,
            Start = Date(row, "start"),
            DurationMs = (Date(row, "finish") - Date(row, "start")).TotalMilliseconds,
            Name = Str(row, "name") ?? string.Empty,
            Requests = (int)Num(row, "requests"),
            Errors = (int)Num(row, "errors"),
            TotalTokens = (long)Num(row, "totalTokens"),
            CostToUs = Num(row, "costToUs"),
            ConversationId = NullIfEmpty(Str(row, "conversationId")),
            ClientAppId = NullIfEmpty(Str(row, "clientAppId")),
            TenantId = NullIfEmpty(Str(row, "tenantId")),
            ResultCode = Str(row, "resultCode")
        }).ToList();
    }

    public async Task<List<TraceSpan>> GetTraceAsync(string traceId, int hours, CancellationToken ct)
    {
        if (!TraceIdFormat().IsMatch(traceId))
            throw new ArgumentException("Invalid trace ID", nameof(traceId));

        var kql = $"""
            union AppRequests, AppDependencies
            | where TimeGenerated > ago({hours}h) and OperationId == '{traceId}'
            | project {SpanColumns}
            | order by TimeGenerated asc
            | take 2000
            """;
        return NormalizeParents((await QueryAsync(kql, ct)).Select(MapSpan).ToList());
    }

    public async Task<List<TraceSpan>> GetConversationAsync(string conversationId, int hours, CancellationToken ct)
    {
        var kql = $"""
            let ops = union AppRequests, AppDependencies
                | where TimeGenerated > ago({hours}h)
                | where tostring(Properties["{GatewayTelemetry.ConversationIdTag}"]) == '{Safe(conversationId)}'
                | distinct OperationId;
            union AppRequests, AppDependencies
            | where TimeGenerated > ago({hours}h) and OperationId in (ops)
            | project {SpanColumns}
            | order by TimeGenerated asc
            | take 5000
            """;
        return NormalizeParents((await QueryAsync(kql, ct)).Select(MapSpan).ToList());
    }

    /// <summary>
    /// APIM propagates a span ID that never gets exported; re-parent its children under the synthetic
    /// gateway span (tagged with that ID) and treat spans whose parent is missing as roots.
    /// </summary>
    internal static List<TraceSpan> NormalizeParents(List<TraceSpan> spans)
    {
        var gatewayByApimId = spans
            .Where(span => span.Properties.ContainsKey(GatewayTelemetry.ApimSpanIdTag))
            .GroupBy(span => span.Properties[GatewayTelemetry.ApimSpanIdTag])
            .ToDictionary(group => group.Key, group => group.First().SpanId);
        var ids = spans.Select(span => span.SpanId).ToHashSet();

        foreach (var span in spans)
        {
            if (span.ParentId is not null && gatewayByApimId.TryGetValue(span.ParentId, out var gatewayId) && gatewayId != span.SpanId)
                span.ParentId = gatewayId;
            else if (span.ParentId is not null && !ids.Contains(span.ParentId))
                span.ParentId = null;
        }

        return spans;
    }

    private async Task<List<Dictionary<string, JsonElement>>> QueryAsync(string kql, CancellationToken ct)
    {
        if (!IsConfigured)
            throw new InvalidOperationException("Tracing:LogAnalyticsWorkspaceId is not configured.");

        var token = await Credential.GetTokenAsync(new TokenRequestContext([Scope]), ct);
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"https://api.loganalytics.io/v1/workspaces/{options.Value.LogAnalyticsWorkspaceId}/query")
        {
            Content = JsonContent.Create(new { query = kql })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        using var response = await httpClient.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return ParseTable(document.RootElement);
    }

    internal static List<Dictionary<string, JsonElement>> ParseTable(JsonElement root)
    {
        var rows = new List<Dictionary<string, JsonElement>>();
        if (!root.TryGetProperty("tables", out var tables) || tables.GetArrayLength() == 0)
            return rows;

        var table = tables[0];
        var columns = table.GetProperty("columns").EnumerateArray()
            .Select(column => column.GetProperty("name").GetString()!)
            .ToList();
        foreach (var row in table.GetProperty("rows").EnumerateArray())
        {
            var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            var index = 0;
            foreach (var cell in row.EnumerateArray())
                values[columns[index++]] = cell.Clone();
            rows.Add(values);
        }

        return rows;
    }

    internal static TraceSpan MapSpan(Dictionary<string, JsonElement> row) => new()
    {
        TraceId = Str(row, "OperationId") ?? string.Empty,
        SpanId = Str(row, "Id") ?? string.Empty,
        ParentId = NullIfEmpty(Str(row, "ParentId")),
        Name = Str(row, "Name") ?? string.Empty,
        Kind = Str(row, "Type") == "AppRequests" ? "request" : "dependency",
        Start = Date(row, "TimeGenerated"),
        DurationMs = Num(row, "DurationMs"),
        Success = row.TryGetValue("Success", out var success) && success.ValueKind == JsonValueKind.True,
        ResultCode = NullIfEmpty(Str(row, "ResultCode")),
        Target = NullIfEmpty(Str(row, "Target")),
        DependencyType = NullIfEmpty(Str(row, "DependencyType")),
        Role = NullIfEmpty(Str(row, "AppRoleName")),
        Properties = ParseProperties(Str(row, "Properties"))
    };

    private static Dictionary<string, string> ParseProperties(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.EnumerateObject().ToDictionary(
                property => property.Name,
                property => property.Value.ValueKind == JsonValueKind.String
                    ? property.Value.GetString() ?? string.Empty
                    : property.Value.GetRawText());
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string Safe(string value) =>
        SafeValue().IsMatch(value) ? value : throw new ArgumentException("Value contains unsupported characters");

    private static string? Str(Dictionary<string, JsonElement> row, string name) =>
        row.TryGetValue(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText()
            : null;

    private static double Num(Dictionary<string, JsonElement> row, string name) =>
        row.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0;

    private static DateTime Date(Dictionary<string, JsonElement> row, string name) =>
        DateTime.TryParse(Str(row, name), null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var value)
            ? value
            : default;

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
