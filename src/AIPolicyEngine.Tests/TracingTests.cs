using System.Diagnostics;
using System.Text.Json;
using AIPolicyEngine.Api.Models;
using AIPolicyEngine.Api.Services.Tracing;
using Microsoft.Extensions.Options;

namespace AIPolicyEngine.Tests;

public sealed class TracingTests
{
    [Theory]
    [InlineData("contact jane.doe@contoso.com now", "[REDACTED_EMAIL]")]
    [InlineData("call me at (425) 555-0100", "[REDACTED_PHONE]")]
    [InlineData("ssn 123-45-6789", "[REDACTED_SSN]")]
    [InlineData("card 4111111111111111", "[REDACTED_CREDIT_CARD]")]
    [InlineData("password: hunter2", "[REDACTED_SECRET]")]
    public void Redact_ReplacesPii(string input, string placeholder)
    {
        var result = TraceRedactor.Redact(input);

        Assert.Contains(placeholder, result);
    }

    [Fact]
    public void Redact_RemovesCredentials()
    {
        const string key = "sk-proj-abcdefghijklmnopqrstuvwxyz0123456789ABCD";

        Assert.DoesNotContain(key, TraceRedactor.Redact($"use {key} for auth"));
    }

    [Fact]
    public void Redact_LeavesCleanTextUnchanged()
    {
        const string text = "Summarize the quarterly report in three bullet points.";

        Assert.Equal(text, TraceRedactor.Redact(text));
    }

    [Fact]
    public void RecordGatewayRequest_EmitsRedactedGatewayAndBackendSpans()
    {
        var processor = new TraceRedactionProcessor(Options.Create(new TracingOptions()));
        var spans = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == GatewayTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                processor.OnEnd(activity);
                spans.Add(activity);
            }
        };
        ActivitySource.AddActivityListener(listener);

        var traceId = ActivityTraceId.CreateRandom().ToHexString();
        var request = new LogIngestRequest
        {
            ClientAppId = "app-1",
            TenantId = "tenant-1",
            DeploymentId = "gpt-4o",
            ConversationId = "conv-42",
            RequestBody = JsonSerializer.Deserialize<JsonElement>("""{"messages":[{"role":"user","content":"email bob@contoso.com"}]}"""),
            Trace = new GatewayTraceInfo
            {
                TraceId = traceId,
                GatewaySpanId = "1234567890abcdef",
                StartTime = DateTimeOffset.UtcNow.AddSeconds(-2),
                Method = "POST",
                Path = "/openai/deployments/gpt-4o/chat/completions",
                StatusCode = 200,
                PrecheckStartMs = 1,
                PrecheckEndMs = 20,
                BackendStartMs = 25,
                BackendEndMs = 900,
                TotalMs = 910
            }
        };

        GatewayTelemetry.RecordGatewayRequest(
            request, new GatewayTelemetry.Usage("gpt-4o", 10, 5, 15, 0.01m, 0.02m, "plan-1"), captureContent: true);

        var gateway = Assert.Single(spans, span => span.Kind == ActivityKind.Server && span.TraceId.ToHexString() == traceId);
        var backend = Assert.Single(spans, span => span.Kind == ActivityKind.Client && span.TraceId.ToHexString() == traceId);
        Assert.Equal(gateway.SpanId, backend.ParentSpanId);
        Assert.Equal("conv-42", gateway.GetTagItem(GatewayTelemetry.ConversationIdTag));
        Assert.Equal("1234567890abcdef", gateway.GetTagItem(GatewayTelemetry.ApimSpanIdTag));
        var prompt = Assert.IsType<string>(backend.GetTagItem("gen_ai.prompt"));
        Assert.DoesNotContain("bob@contoso.com", prompt);
        Assert.Contains("[REDACTED_EMAIL]", prompt);
    }

    [Fact]
    public void NormalizeParents_ReparentsApimChildrenAndDropsMissingParents()
    {
        var gateway = new TraceSpan
        {
            SpanId = "gw",
            ParentId = "caller-not-exported",
            Properties = new() { [GatewayTelemetry.ApimSpanIdTag] = "apim" }
        };
        var precheck = new TraceSpan { SpanId = "pre", ParentId = "apim" };
        var redis = new TraceSpan { SpanId = "redis", ParentId = "pre" };

        TraceQueryService.NormalizeParents([gateway, precheck, redis]);

        Assert.Null(gateway.ParentId);
        Assert.Equal("gw", precheck.ParentId);
        Assert.Equal("pre", redis.ParentId);
    }

    [Fact]
    public void FoundryGatewayConnection_BuildsOAuthBodyWithStringifiedMetadata()
    {
        var request = new GatewayConnectionRequest
        {
            Name = "ai-gateway",
            Target = "https://contoso-apim.azure-api.net/jwt/openai",
            AuthType = "OAuth2",
            ClientId = "client",
            ClientSecret = "secret",
            TokenUrl = "https://login.microsoftonline.com/t/oauth2/v2.0/token",
            Scopes = ["api://gateway/.default"],
            CustomHeaders = new() { ["X-Conversation-Id"] = "{{conversationId}}" },
            Models = [new GatewayModel { Name = "gpt-4o-prod", Model = "gpt-4o", Version = "2024-11-20" }]
        };

        Assert.Empty(FoundryGatewayConnection.Validate(request));
        var json = JsonSerializer.SerializeToElement(FoundryGatewayConnection.BuildBody(request)).GetProperty("properties");

        Assert.Equal("ModelGateway", json.GetProperty("category").GetString());
        Assert.Equal("secret", json.GetProperty("credentials").GetProperty("clientSecret").GetString());
        Assert.Equal("api://gateway/.default", json.GetProperty("scopes")[0].GetString());
        var metadata = json.GetProperty("metadata");
        Assert.Equal("true", metadata.GetProperty("deploymentInPath").GetString());
        var models = JsonDocument.Parse(metadata.GetProperty("models").GetString()!).RootElement;
        Assert.Equal("gpt-4o", models[0].GetProperty("properties").GetProperty("model").GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.String, metadata.GetProperty("customHeaders").ValueKind);
        Assert.False(metadata.TryGetProperty("modelDiscovery", out _));
    }

    [Fact]
    public void FoundryGatewayConnection_RejectsInvalidRequests()
    {
        var errors = FoundryGatewayConnection.Validate(new GatewayConnectionRequest
        {
            Name = "x",
            Target = "http://insecure",
            AuthType = "ApiKey",
            Models = [new GatewayModel { Name = "a", Model = "b" }],
            ModelDiscovery = new GatewayModelDiscovery()
        });

        Assert.Equal(4, errors.Count);
        Assert.Matches(FoundryGatewayConnection.ProjectIdFormat(),
            "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg/providers/Microsoft.CognitiveServices/accounts/acct/projects/proj");
        Assert.DoesNotMatch(FoundryGatewayConnection.ProjectIdFormat(), "/subscriptions/x/../../evil");
    }
}
