using Dictatia.Api.Activities.Application;
using Dictatia.Api.Activities.Domain;
using Microsoft.Extensions.Options;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class ActivitySummaryTests
{
    [Fact]
    public async Task Valid_notes_are_sent_to_the_generator_and_output_is_trimmed()
    {
        var generator = new StubGenerator(_ => Task.FromResult<string?>("  A concise summary.  "));
        var service = CreateService(generator, enabled: true);

        var result = await service.GenerateAsync(new ActivitySummaryInput("Notes from the form", ActivityType.VISIT), CancellationToken.None);

        Assert.Equal(ActivitySummaryFailure.None, result.Failure);
        Assert.Equal("A concise summary.", result.Summary);
        Assert.Equal("Notes from the form", generator.Input!.Notes);
        Assert.Equal(ActivityType.VISIT, generator.Input.ActivityType);
        Assert.Equal(ActivitySummaryLength.MEDIUM, generator.Input.Length);
    }

    [Theory]
    [InlineData(ActivitySummaryLength.SHORT)]
    [InlineData(ActivitySummaryLength.MEDIUM)]
    [InlineData(ActivitySummaryLength.LONG)]
    public async Task Requested_summary_length_is_forwarded(ActivitySummaryLength length)
    {
        var generator = new StubGenerator(_ => Task.FromResult<string?>("Summary"));
        var result = await CreateService(generator, enabled: true)
            .GenerateAsync(new ActivitySummaryInput("valid notes", null, length), CancellationToken.None);

        Assert.Equal(ActivitySummaryFailure.None, result.Failure);
        Assert.Equal(length, generator.Input!.Length);
    }

    [Fact]
    public async Task Unknown_summary_length_is_rejected_without_provider_call()
    {
        var generator = new StubGenerator(_ => Task.FromResult<string?>("not used"));
        var result = await CreateService(generator, enabled: true)
            .GenerateAsync(new ActivitySummaryInput("valid notes", null, (ActivitySummaryLength)999), CancellationToken.None);

        Assert.Contains("length", result.Errors.Keys);
        Assert.Null(generator.Input);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Blank_notes_are_rejected_without_calling_the_generator(string notes)
    {
        var generator = new StubGenerator(_ => Task.FromResult<string?>("not used"));
        var result = await CreateService(generator, enabled: true)
            .GenerateAsync(new ActivitySummaryInput(notes, null), CancellationToken.None);

        Assert.Equal(ActivitySummaryFailure.None, result.Failure);
        Assert.Contains("notes", result.Errors.Keys);
        Assert.Null(generator.Input);
    }

    [Fact]
    public async Task Notes_over_the_activity_bound_are_rejected()
    {
        var generator = new StubGenerator(_ => Task.FromResult<string?>("not used"));
        var result = await CreateService(generator, enabled: true)
            .GenerateAsync(new ActivitySummaryInput(new string('n', 20_001), null), CancellationToken.None);

        Assert.Contains("notes", result.Errors.Keys);
        Assert.Null(generator.Input);
    }

    [Fact]
    public async Task Invalid_activity_type_is_rejected_without_provider_call()
    {
        var generator = new StubGenerator(_ => Task.FromResult<string?>("not used"));
        var result = await CreateService(generator, enabled: true)
            .GenerateAsync(new ActivitySummaryInput("valid notes", (ActivityType)999), CancellationToken.None);

        Assert.Contains("activityType", result.Errors.Keys);
        Assert.Null(generator.Input);
    }

    [Fact]
    public async Task Disabled_generation_does_not_call_the_provider()
    {
        var generator = new StubGenerator(_ => Task.FromResult<string?>("not used"));
        var result = await CreateService(generator, enabled: false)
            .GenerateAsync(new ActivitySummaryInput("valid notes", null), CancellationToken.None);

        Assert.Equal(ActivitySummaryFailure.Disabled, result.Failure);
        Assert.Null(generator.Input);
    }

    [Fact]
    public async Task Empty_or_overlong_provider_output_is_rejected_without_truncation()
    {
        var empty = new StubGenerator(_ => Task.FromResult<string?>("  "));
        var emptyResult = await CreateService(empty, enabled: true)
            .GenerateAsync(new ActivitySummaryInput("valid notes", null), CancellationToken.None);
        Assert.Equal(ActivitySummaryFailure.InvalidProviderResponse, emptyResult.Failure);

        var overlong = new StubGenerator(_ => Task.FromResult<string?>(new string('s', 2_001)));
        var overlongResult = await CreateService(overlong, enabled: true)
            .GenerateAsync(new ActivitySummaryInput("valid notes", null), CancellationToken.None);
        Assert.Equal(ActivitySummaryFailure.InvalidProviderResponse, overlongResult.Failure);
        Assert.Null(overlongResult.Summary);
    }

    [Fact]
    public async Task Provider_unavailability_is_mapped_to_a_safe_failure()
    {
        var generator = new StubGenerator(_ => throw new ActivitySummaryGeneratorUnavailableException());
        var result = await CreateService(generator, enabled: true)
            .GenerateAsync(new ActivitySummaryInput("valid notes", null), CancellationToken.None);

        Assert.Equal(ActivitySummaryFailure.Unavailable, result.Failure);
    }

    [Fact]
    public async Task Provider_errors_and_timeouts_are_mapped_without_leaking_details()
    {
        var providerError = new StubGenerator(_ => throw new ActivitySummaryGeneratorException());
        var providerResult = await CreateService(providerError, enabled: true)
            .GenerateAsync(new ActivitySummaryInput("valid notes", null), CancellationToken.None);
        Assert.Equal(ActivitySummaryFailure.ProviderFailure, providerResult.Failure);

        var timeout = new StubGenerator(_ => throw new ActivitySummaryGeneratorTimeoutException());
        var timeoutResult = await CreateService(timeout, enabled: true)
            .GenerateAsync(new ActivitySummaryInput("valid notes", null), CancellationToken.None);
        Assert.Equal(ActivitySummaryFailure.Timeout, timeoutResult.Failure);
    }

    [Fact]
    public async Task Request_cancellation_is_propagated_without_becoming_provider_failure()
    {
        using var cancellation = new CancellationTokenSource();
        var generator = new StubGenerator(_ =>
        {
            cancellation.Cancel();
            return Task.FromCanceled<string?>(cancellation.Token);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateService(generator, enabled: true)
                .GenerateAsync(new ActivitySummaryInput("valid notes", null), cancellation.Token));
    }

    private static ActivitySummaryService CreateService(StubGenerator generator, bool enabled) =>
        new(Options.Create(new ActivitySummaryOptions { Enabled = enabled }), generator);

    private sealed class StubGenerator(Func<ActivitySummaryInput, Task<string?>> callback) : IActivitySummaryGenerator
    {
        public ActivitySummaryInput? Input { get; private set; }

        public Task<string?> GenerateAsync(ActivitySummaryInput input, CancellationToken cancellationToken)
        {
            Input = input;
            return callback(input);
        }
    }
}
