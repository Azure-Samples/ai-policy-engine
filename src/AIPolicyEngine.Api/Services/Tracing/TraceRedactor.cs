using System.Text.RegularExpressions;
using AgentGovernance.Mcp;

namespace AIPolicyEngine.Api.Services.Tracing;

/// <summary>
/// Redacts secrets and PII from trace data before export. Credentials are handled by the
/// Agent Governance Toolkit's <see cref="McpCredentialRedactor"/>; PII uses the AGT canonical
/// patterns from policy-engine/policy/lib/patterns.rego (microsoft/agent-governance-toolkit, MIT).
/// </summary>
public static class TraceRedactor
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(200);
    private static readonly McpCredentialRedactor Credentials = new();

    private static readonly (Regex Pattern, string Placeholder)[] Pii =
    [
        (new(@"(?i)\b(?:password|passwd|secret|token|api[_-]?key)\s*[:=]\s*\S+", RegexOptions.Compiled, Timeout), "[REDACTED_SECRET]"),
        (new(@"\b[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}\b", RegexOptions.Compiled, Timeout), "[REDACTED_EMAIL]"),
        (new(@"\b(?:4\d{12}(?:\d{3})?|5[1-5]\d{14})\b", RegexOptions.Compiled, Timeout), "[REDACTED_CREDIT_CARD]"),
        (new(@"\b\d{3}[\s.\-]?\d{2}[\s.\-]?\d{4}\b", RegexOptions.Compiled, Timeout), "[REDACTED_SSN]"),
        (new(@"\b(?:\+?1[\s.\-]?)?\(?\d{3}\)?[\s.\-]?\d{3}[\s.\-]?\d{4}\b", RegexOptions.Compiled, Timeout), "[REDACTED_PHONE]"),
    ];

    public static string Redact(string value)
    {
        if (string.IsNullOrEmpty(value))
            return value;

        var result = Credentials.Redact(value).Sanitized;
        foreach (var (pattern, placeholder) in Pii)
        {
            try
            {
                result = pattern.Replace(result, placeholder);
            }
            catch (RegexMatchTimeoutException)
            {
                return "[REDACTED]";
            }
        }

        return result;
    }
}
