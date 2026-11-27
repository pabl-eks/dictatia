using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dictatia.Api.AIProcessing.Application;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.AssistantQueries.Application;
using Dictatia.Api.Commitments.Domain;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class AssistantQueryIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    private static readonly JsonSerializerOptions RequestJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task Pending_commitment_query_uses_actor_and_timezone_for_overdue_filter()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var userId = await GetUserIdAsync(client);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var now = DateTime.UtcNow;
        await SeedCommitmentAsync(factory, userId, "Overdue fictional task", today.AddDays(-1), now);
        await SeedCommitmentAsync(factory, userId, "Future fictional task", today.AddDays(10), now);

        var response = await QueryAsync(client, "What are my overdue commitments?", csrf);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("ANSWER", result.Status);
        Assert.Equal("PENDING_COMMITMENTS", result.Intent);
        Assert.Equal("PERSONAL", result.Scope);
        Assert.Equal(1, result.Total);
        Assert.Equal("Overdue fictional task", Assert.Single(result.Items).Title);
    }

    [Fact]
    public async Task Pending_commitments_filter_to_the_local_calendar_week()
    {
        await postgres.ResetAsync();
        var fixedNow = DateTimeOffset.Parse("2026-11-25T12:00:00Z");
        using var factory = CreateFactory(new FakeAssistantQueryIntentInterpreter(), new FixedTimeProvider(fixedNow));
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var userId = await GetUserIdAsync(client);
        await SeedCommitmentAsync(factory, userId, "Previous week task", new DateOnly(2026, 11, 22), fixedNow.UtcDateTime);
        await SeedCommitmentAsync(factory, userId, "This week Monday task", new DateOnly(2026, 11, 23), fixedNow.UtcDateTime);
        await SeedCommitmentAsync(factory, userId, "This week Sunday task", new DateOnly(2026, 11, 29), fixedNow.UtcDateTime);
        await SeedCommitmentAsync(factory, userId, "Next week task", new DateOnly(2026, 11, 30), fixedNow.UtcDateTime);

        var response = await QueryAsync(client, "qué compromisos tengo para esta semana", csrf, "Europe/Madrid");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("PENDING_COMMITMENTS", result.Intent);
        Assert.Equal("PERSONAL", result.Scope);
        Assert.Equal(2, result.Total);
        Assert.Equal(["This week Monday task", "This week Sunday task"], result.Items.Select(item => item.Title).Order().ToArray());
    }

    [Fact]
    public async Task Unresolved_temporal_phrases_ask_for_clarification_instead_of_returning_unfiltered_records()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new FakeAssistantQueryIntentInterpreter());
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var userId = await GetUserIdAsync(client);
        await SeedCommitmentAsync(factory, userId, "Fictional pending task", new DateOnly(2026, 12, 4), DateTime.UtcNow);

        var response = await QueryAsync(client, "mis compromisos para el próximo viernes", csrf, "Europe/Madrid");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("CLARIFICATION", result.Status);
        Assert.Equal("TEMPORAL_REFERENCE_UNRESOLVED", result.ClarificationCode);
        Assert.Empty(result.Items);
        Assert.Equal(0, result.Total);
    }

    [Fact]
    public async Task Upcoming_activity_query_filters_dates_and_authenticated_responsibility()
    {
        await postgres.ResetAsync();
        var fixedNow = DateTimeOffset.Parse("2026-11-25T12:00:00Z");
        using var factory = CreateFactory(new FakeAssistantQueryIntentInterpreter(), new FixedTimeProvider(fixedNow));
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var userId = await GetUserIdAsync(client);
        var otherUserId = await CreateMemberAsync(factory, "assistant-upcoming-member@example.com");
        var customerId = await SeedCustomerAsync(factory, userId, "Fictional Upcoming Customer");
        await SeedActivityAsync(factory, customerId, userId, userId, "This week scheduled visit",
            DateTime.Parse("2026-11-27T10:00:00Z").ToUniversalTime(), fixedNow.UtcDateTime, ActivityStatus.PLANNED);
        await SeedActivityAsync(factory, customerId, userId, userId, "Next week scheduled visit",
            DateTime.Parse("2026-11-30T10:00:00Z").ToUniversalTime(), fixedNow.UtcDateTime, ActivityStatus.PLANNED);
        await SeedActivityAsync(factory, customerId, otherUserId, userId, "Colleague scheduled visit",
            DateTime.Parse("2026-11-28T10:00:00Z").ToUniversalTime(), fixedNow.UtcDateTime, ActivityStatus.PLANNED);

        var response = await QueryAsync(client, "qué visitas tengo programadas esta semana", csrf, "Europe/Madrid");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("UPCOMING_ACTIVITIES", result.Intent);
        Assert.Equal("PERSONAL", result.Scope);
        Assert.Equal(1, result.Total);
        Assert.Equal("This week scheduled visit", Assert.Single(result.Items).Title);
    }

    [Fact]
    public async Task Recent_visit_query_filters_personal_activities_by_authenticated_responsible_user()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var userId = await GetUserIdAsync(client);
        var otherUserId = await CreateMemberAsync(factory, "assistant-member@example.com");
        var now = DateTime.UtcNow;
        var customerId = await SeedCustomerAsync(factory, userId, "Fictional Visit Customer");
        await SeedActivityAsync(factory, customerId, userId, userId, "My fictional visit", now.AddDays(-2), now);
        await SeedActivityAsync(factory, customerId, otherUserId, userId, "Team fictional visit", now.AddDays(-1), now);

        var response = await QueryAsync(client, "Show my recent visits", csrf, "UTC");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("RECENT_VISITS", result.Intent);
        Assert.Equal("PERSONAL", result.Scope);
        Assert.Equal(1, result.Total);
        Assert.Equal("My fictional visit", Assert.Single(result.Items).Title);
    }

    [Fact]
    public async Task Recent_call_follow_up_resolves_customer_ordinal_and_returns_compact_revalidated_context()
    {
        await postgres.ResetAsync();
        var interpreter = new FixedInterpreter(new AssistantQueryInterpretation(
            AssistantQueryIntent.CUSTOMER_LAST_CALL, AssistantQueryScope.TEAM, CustomerReferenceOrdinal: 2));
        using var factory = CreateFactory(interpreter);
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var userId = await GetUserIdAsync(client);
        var firstCustomerId = await SeedCustomerAsync(factory, userId, "First Fictional Customer");
        var secondCustomerId = await SeedCustomerAsync(factory, userId, "Second Fictional Customer");
        var now = DateTime.UtcNow;
        await SeedActivityAsync(factory, firstCustomerId, userId, userId, "First customer call", now.AddDays(-2), now, type: ActivityType.CALL);
        await SeedActivityAsync(factory, secondCustomerId, userId, userId, "Second customer call", now.AddDays(-1), now, type: ActivityType.CALL);
        var csrf = await GetCsrfAsync(client);
        var context = new AssistantQueryConversationContext(AssistantQueryIntent.CUSTOMER_ACTIVITY_GAPS, AssistantQueryScope.TEAM,
            null, null, null, [new(1, firstCustomerId), new(2, secondCustomerId)]);

        var response = await QueryAsync(client, "When was the last call with the second customer?", csrf, "UTC", conversationContext: context);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("CUSTOMER_LAST_CALL", result.Intent);
        Assert.Equal("Second customer call", Assert.Single(result.Items).Title);
        Assert.Equal(secondCustomerId, result.Items[0].CustomerId);
        Assert.Equal("CALL", result.ConversationContext!.ActivityType);
        Assert.Equal(secondCustomerId, Assert.Single(result.ConversationContext.CustomerReferences).CustomerId);

        var staleContext = context with { CustomerReferences = [new(2, Guid.NewGuid())] };
        var stale = await QueryAsync(client, "When was the last call with the second customer?", csrf, "UTC", conversationContext: staleContext);
        var staleResult = (await stale.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal(HttpStatusCode.OK, stale.StatusCode);
        Assert.Equal("CLARIFICATION", staleResult.Status);
        Assert.Equal("AMBIGUOUS_CUSTOMER", staleResult.ClarificationCode);
        Assert.Empty(staleResult.Items);
    }

    [Fact]
    public async Task Recent_call_query_requires_activity_read_scope()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new FixedInterpreter(
            new AssistantQueryInterpretation(AssistantQueryIntent.RECENT_CALLS, AssistantQueryScope.TEAM)));
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var secret = await CreateIntegrationCredentialAsync(admin, "assistant-customer-only-call", "customers.read", "assistant-call-scope-0001");
        using var integration = factory.CreateClient();
        integration.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);

        var denied = await QueryAsync(integration, "What calls did the team make?", csrf: null);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task Follow_up_can_change_from_visits_to_calls_while_preserving_the_resolved_date_range()
    {
        await postgres.ResetAsync();
        var now = DateTimeOffset.Parse("2026-11-25T12:00:00Z");
        using var factory = CreateFactory(new FakeAssistantQueryIntentInterpreter(), new FixedTimeProvider(now));
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var userId = await GetUserIdAsync(client);
        var customerId = await SeedCustomerAsync(factory, userId, "Fictional Follow-up Customer");
        await SeedActivityAsync(factory, customerId, userId, userId, "This week visit", DateTime.Parse("2026-11-24T10:00:00Z").ToUniversalTime(), now.UtcDateTime);
        await SeedActivityAsync(factory, customerId, userId, userId, "Last week visit", DateTime.Parse("2026-11-20T10:00:00Z").ToUniversalTime(), now.UtcDateTime);
        await SeedActivityAsync(factory, customerId, userId, userId, "This week call", DateTime.Parse("2026-11-24T11:00:00Z").ToUniversalTime(), now.UtcDateTime, type: ActivityType.CALL);
        await SeedActivityAsync(factory, customerId, userId, userId, "Last week call", DateTime.Parse("2026-11-20T11:00:00Z").ToUniversalTime(), now.UtcDateTime, type: ActivityType.CALL);
        var csrf = await GetCsrfAsync(client);

        var first = await QueryAsync(client, "Show completed visits the team made this week", csrf, "UTC");
        var firstResult = (await first.Content.ReadFromJsonAsync<QueryResponse>())!;
        var responseContext = firstResult.ConversationContext!;
        var semanticContext = new AssistantQueryConversationContext(
            Enum.Parse<AssistantQueryIntent>(responseContext.Intent), Enum.Parse<AssistantQueryScope>(responseContext.Scope),
            responseContext.FromDate, responseContext.ToDate,
            responseContext.ActivityType is null ? null : Enum.Parse<AssistantQueryActivityType>(responseContext.ActivityType),
            responseContext.CustomerReferences.Select(reference => new AssistantQueryCustomerReference(reference.Ordinal, reference.CustomerId)).ToArray());

        var followUp = await QueryAsync(client, "And calls?", csrf, "UTC", conversationContext: semanticContext);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, followUp.StatusCode);
        var result = (await followUp.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("RECENT_CALLS", result.Intent);
        Assert.Equal(1, result.Total);
        Assert.Equal("This week call", Assert.Single(result.Items).Title);
    }

    [Fact]
    public async Task Customer_gaps_are_computed_from_completed_activity_and_named_customer_ambiguity_never_selects_one()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new GapAndAcmeInterpreter());
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var userId = await GetUserIdAsync(client);
        var now = DateTime.UtcNow;
        var visited = await SeedCustomerAsync(factory, userId, "Fictional Visited Customer");
        var gap = await SeedCustomerAsync(factory, userId, "Fictional Customer Without Recent Activity");
        await SeedActivityAsync(factory, visited, userId, userId, "Completed fictional customer activity", now.AddDays(-5), now);

        var gapResponse = await QueryAsync(client, "Which customers have no activity in the last 90 days?", csrf, "UTC");
        Assert.Equal(HttpStatusCode.OK, gapResponse.StatusCode);
        var gapResult = (await gapResponse.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("CUSTOMER_ACTIVITY_GAPS", gapResult.Intent);
        Assert.Equal(1, gapResult.Total);
        Assert.Equal(gap, Assert.Single(gapResult.Items).RecordId);

        await SeedCustomerAsync(factory, userId, "Ambiguous Acme");
        await SeedCustomerAsync(factory, userId, "Ambiguous Acme");
        var ambiguousResponse = await QueryAsync(client, "When was the last visit to Ambiguous Acme?", csrf);
        Assert.Equal(HttpStatusCode.OK, ambiguousResponse.StatusCode);
        var ambiguousResult = (await ambiguousResponse.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("CLARIFICATION", ambiguousResult.Status);
        Assert.Equal("AMBIGUOUS_CUSTOMER", ambiguousResult.ClarificationCode);
        Assert.Equal(2, ambiguousResult.Items.Length);
        Assert.All(ambiguousResult.Items, item => Assert.Equal("CUSTOMER", item.RecordType));
        Assert.Equal(2, ambiguousResult.ConversationContext!.CustomerReferences.Length);

        var selectedResponse = await QueryAsync(client,
            "Use customer number 1 from the candidates to answer my previous question.", csrf, "UTC",
            ToApplicationContext(ambiguousResult.ConversationContext));
        Assert.Equal(HttpStatusCode.OK, selectedResponse.StatusCode);
        var selectedResult = (await selectedResponse.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("ANSWER", selectedResult.Status);
        Assert.Equal("CUSTOMER_LAST_VISIT", selectedResult.Intent);

        await SeedCustomerAsync(factory, userId, "Cliente Demo Este 02, S.L.");
        await SeedCustomerAsync(factory, userId, "Cliente Demo Ebro 05, S.L.");
        await SeedCustomerAsync(factory, userId, "Cliente Demo Sur 04, S.L.");
        await SeedCustomerAsync(factory, userId, "Cliente Demo Centro 01, S.L.");
        await SeedCustomerAsync(factory, userId, "Cliente Demo Costa 07, S.L.");
        var relevantMatch = await QueryAsync(client, "When was the last call with Demo Este 02, S.L.?", csrf);
        Assert.Equal(HttpStatusCode.OK, relevantMatch.StatusCode);
        var relevantResult = (await relevantMatch.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("ANSWER", relevantResult.Status);
        Assert.Equal("CUSTOMER_LAST_CALL", relevantResult.Intent);
        Assert.Empty(relevantResult.Items);
    }

    [Fact]
    public async Task Record_instruction_does_not_create_crm_records_and_voice_transcription_is_transient()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var before = await CountSharedRecordsAsync(factory);

        var instruction = await QueryAsync(client, "Create a new customer called Fictional No Write", csrf);
        Assert.Equal(HttpStatusCode.OK, instruction.StatusCode);
        var proposalRequired = (await instruction.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.True(proposalRequired.Status == "PROPOSAL_REQUIRED", await instruction.Content.ReadAsStringAsync());
        Assert.Equal("RECORD_REVIEW_REQUIRED", proposalRequired.ClarificationCode);
        Assert.Contains("did not create", proposalRequired.AnswerText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await CountSharedRecordsAsync(factory));

        using var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent(CreateWaveAudio()), "audio", "fictional-query.wav");
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/assistant/queries/voice") { Content = content };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        var voice = await client.SendAsync(request);
        Assert.True(voice.StatusCode == HttpStatusCode.OK, await voice.Content.ReadAsStringAsync());
        var voiceResult = (await voice.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("Deterministic simulated voice query.", voiceResult.TranscribedQueryText);
        Assert.Equal(before, await CountSharedRecordsAsync(factory));
        Assert.Equal(0, await CountAiJobsAsync(factory));
    }

    [Fact]
    public async Task Voice_request_returns_bounded_transcript_when_interpretation_fails_after_transcription()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new ThrowingInterpreter());
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        using var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent(CreateWaveAudio()), "audio", "synthetic-query.wav");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/assistant/queries/voice") { Content = content };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        using var problem = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("assistant_query_provider_failure", problem.RootElement.GetProperty("code").GetString());
        Assert.Equal("Deterministic simulated voice query.", problem.RootElement.GetProperty("transcribedQueryText").GetString());
    }

    [Fact]
    public async Task Text_and_voice_requests_accept_fresh_csrf_tokens_across_repeated_operations()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new FakeAssistantQueryIntentInterpreter());
        using var client = factory.CreateClient();
        await BootstrapAsync(client);

        using var first = await QueryAsync(client, "What are my commitments?", await GetCsrfAsync(client));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        using var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent(CreateWaveAudio()), "audio", "synthetic-query.wav");
        using var voiceRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/assistant/queries/voice") { Content = content };
        voiceRequest.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        using var voice = await client.SendAsync(voiceRequest);
        Assert.Equal(HttpStatusCode.OK, voice.StatusCode);
        Assert.Equal("no-store", voice.Headers.CacheControl?.ToString());

        using var last = await QueryAsync(client, "Show recent visits", await GetCsrfAsync(client));
        Assert.Equal(HttpStatusCode.OK, last.StatusCode);
    }

    [Fact]
    public async Task Text_query_accepts_bounded_semantic_context_and_rejects_excessive_references()
    {
        await postgres.ResetAsync();
        var interpreter = new CapturingInterpreter(new AssistantQueryInterpretation(
            AssistantQueryIntent.PENDING_COMMITMENTS, AssistantQueryScope.TEAM));
        using var factory = CreateFactory(interpreter);
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var adminId = await GetUserIdAsync(client);
        await SeedCommitmentAsync(factory, adminId, "Authorized team commitment", new DateOnly(2026, 11, 27), DateTime.UtcNow);

        var conversationContext = new AssistantQueryConversationContext(AssistantQueryIntent.PENDING_COMMITMENTS,
            AssistantQueryScope.TEAM, new DateOnly(2026, 11, 23), new DateOnly(2026, 11, 29), null, []);
        var response = await QueryAsync(client, "Show the team's open commitments", csrf, conversationContext: conversationContext);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal(1, result.Total);
        Assert.Equal("Authorized team commitment", Assert.Single(result.Items).Title);
        Assert.Equal("Show the team's open commitments", interpreter.CurrentQuestion);
        Assert.Equal(conversationContext.Intent, interpreter.ConversationContext!.Intent);
        Assert.Equal(conversationContext.FromDate, interpreter.ConversationContext.FromDate);
        var callsAfterValidQuery = interpreter.CallCount;

        var excessiveReferences = conversationContext with
        {
            CustomerReferences = Enumerable.Range(1, 11).Select(index => new AssistantQueryCustomerReference(index, Guid.NewGuid())).ToArray()
        };
        var tooMany = await QueryAsync(client, "Show team commitments", csrf, conversationContext: excessiveReferences);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooMany.StatusCode);
        Assert.Equal(callsAfterValidQuery, interpreter.CallCount);
    }

    [Fact]
    public async Task Follow_up_revalidates_personal_scope_for_the_current_actor_and_integration()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new FakeAssistantQueryIntentInterpreter());
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var csrf = await GetCsrfAsync(admin);
        const string personalQuestion = "What are my commitments due this week?";

        var first = await QueryAsync(admin, personalQuestion, csrf);
        var firstContext = (await first.Content.ReadFromJsonAsync<QueryResponse>())!.ConversationContext!;
        var conversationContext = ToApplicationContext(firstContext);
        var followUp = await QueryAsync(admin, "And next week?", csrf, conversationContext: conversationContext);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, followUp.StatusCode);
        Assert.Equal("PERSONAL", (await followUp.Content.ReadFromJsonAsync<QueryResponse>())!.Scope);

        var secret = await CreateIntegrationCredentialAsync(admin, "assistant-follow-up", "commitments.read", "assistant-follow-up-0001");
        using var integration = factory.CreateClient();
        integration.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        var denied = await QueryAsync(integration, "And next week?", csrf: null, conversationContext: conversationContext);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        var explicitTeam = await QueryAsync(integration, "And the team next week?", csrf: null, conversationContext: conversationContext);
        Assert.Equal(HttpStatusCode.OK, explicitTeam.StatusCode);
        Assert.Equal("TEAM", (await explicitTeam.Content.ReadFromJsonAsync<QueryResponse>())!.Scope);
    }

    [Fact]
    public async Task Conversation_refinements_preserve_period_scope_overdue_and_exact_customer_filters()
    {
        await postgres.ResetAsync();
        var now = DateTimeOffset.Parse("2026-11-25T12:00:00Z");
        using var factory = CreateFactory(new FakeAssistantQueryIntentInterpreter(), new FixedTimeProvider(now));
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);
        var userId = await GetUserIdAsync(client);
        var acmeId = await SeedCustomerAsync(factory, userId, "Acme");
        var betaId = await SeedCustomerAsync(factory, userId, "Beta Industries");
        await SeedCommitmentAsync(factory, userId, "Acme overdue task", new DateOnly(2026, 11, 24), now.UtcDateTime, acmeId);
        await SeedCommitmentAsync(factory, userId, "Acme this-week task", new DateOnly(2026, 11, 28), now.UtcDateTime, acmeId);
        await SeedCommitmentAsync(factory, userId, "Beta next-month task", new DateOnly(2026, 12, 1), now.UtcDateTime, betaId);

        var first = await QueryAsync(client, "What commitments do I have this week?", csrf, "UTC");
        var firstResult = (await first.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal(2, firstResult.Total);
        Assert.Equal(AssistantQueryRangeKind.CALENDAR_PERIOD.ToString(), firstResult.ConversationContext!.RangeKind);

        var expanded = await QueryAsync(client, "Expand the search to the next eight weeks", csrf, "UTC",
            ToApplicationContext(firstResult.ConversationContext));
        var expandedResult = (await expanded.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal(3, expandedResult.Total);
        Assert.Equal(AssistantQueryRangeKind.MODIFIED_RANGE.ToString(), expandedResult.ConversationContext!.RangeKind);
        Assert.Equal(8, expandedResult.ConversationContext.RangeAmount);

        var team = await QueryAsync(client, "Include the team", csrf, "UTC", ToApplicationContext(expandedResult.ConversationContext));
        var teamResult = (await team.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("TEAM", teamResult.Scope);
        Assert.Equal(3, teamResult.Total);
        Assert.Equal(AssistantQueryTemporalUnit.WEEK.ToString(), teamResult.ConversationContext!.RangeUnit);

        var overdue = await QueryAsync(client, "Only overdue", csrf, "UTC", ToApplicationContext(teamResult.ConversationContext));
        var overdueResult = (await overdue.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.True(overdueResult.ConversationContext!.OverdueOnly);

        var acme = await QueryAsync(client, "And those for Acme?", csrf, "UTC", ToApplicationContext(overdueResult.ConversationContext));
        var acmeResult = (await acme.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal(1, acmeResult.Total);
        Assert.Equal("Acme overdue task", Assert.Single(acmeResult.Items).Title);
        Assert.Equal(acmeId, acmeResult.ConversationContext!.CustomerFilterId);
        Assert.True(acmeResult.ConversationContext.OverdueOnly);

    }

    [Fact]
    public async Task Capability_discovery_preserves_the_last_valid_crm_context()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new ThrowingInterpreter());
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var customerId = Guid.NewGuid();
        var context = new AssistantQueryConversationContext(AssistantQueryIntent.PENDING_COMMITMENTS, AssistantQueryScope.TEAM,
            new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), null, [], true, customerId,
            AssistantQueryRangeKind.ABSOLUTE_RANGE);

        var response = await QueryAsync(client, "¿Qué puedo preguntarte?", await GetCsrfAsync(client), "UTC", context);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("CAPABILITY_DISCOVERY", result.Intent);
        Assert.Equal(customerId, result.ConversationContext!.CustomerFilterId);
        Assert.True(result.ConversationContext.OverdueOnly);
        Assert.Equal(new DateOnly(2026, 11, 1), result.ConversationContext.FromDate);
    }

    [Fact]
    public async Task Unsupported_customer_filter_combination_returns_clarification()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new FixedInterpreter(new AssistantQueryInterpretation(
            AssistantQueryIntent.CUSTOMER_ACTIVITY_GAPS, AssistantQueryScope.TEAM, CustomerName: "Fictional Acme",
            CustomerFilterAction: AssistantQueryCustomerFilterAction.SET_NAME)));
        using var client = factory.CreateClient();
        await BootstrapAsync(client);

        using var response = await QueryAsync(client, "Which customers had a gap for Fictional Acme?", await GetCsrfAsync(client));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal("CLARIFICATION", result.Status);
        Assert.Equal("UNSUPPORTED_INTENT", result.ClarificationCode);
        Assert.Empty(result.Items);
    }

    [Fact]
    public async Task Customer_filtered_commitment_query_requires_customers_read_for_bearer_integration()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new FixedInterpreter(new AssistantQueryInterpretation(
            AssistantQueryIntent.PENDING_COMMITMENTS, AssistantQueryScope.TEAM, CustomerName: "Fictional Acme",
            CustomerFilterAction: AssistantQueryCustomerFilterAction.SET_NAME)));
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var secret = await CreateIntegrationCredentialAsync(admin, "assistant-commitments-only", "commitments.read", "assistant-commitments-only-0001");
        using var integration = factory.CreateClient();
        integration.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);

        using var response = await QueryAsync(integration, "Show Fictional Acme commitments", csrf: null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var problem = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("forbidden", problem.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Voice_query_forwards_structured_context_and_rejects_excessive_context_before_transcription()
    {
        await postgres.ResetAsync();
        var interpreter = new CapturingInterpreter(new AssistantQueryInterpretation(
            AssistantQueryIntent.AMBIGUOUS, AssistantQueryScope.TEAM));
        using var factory = CreateFactory(interpreter);
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var csrf = await GetCsrfAsync(client);

        using (var content = new MultipartFormDataContent())
        {
            content.Add(new ByteArrayContent(CreateWaveAudio()), "audio", "voice-query.wav");
            var conversationContext = new AssistantQueryConversationContext(AssistantQueryIntent.PENDING_COMMITMENTS,
                AssistantQueryScope.TEAM, new DateOnly(2026, 11, 23), new DateOnly(2026, 11, 29), null, []);
            var serializedContext = JsonSerializer.Serialize(conversationContext, RequestJsonOptions);
            Assert.True(serializedContext.Length < 8_192, serializedContext.Length.ToString());
            content.Add(new StringContent(serializedContext), "conversationContext");
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/assistant/queries/voice") { Content = content };
            request.Headers.Add("X-CSRF-TOKEN", csrf);
            using var response = await client.SendAsync(request);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            Assert.Equal(AssistantQueryIntent.PENDING_COMMITMENTS, interpreter.ConversationContext!.Intent);
            Assert.Equal(new DateOnly(2026, 11, 29), interpreter.ConversationContext.ToDate);
        }

        var callsAfterValidVoice = interpreter.CallCount;
        using (var content = new MultipartFormDataContent())
        {
            content.Add(new ByteArrayContent(CreateWaveAudio()), "audio", "voice-query.wav");
            var excessiveReferences = new AssistantQueryConversationContext(AssistantQueryIntent.CUSTOMER_ACTIVITY_GAPS,
                AssistantQueryScope.TEAM, null, null, null,
                Enumerable.Range(1, 11).Select(index => new AssistantQueryCustomerReference(index, Guid.NewGuid())).ToArray());
            content.Add(new StringContent(JsonSerializer.Serialize(excessiveReferences, RequestJsonOptions)), "conversationContext");
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/assistant/queries/voice") { Content = content };
            request.Headers.Add("X-CSRF-TOKEN", csrf);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        }
        Assert.Equal(callsAfterValidVoice, interpreter.CallCount);
    }
    [Fact]
    public async Task Bearer_query_requires_each_intent_read_scope_and_cookie_query_requires_csrf()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new FixedInterpreter(
            new AssistantQueryInterpretation(AssistantQueryIntent.CUSTOMER_ACTIVITY_GAPS, AssistantQueryScope.TEAM)));
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var customerId = await SeedCustomerAsync(factory, await GetUserIdAsync(admin), "Fictional Protected Customer");
        var csrf = await GetCsrfAsync(admin);

        var missingCsrf = await QueryAsync(admin, "Which customers have a gap?", null);
        Assert.Equal(HttpStatusCode.Forbidden, missingCsrf.StatusCode);
        Assert.Equal("no-store", missingCsrf.Headers.CacheControl?.ToString());
        using (var missingCsrfProblem = System.Text.Json.JsonDocument.Parse(await missingCsrf.Content.ReadAsStringAsync()))
            Assert.Equal("csrf_validation_failed", missingCsrfProblem.RootElement.GetProperty("code").GetString());

        using (var voiceContent = new MultipartFormDataContent())
        {
            voiceContent.Add(new ByteArrayContent(CreateWaveAudio()), "audio", "synthetic-query.wav");
            using var voiceRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/assistant/queries/voice") { Content = voiceContent };
            using var missingVoiceCsrf = await admin.SendAsync(voiceRequest);
            Assert.Equal(HttpStatusCode.Forbidden, missingVoiceCsrf.StatusCode);
            Assert.Equal("no-store", missingVoiceCsrf.Headers.CacheControl?.ToString());
            using var voiceProblem = System.Text.Json.JsonDocument.Parse(await missingVoiceCsrf.Content.ReadAsStringAsync());
            Assert.Equal("csrf_validation_failed", voiceProblem.RootElement.GetProperty("code").GetString());
        }

        var secret = await CreateIntegrationCredentialAsync(admin, "assistant-read", "activities.read", "assistant-read-0001");
        using var integration = factory.CreateClient();
        integration.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        var denied = await QueryAsync(integration, "Which customers have no recent activity?", csrf: null);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.DoesNotContain(customerId.ToString("D"), await denied.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Upcoming_activity_query_requires_activities_read_scope()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new FixedInterpreter(
            new AssistantQueryInterpretation(AssistantQueryIntent.UPCOMING_ACTIVITIES, AssistantQueryScope.TEAM)));
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var secret = await CreateIntegrationCredentialAsync(admin, "assistant-customer-only", "customers.read", "assistant-upcoming-scope-0001");
        using var integration = factory.CreateClient();
        integration.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);

        var denied = await QueryAsync(integration, "Show scheduled activities this week", csrf: null, timeZoneId: "UTC");

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task Recent_visit_window_uses_local_calendar_dates_across_the_dst_fallback()
    {
        await postgres.ResetAsync();
        var now = DateTimeOffset.Parse("2026-11-15T23:30:00Z");
        using var factory = CreateFactory(
            new FixedInterpreter(new AssistantQueryInterpretation(AssistantQueryIntent.RECENT_VISITS, AssistantQueryScope.TEAM, 22)),
            new FixedTimeProvider(now));
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        var userId = await GetUserIdAsync(client);
        var customerId = await SeedCustomerAsync(factory, userId, "Fictional DST Customer");
        await SeedActivityAsync(factory, customerId, userId, userId, "Inside Madrid local-day window",
            DateTimeOffset.Parse("2026-10-25T23:30:00Z").UtcDateTime, now.UtcDateTime);
        await SeedActivityAsync(factory, customerId, userId, userId, "Before Madrid local-day window",
            DateTimeOffset.Parse("2026-10-25T21:59:00Z").UtcDateTime, now.UtcDateTime);

        var response = await QueryAsync(client, "Recent visits in the last 22 days", await GetCsrfAsync(client), "Europe/Madrid");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal(1, result.Total);
        Assert.Equal(now.UtcDateTime, result.AsOfUtc);
        Assert.Equal("Inside Madrid local-day window", Assert.Single(result.Items).Title);
    }
    [Fact]
    public async Task Runtime_openapi_matches_assistant_query_operations_and_no_store_responses()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await BootstrapAsync(client);
        using var response = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = document.RootElement.GetProperty("paths");
        var text = paths.GetProperty("/api/v1/assistant/queries").GetProperty("post");
        var voice = paths.GetProperty("/api/v1/assistant/queries/voice").GetProperty("post");
        Assert.Equal("queryAssistant", text.GetProperty("operationId").GetString());
        Assert.Equal("queryAssistantByVoice", voice.GetProperty("operationId").GetString());
        Assert.Equal(2, text.GetProperty("security").GetArrayLength());
        Assert.Contains(text.GetProperty("parameters").EnumerateArray(), parameter => parameter.GetProperty("name").GetString() == "X-CSRF-TOKEN");
        Assert.Equal("no-store", text.GetProperty("responses").GetProperty("200").GetProperty("headers").GetProperty("Cache-Control").GetProperty("schema").GetProperty("enum")[0].GetString());
        foreach (var status in new[] { "422", "502", "503", "504" })
            Assert.Equal("no-store", voice.GetProperty("responses").GetProperty(status).GetProperty("headers").GetProperty("Cache-Control").GetProperty("schema").GetProperty("enum")[0].GetString());
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        Assert.True(schemas.GetProperty("AssistantQueryResponse").GetProperty("properties").TryGetProperty("appliedPeriod", out _));
        Assert.Equal(2_000, schemas.GetProperty("ProblemDetails").GetProperty("properties").GetProperty("transcribedQueryText").GetProperty("maxLength").GetInt32());
        Assert.True(voice.TryGetProperty("requestBody", out var voiceRequestBody), voice.GetRawText());
        var voiceContent = voiceRequestBody.GetProperty("content");
        Assert.True(voiceContent.TryGetProperty("multipart/form-data", out var multipart), voiceContent.GetRawText());
        var mediaSchema = multipart.GetProperty("schema");
        var componentName = mediaSchema.GetProperty("$ref").GetString()!.Split('/').Last();
        var components = document.RootElement.GetProperty("components").GetProperty("schemas");
        var voiceSchema = components.GetProperty(componentName);
        var audioSchema = voiceSchema.GetProperty("properties").GetProperty("audio");
        Assert.True(audioSchema.TryGetProperty("format", out var audioFormat), audioSchema.GetRawText());
        Assert.Equal("binary", audioFormat.GetString());
        var voiceContext = voiceSchema.GetProperty("properties").GetProperty("conversationContext");
        Assert.Equal("string", voiceContext.GetProperty("type").GetString());
        Assert.Equal(8_192, voiceContext.GetProperty("maxLength").GetInt32());
        Assert.Equal("no-store", voice.GetProperty("responses").GetProperty("200").GetProperty("headers").GetProperty("Cache-Control").GetProperty("schema").GetProperty("enum")[0].GetString());
    }
    private WebApplicationFactory<Program> CreateFactory(IAssistantQueryIntentInterpreter? interpreter = null, TimeProvider? timeProvider = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = postgres.Container.GetConnectionString(),
                ["Database:ApplyMigrations"] = "true"
            }));
            if (interpreter is not null || timeProvider is not null)
                builder.ConfigureTestServices(services =>
                {
                    if (interpreter is not null)
                    {
                        services.RemoveAll<IAssistantQueryIntentInterpreter>();
                        services.AddSingleton(interpreter);
                    }
                    if (timeProvider is not null)
                    {
                        services.RemoveAll<TimeProvider>();
                        services.AddSingleton(timeProvider);
                    }
                });
        });

    private static async Task BootstrapAsync(HttpClient client)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/bootstrap")
        {
            Content = JsonContent.Create(new { email = "admin@example.com", displayName = "Query Test Admin", password = "Password123!" })
        };
        request.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(request)).StatusCode);
    }

    private static async Task<Guid> GetUserIdAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<AuthenticatedUser>("/api/v1/auth/me"))!.Id;

    private static async Task<string> GetCsrfAsync(HttpClient client) =>
        (await (await client.GetAsync("/api/v1/auth/csrf")).Content.ReadFromJsonAsync<CsrfToken>())!.Token;

    private static async Task<HttpResponseMessage> QueryAsync(HttpClient client, string text, string? csrf, string? timeZoneId = null,
        AssistantQueryConversationContext? conversationContext = null)
    {
        var body = new Dictionary<string, object?> { ["queryText"] = text, ["timeZoneId"] = timeZoneId };
        if (conversationContext is not null) body["conversationContext"] = conversationContext;
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/assistant/queries")
        {
            Content = JsonContent.Create(body, options: RequestJsonOptions)
        };
        if (csrf is not null) request.Headers.Add("X-CSRF-TOKEN", csrf);
        return await client.SendAsync(request);
    }

    private static AssistantQueryConversationContext ToApplicationContext(ConversationContextResponse response) => new(
        Enum.Parse<AssistantQueryIntent>(response.Intent), Enum.Parse<AssistantQueryScope>(response.Scope), response.FromDate, response.ToDate,
        response.ActivityType is null ? null : Enum.Parse<AssistantQueryActivityType>(response.ActivityType),
        response.CustomerReferences.Select(reference => new AssistantQueryCustomerReference(reference.Ordinal, reference.CustomerId)).ToArray(),
        response.OverdueOnly, response.CustomerFilterId,
        Enum.Parse<AssistantQueryRangeKind>(response.RangeKind),
        response.RangeDirection is null ? null : Enum.Parse<AssistantQueryTemporalDirection>(response.RangeDirection),
        response.RangeUnit is null ? null : Enum.Parse<AssistantQueryTemporalUnit>(response.RangeUnit),
        response.RangeAmount);

    private static async Task<Guid> SeedCustomerAsync(WebApplicationFactory<Program> factory, Guid userId, string legalName)
    {
        var customer = new Customer(legalName, null, null, "ES", null, null, null, null, null, null,
            DateTime.UtcNow, userId, null);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        db.Customers.Add(customer);
        await db.SaveChangesAsync();
        return customer.Id;
    }

    private static async Task SeedCommitmentAsync(WebApplicationFactory<Program> factory, Guid userId, string description, DateOnly dueDate, DateTime nowUtc, Guid? customerId = null)
    {
        var commitment = new Commitment(description, CommitmentCategory.TASK, userId, dueDate, null, customerId,
            DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), userId, null);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        db.Commitments.Add(commitment);
        await db.SaveChangesAsync();
    }

    private static async Task SeedActivityAsync(WebApplicationFactory<Program> factory, Guid customerId,
        Guid responsibleUserId, Guid creatorUserId, string title, DateTime startsAtUtc, DateTime nowUtc,
        ActivityStatus status = ActivityStatus.COMPLETED, ActivityType type = ActivityType.VISIT)
    {
        var activity = new Activity(customerId, title, type, status,
            DateTime.SpecifyKind(startsAtUtc, DateTimeKind.Utc), null, null, null, null,
            responsibleUserId, DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), creatorUserId, null);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        db.Activities.Add(activity);
        await db.SaveChangesAsync();
    }

    private static async Task<Guid> CreateMemberAsync(WebApplicationFactory<Program> factory, string email)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<ApplicationUser>>();
        var user = new ApplicationUser { UserName = email, Email = email, DisplayName = "Query Member" };
        Assert.True((await users.CreateAsync(user, "Password123!")).Succeeded);
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        db.Memberships.Add(new Membership(Instance.SingletonId, user.Id, WorkspaceRole.MEMBER, DateTime.UtcNow));
        await db.SaveChangesAsync();
        return user.Id;
    }

    private static async Task<long> CountSharedRecordsAsync(WebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        return await db.Customers.LongCountAsync() + await db.Activities.LongCountAsync() + await db.Commitments.LongCountAsync();
    }

    private static async Task<int> CountAiJobsAsync(WebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DictatiaDbContext>().AiJobs.CountAsync();
    }

    private static async Task<string> CreateIntegrationCredentialAsync(HttpClient admin, string identifier, string permission, string idempotencyKey)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/integrations")
        {
            Content = JsonContent.Create(new { identifier, name = identifier, credentialName = identifier, permissions = new[] { permission }, expiresInDays = 365 })
        };
        request.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(admin));
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        var response = await admin.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CredentialSecret>())!.Secret;
    }

    private static byte[] CreateWaveAudio()
    {
        const int sampleRate = 8_000;
        const int seconds = 1;
        var dataLength = sampleRate * seconds * 2;
        using var memory = new MemoryStream();
        using var writer = new BinaryWriter(memory, Encoding.ASCII, leaveOpen: true);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataLength);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataLength);
        writer.Write(new byte[dataLength]);
        writer.Flush();
        return memory.ToArray();
    }

    private sealed class GapAndAcmeInterpreter : IAssistantQueryIntentInterpreter
    {
        public Task<AssistantQueryInterpretation> InterpretAsync(string queryText, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = queryText.Contains("no activity", StringComparison.OrdinalIgnoreCase)
                ? new AssistantQueryInterpretation(AssistantQueryIntent.CUSTOMER_ACTIVITY_GAPS, AssistantQueryScope.TEAM, 90)
                : queryText.Contains("Demo Este", StringComparison.OrdinalIgnoreCase)
                    ? new AssistantQueryInterpretation(AssistantQueryIntent.CUSTOMER_LAST_CALL, AssistantQueryScope.TEAM, CustomerName: "Demo Este 02, S.L.")
                    : queryText.Contains("number 1", StringComparison.OrdinalIgnoreCase)
                        ? new AssistantQueryInterpretation(AssistantQueryIntent.CUSTOMER_LAST_VISIT, AssistantQueryScope.TEAM,
                            CustomerReferenceOrdinal: 1, Continuity: AssistantQueryContinuity.REFINEMENT,
                            ScopeAction: AssistantQueryScopeAction.PRESERVE)
                        : new AssistantQueryInterpretation(AssistantQueryIntent.CUSTOMER_LAST_VISIT, AssistantQueryScope.TEAM, CustomerName: "Ambiguous Acme");
            return Task.FromResult(result);
        }
    }
    private sealed class CapturingInterpreter(AssistantQueryInterpretation result) : IAssistantQueryIntentInterpreter
    {
        public string? CurrentQuestion { get; private set; }
        public AssistantQueryConversationContext? ConversationContext { get; private set; }
        public int CallCount { get; private set; }

        public Task<AssistantQueryInterpretation> InterpretAsync(string queryText, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CurrentQuestion = queryText;
            ConversationContext = null;
            CallCount++;
            return Task.FromResult(result);
        }

        public Task<AssistantQueryInterpretation> InterpretAsync(string queryText, AssistantQueryConversationContext? conversationContext,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CurrentQuestion = queryText;
            ConversationContext = conversationContext;
            CallCount++;
            return Task.FromResult(result);
        }
    }
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
    private sealed class ThrowingInterpreter : IAssistantQueryIntentInterpreter
    {
        public Task<AssistantQueryInterpretation> InterpretAsync(string queryText, CancellationToken cancellationToken) =>
            Task.FromException<AssistantQueryInterpretation>(new AssistantQueryInterpreterException("assistant_query_provider_failure"));
    }
    private sealed class FixedInterpreter(AssistantQueryInterpretation interpretation) : IAssistantQueryIntentInterpreter
    {
        public Task<AssistantQueryInterpretation> InterpretAsync(string queryText, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(interpretation);
        }
    }

    private sealed record AuthenticatedUser(Guid Id);
    private sealed record CsrfToken(string Token);
    private sealed record CredentialSecret(string Secret);
    private sealed record QueryResponse(string Status, string Intent, string? Scope, string AnswerText, DateTime AsOfUtc,
        QueryItem[] Items, int Total, bool HasMore, string? ClarificationCode, string? TranscribedQueryText,
        ConversationContextResponse? ConversationContext, AppliedPeriodResponse? AppliedPeriod = null);
    private sealed record QueryItem(string RecordType, Guid RecordId, string Title, string? Detail,
        DateOnly? DueDate, DateTime? StartsAtUtc, string? Status, string Href, Guid? CustomerId);
    private sealed record ConversationContextResponse(string Intent, string Scope, DateOnly? FromDate, DateOnly? ToDate,
        string? ActivityType, CustomerReferenceResponse[] CustomerReferences, bool OverdueOnly = false,
        Guid? CustomerFilterId = null, string RangeKind = "NONE", string? RangeDirection = null,
        string? RangeUnit = null, int? RangeAmount = null);
    private sealed record CustomerReferenceResponse(int Ordinal, Guid CustomerId);
    private sealed record AppliedPeriodResponse(string Kind, string? Direction, string? Unit, int? Amount,
        DateOnly? FromDate, DateOnly? ToDate);
}
