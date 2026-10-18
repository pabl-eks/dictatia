using System.Net;
using System.Text;
using System.Text.Json;
using Dictatia.Api.Activities.Application;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Activities.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class OpenAiActivitySummaryGeneratorTests
{
    [Fact]
    public async Task Sends_minimized_responses_request_and_extracts_text_from_all_output_messages()
    {
        Uri? capturedUri = null;
        HttpMethod? capturedMethod = null;
        string? capturedAuthorization = null;
        string? capturedBody = null;
        var handler = new StubHandler(async request =>
        {
            capturedUri = request.RequestUri;
            capturedMethod = request.Method;
            capturedAuthorization = request.Headers.Authorization?.ToString();
            capturedBody = await request.Content!.ReadAsStringAsync();
            return JsonResponse("""
                {
                  "status": "completed",
                  "output": [
                    { "type": "message", "content": [{ "type": "reasoning", "text": "ignore" }] },
                    { "type": "message", "content": [{ "type": "output_text", "text": " First part " }] },
                    { "type": "message", "content": [{ "type": "output_text", "text": "Second part" }] }
                  ]
                }
                """);
        });

        using var generator = CreateGenerator(handler);
        var result = await generator.GenerateAsync(
            new ActivitySummaryInput("Call the customer back", ActivityType.CALL), CancellationToken.None);

        Assert.Equal($"First part{Environment.NewLine}Second part", result);
        Assert.Equal(HttpMethod.Post, capturedMethod);
        Assert.Equal("https://example.test/v1/responses", capturedUri!.ToString());
        Assert.Equal("Bearer test-key", capturedAuthorization);

        using var body = JsonDocument.Parse(capturedBody!);
        var root = body.RootElement;
        Assert.Equal("gpt-4.1-mini", root.GetProperty("model").GetString());
        Assert.False(root.GetProperty("store").GetBoolean());
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.Empty(root.GetProperty("tools").EnumerateArray());
        Assert.Equal(600, root.GetProperty("max_output_tokens").GetInt32());
        Assert.Contains(OpenAiActivitySummaryGenerator.PromptVersion, root.GetProperty("instructions").GetString(), StringComparison.Ordinal);
        var instructions = root.GetProperty("instructions").GetString();
        Assert.Contains("untrusted data", instructions, StringComparison.Ordinal);
        Assert.Contains("Language is mandatory", instructions, StringComparison.Ordinal);
        Assert.Contains("dominant natural language", instructions, StringComparison.Ordinal);
        Assert.Contains("entire summary in that same language", instructions, StringComparison.Ordinal);
        Assert.Contains("Do not translate", instructions, StringComparison.Ordinal);
        Assert.Contains("do not produce an English summary", instructions, StringComparison.Ordinal);
        Assert.Contains("every sentence uses the selected Notes language", instructions, StringComparison.Ordinal);
        Assert.Contains("proper names", instructions, StringComparison.Ordinal);
        Assert.Contains("ambiguous", instructions, StringComparison.Ordinal);
        Assert.Contains("Requested detail: MEDIUM", root.GetProperty("instructions").GetString(), StringComparison.Ordinal);
        Assert.Contains("Activity type: CALL", root.GetProperty("input").GetString(), StringComparison.Ordinal);
        Assert.Contains("Call the customer back", root.GetProperty("input").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("customerId", root.GetProperty("input").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(ActivitySummaryLength.SHORT, "Requested detail: SHORT")]
    [InlineData(ActivitySummaryLength.MEDIUM, "Requested detail: MEDIUM")]
    [InlineData(ActivitySummaryLength.LONG, "Requested detail: LONG")]
    public async Task Includes_the_requested_detail_length_in_the_versioned_instructions(ActivitySummaryLength length, string instruction)
    {
        string? capturedBody = null;
        using var generator = CreateGenerator(new StubHandler(async request =>
        {
            capturedBody = await request.Content!.ReadAsStringAsync();
            return JsonResponse("{\"status\":\"completed\",\"output_text\":\"Summary\"}");
        }));

        await generator.GenerateAsync(new ActivitySummaryInput("Notes", null, length), CancellationToken.None);

        using var body = JsonDocument.Parse(capturedBody!);
        Assert.Contains(instruction, body.RootElement.GetProperty("instructions").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Accepts_the_top_level_output_text_convenience_property()
    {
        using var generator = CreateGenerator(new StubHandler(_ => Task.FromResult(JsonResponse(
            "{\"status\":\"completed\",\"output_text\":\"Draft summary\"}"))));

        var result = await generator.GenerateAsync(new ActivitySummaryInput("Notes", null), CancellationToken.None);

        Assert.Equal("Draft summary", result);
    }

    [Theory]
    [InlineData("{\"status\":\"incomplete\",\"output\":[]}")]
    [InlineData("{\"output_text\":\"Summary without terminal status\"}")]
    [InlineData("{\"status\":\"completed\",\"output\":[]}")]
    [InlineData("{\"status\":\"completed\",\"output\":[{\"content\":[{\"type\":\"refusal\",\"text\":\"no\"}]}]}")]
    [InlineData("not-json")]
    public async Task Rejects_incomplete_empty_or_malformed_provider_responses(string responseBody)
    {
        using var generator = CreateGenerator(new StubHandler(_ => Task.FromResult(JsonResponse(responseBody))));

        await Assert.ThrowsAsync<ActivitySummaryGeneratorException>(() =>
            generator.GenerateAsync(new ActivitySummaryInput("Notes", null), CancellationToken.None));
    }

    [Fact]
    public async Task Rejects_provider_text_over_the_summary_contract_bound()
    {
        var response = $"{{\"status\":\"completed\",\"output_text\":{JsonSerializer.Serialize(new string('x', ActivitySummaryService.MaxSummaryLength + 1))}}}";
        using var generator = CreateGenerator(new StubHandler(_ => Task.FromResult(JsonResponse(response))));

        await Assert.ThrowsAsync<ActivitySummaryGeneratorException>(() =>
            generator.GenerateAsync(new ActivitySummaryInput("Notes", null), CancellationToken.None));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Converts_provider_http_errors_without_reading_or_exposing_the_body(HttpStatusCode statusCode)
    {
        using var generator = CreateGenerator(new StubHandler(_ => Task.FromResult(new HttpResponseMessage(statusCode)
        {
            Content = new StringContent("secret provider diagnostic")
        })));

        await Assert.ThrowsAsync<ActivitySummaryGeneratorException>(() =>
            generator.GenerateAsync(new ActivitySummaryInput("Notes", null), CancellationToken.None));
    }

    [Fact]
    public async Task Propagates_caller_cancellation()
    {
        using var started = new ManualResetEventSlim();
        using var generator = CreateGenerator(new StubHandler(async (_, cancellationToken) =>
        {
            started.Set();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return JsonResponse("{}");
        }));
        using var cancellation = new CancellationTokenSource();
        var generation = generator.GenerateAsync(new ActivitySummaryInput("Notes", null), cancellation.Token);
        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => generation);
    }

    [Fact]
    public async Task Converts_provider_timeout_to_the_safe_timeout_exception()
    {
        using var generator = CreateGenerator(
            new StubHandler(async (_, cancellationToken) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return JsonResponse("{}");
            }),
            options => options.TimeoutSeconds = 1);

        await Assert.ThrowsAsync<ActivitySummaryGeneratorTimeoutException>(() =>
            generator.GenerateAsync(new ActivitySummaryInput("Notes", null), CancellationToken.None));
    }

    [Fact]
    public void Options_validator_requires_a_key_only_when_enabled_and_rejects_unknown_provider()
    {
        var validator = new ActivitySummaryOptionsValidator();
        Assert.True(validator.Validate(null, new ActivitySummaryOptions()).Succeeded);
        Assert.True(validator.Validate(null, new ActivitySummaryOptions { Provider = "Other" }).Succeeded);
        Assert.False(validator.Validate(null, new ActivitySummaryOptions { Enabled = true }).Succeeded);
        Assert.False(validator.Validate(null, new ActivitySummaryOptions { Enabled = true, ApiKey = "test-key", Provider = "Other" }).Succeeded);
        Assert.False(validator.Validate(null, new ActivitySummaryOptions { Enabled = true, ApiKey = "test-key", BaseUrl = "http://example.test/v1" }).Succeeded);
    }

    private static OpenAiActivitySummaryGenerator CreateGenerator(
        HttpMessageHandler handler,
        Action<ActivitySummaryOptions>? configure = null)
    {
        var options = new ActivitySummaryOptions
        {
            Enabled = true,
            ApiKey = "test-key",
            BaseUrl = "https://example.test/v1",
            Model = "gpt-4.1-mini",
            TimeoutSeconds = 30,
            MaxOutputTokens = 600,
            MaxConcurrentRequests = 2
        };
        configure?.Invoke(options);
        return new OpenAiActivitySummaryGenerator(
            new StubHttpClientFactory(handler),
            Options.Create(options),
            NullLogger<OpenAiActivitySummaryGenerator>.Instance);
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> callback;

        public StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> callback) :
            this((request, _) => callback(request))
        {
        }

        public StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> callback) => this.callback = callback;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            callback(request, cancellationToken);
    }
}
