using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Testcontainers.PostgreSql;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class PostgresFixture : IAsyncLifetime
{
    public PostgreSqlContainer Container { get; } = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("dictatia_test")
        .WithUsername("dictatia_test")
        .WithPassword("dictatia_test_password")
        .Build();

    public Task InitializeAsync() => Container.StartAsync();

    public async Task DisposeAsync() => await Container.DisposeAsync();
}

public sealed class HealthAndProblemDetailsTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Liveness_is_healthy_without_database_access()
    {
        using var factory = CreateFactory("Host=127.0.0.1;Port=1;Database=missing;Username=missing;Password=missing");
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", (await response.Content.ReadFromJsonAsync<HealthPayload>())?.Status);
    }

    [Fact]
    public async Task Readiness_is_healthy_against_a_real_postgresql_container()
    {
        using var factory = CreateFactory(postgres.Container.GetConnectionString());
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", (await response.Content.ReadFromJsonAsync<HealthPayload>())?.Status);
    }

    [Fact]
    public async Task Readiness_is_unhealthy_without_postgresql_and_does_not_leak_connection_details()
    {
        const string connectionString = "Host=127.0.0.1;Port=1;Database=private_db;Username=private_user;Password=private_password";
        using var factory = CreateFactory(connectionString);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/ready");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("Unhealthy", body, StringComparison.Ordinal);
        Assert.DoesNotContain("private_password", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("connectionstring", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Missing_api_route_returns_rfc9457_problem_details()
    {
        using var factory = CreateFactory("Host=127.0.0.1;Port=1;Database=missing;Username=missing;Password=missing");
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/not-implemented");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("http_error", body, StringComparison.Ordinal);
        Assert.Contains("correlationId", body, StringComparison.Ordinal);
        Assert.DoesNotContain("StackTrace", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private_password", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Internal_error_returns_sanitized_rfc9457_problem_details()
    {
        using var factory = CreateFactory("Host=127.0.0.1;Port=1;Database=missing;Username=missing;Password=missing");
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/__test__/throw");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("internal_error", body, StringComparison.Ordinal);
        Assert.DoesNotContain("test-internal-detail", body, StringComparison.Ordinal);
        Assert.DoesNotContain("StackTrace", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Generated_openapi_document_is_available()
    {
        using var factory = CreateFactory("Host=127.0.0.1;Port=1;Database=missing;Username=missing;Password=missing");
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/openapi/v1.json");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Dictatia API", body, StringComparison.Ordinal);
        Assert.Contains("/health/live", body, StringComparison.Ordinal);
        Assert.Contains("/health/ready", body, StringComparison.Ordinal);
        Assert.Contains("/api/v1/auth/bootstrap", body, StringComparison.Ordinal);
        Assert.Contains("/api/v1/auth/csrf", body, StringComparison.Ordinal);
        Assert.Contains("/api/v1/admin/invitations", body, StringComparison.Ordinal);
        Assert.Contains("/api/v1/auth/invitations/otp/request", body, StringComparison.Ordinal);
        Assert.Contains("/api/v1/auth/invitations/accept", body, StringComparison.Ordinal);
        Assert.Contains("/api/v1/customers", body, StringComparison.Ordinal);
        Assert.Contains("/api/v1/commercial-groups", body, StringComparison.Ordinal);

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        Assert.StartsWith("3.1.", root.GetProperty("openapi").GetString());
        var paths = root.GetProperty("paths");
        foreach (var path in new[]
                 {
                     "/api/v1/customers",
                     "/api/v1/customers/{customerId}",
                     "/api/v1/customers/{customerId}/addresses",
                     "/api/v1/customers/{customerId}/contacts",
                     "/api/v1/customers/{customerId}/contacts/{contactId}",
                     "/api/v1/activities",
                     "/api/v1/customers/{customerId}/activities",
                      "/api/v1/ai/activity-summary",
                     "/api/v1/ai/activity-summary/capability",
                     "/api/v1/users/active",
                     "/api/v1/commercial-groups",
                     "/api/v1/commercial-groups/{groupId}",
                     "/api/v1/commitments",
                     "/api/v1/commitments/{commitmentId}",
                     "/api/v1/private-notes",
                     "/api/v1/private-notes/{noteId}",
                     "/api/v1/admin/integrations",
                     "/api/v1/admin/integrations/{integrationId}/credentials",
                     "/api/v1/admin/demo-data/seed"
                 })
        {
            Assert.True(paths.TryGetProperty(path, out _), $"Runtime OpenAPI is missing {path}.");
        }

        var summaryOperation = paths.GetProperty("/api/v1/ai/activity-summary").GetProperty("post");
        Assert.Equal("generateActivitySummary", summaryOperation.GetProperty("operationId").GetString());
        AssertCookieAndBearerSecurity(summaryOperation);
        AssertParameter(summaryOperation, "X-CSRF-TOKEN");
        var summaryCsrf = summaryOperation.GetProperty("parameters").EnumerateArray()
            .Single(parameter => parameter.GetProperty("name").GetString() == "X-CSRF-TOKEN");
        Assert.False(summaryCsrf.TryGetProperty("required", out var summaryCsrfRequired) && summaryCsrfRequired.GetBoolean());
        Assert.DoesNotContain(summaryOperation.GetProperty("parameters").EnumerateArray(), parameter =>
            parameter.GetProperty("name").GetString() is "Idempotency-Key" or "If-Match");
        foreach (var status in new[] { "200", "400", "401", "403", "413", "422", "429", "502", "503", "504" })
            Assert.True(summaryOperation.GetProperty("responses").TryGetProperty(status, out _),
                $"Runtime OpenAPI is missing AI summary response {status}.");

        var runtimeSchemas = root.GetProperty("components").GetProperty("schemas");
        var seedOperation = paths.GetProperty("/api/v1/admin/demo-data/seed").GetProperty("post");
        Assert.Equal("seedDemoData", seedOperation.GetProperty("operationId").GetString());
        Assert.Equal("cookieAuth", seedOperation.GetProperty("security")[0].EnumerateObject().Single().Name);
        Assert.DoesNotContain(seedOperation.GetProperty("security").EnumerateArray(), item =>
            item.EnumerateObject().Any(security => security.Name == "bearerAuth"));
        Assert.Contains(seedOperation.GetProperty("parameters").EnumerateArray(), parameter =>
            parameter.GetProperty("name").GetString() == "Idempotency-Key" && parameter.GetProperty("required").GetBoolean());
        foreach (var schemaName in new[] { "CustomerResponse", "CustomerListItem" })
        {
            Assert.True(runtimeSchemas.TryGetProperty(schemaName, out var customerSchemaNode),
                $"Runtime OpenAPI is missing {schemaName}. Schemas: {string.Join(", ", runtimeSchemas.EnumerateObject().Select(property => property.Name))}");
            var properties = customerSchemaNode.GetProperty("properties");
            Assert.True(properties.TryGetProperty("creationOrigin", out var origin),
                $"Runtime OpenAPI is missing {schemaName}.creationOrigin. Properties: {string.Join(", ", properties.EnumerateObject().Select(property => property.Name))}");
            Assert.True(origin.GetProperty("readOnly").GetBoolean());
            Assert.Equal("#/components/schemas/CreationOrigin", origin.GetProperty("allOf")[0].GetProperty("$ref").GetString());
        }
        Assert.False(runtimeSchemas.TryGetProperty("CustomerCreationOrigin", out _));
        var summaryRequestSchema = runtimeSchemas.GetProperty("GenerateActivitySummaryRequest");
        Assert.Equal("Current Activity form snapshot used only to propose a Summary. The request never identifies or mutates a persisted Activity.", summaryRequestSchema.GetProperty("description").GetString());
        Assert.Contains("notes", summaryRequestSchema.GetProperty("required").EnumerateArray().Select(value => value.GetString()));
        Assert.Equal(20_000, summaryRequestSchema.GetProperty("properties").GetProperty("notes").GetProperty("maxLength").GetInt32());
        Assert.Equal(1, summaryRequestSchema.GetProperty("properties").GetProperty("notes").GetProperty("minLength").GetInt32());
        Assert.Equal("Current Notes value; whitespace-only values are rejected by the API.", summaryRequestSchema.GetProperty("properties").GetProperty("notes").GetProperty("description").GetString());
        Assert.Equal("#/components/schemas/ActivityType", summaryRequestSchema.GetProperty("properties").GetProperty("activityType").GetProperty("allOf")[0].GetProperty("$ref").GetString());
        Assert.Equal("Optional Activity type context. It may be omitted for a new form before a type is selected.", summaryRequestSchema.GetProperty("properties").GetProperty("activityType").GetProperty("description").GetString());
        var runtimeLength = summaryRequestSchema.GetProperty("properties").GetProperty("length");
        Assert.Equal("#/components/schemas/ActivitySummaryLength", runtimeLength.GetProperty("allOf")[0].GetProperty("$ref").GetString());
        Assert.Equal("MEDIUM", runtimeLength.GetProperty("default").GetString());
        Assert.Equal(new[] { "SHORT", "MEDIUM", "LONG" }, runtimeSchemas.GetProperty("ActivitySummaryLength").GetProperty("enum").EnumerateArray().Select(value => value.GetString()).ToArray());
        var capabilityOperation = paths.GetProperty("/api/v1/ai/activity-summary/capability").GetProperty("get");
        Assert.Equal("getActivitySummaryCapability", capabilityOperation.GetProperty("operationId").GetString());
        AssertCookieAndBearerSecurity(capabilityOperation);
        Assert.Equal("#/components/schemas/ActivitySummaryCapability", capabilityOperation.GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString());
        var runtimeProposalSchema = runtimeSchemas.GetProperty("ActivitySummaryProposal");
        Assert.Contains("summary", runtimeProposalSchema.GetProperty("required").EnumerateArray().Select(value => value.GetString()));
        Assert.Equal(2_000, runtimeProposalSchema.GetProperty("properties").GetProperty("summary").GetProperty("maxLength").GetInt32());
        Assert.Equal(1, runtimeProposalSchema.GetProperty("properties").GetProperty("summary").GetProperty("minLength").GetInt32());
        Assert.Equal("Untrusted proposal text. It is not persisted until the user accepts it and saves the Activity normally.", runtimeProposalSchema.GetProperty("properties").GetProperty("summary").GetProperty("description").GetString());

        Assert.True(paths.GetProperty("/api/v1/customers").GetProperty("get").GetProperty("responses").TryGetProperty("429", out _));
        Assert.True(paths.GetProperty("/api/v1/customers/{customerId}/addresses").GetProperty("get").GetProperty("responses").TryGetProperty("429", out _));
        Assert.True(paths.GetProperty("/api/v1/admin/integrations").GetProperty("get").GetProperty("responses").TryGetProperty("429", out _));
        Assert.True(paths.GetProperty("/api/v1/admin/integrations/{integrationId}/credentials").GetProperty("get").GetProperty("responses").TryGetProperty("429", out _));
        Assert.True(paths.GetProperty("/api/v1/commercial-groups").GetProperty("get").GetProperty("responses").TryGetProperty("429", out _));
        Assert.True(paths.GetProperty("/api/v1/commercial-groups/{groupId}").GetProperty("delete").GetProperty("responses").TryGetProperty("429", out _));

        var activityTimeline = paths.GetProperty("/api/v1/activities").GetProperty("get");
        Assert.Equal("listActivities", activityTimeline.GetProperty("operationId").GetString());
        foreach (var parameter in new[] { "customerId", "commercialGroupId", "type", "status", "fromUtc", "toUtc", "section", "cursor", "timelineReference", "limit" })
            AssertParameter(activityTimeline, parameter);
        foreach (var status in new[] { "200", "400", "401", "403", "422", "429" })
            Assert.True(activityTimeline.GetProperty("responses").TryGetProperty(status, out _));
        AssertCookieAndBearerSecurity(activityTimeline);

        var customerActivityTimeline = paths.GetProperty("/api/v1/customers/{customerId}/activities").GetProperty("get");
        Assert.Equal("listCustomerActivities", customerActivityTimeline.GetProperty("operationId").GetString());
        foreach (var parameter in new[] { "type", "status", "fromUtc", "toUtc", "section", "cursor", "timelineReference", "limit" })
            AssertParameter(customerActivityTimeline, parameter);
        Assert.DoesNotContain(customerActivityTimeline.GetProperty("parameters").EnumerateArray(), parameter => parameter.GetProperty("name").GetString() == "commercialGroupId");
        foreach (var status in new[] { "200", "400", "401", "403", "404", "422", "429" })
            Assert.True(customerActivityTimeline.GetProperty("responses").TryGetProperty(status, out _));
        AssertCookieAndBearerSecurity(customerActivityTimeline);

        var activeUsers = paths.GetProperty("/api/v1/users/active").GetProperty("get");
        Assert.Equal("listActiveUsers", activeUsers.GetProperty("operationId").GetString());
        AssertParameter(activeUsers, "page");
        AssertParameter(activeUsers, "pageSize");
        AssertParameter(activeUsers, "q");
        foreach (var status in new[] { "200", "401", "403", "422" })
            Assert.True(activeUsers.GetProperty("responses").TryGetProperty(status, out _));
        AssertCookieAndBearerSecurity(activeUsers);

        var commercialGroupCollection = paths.GetProperty("/api/v1/commercial-groups");
        Assert.Equal("listCommercialGroups", commercialGroupCollection.GetProperty("get").GetProperty("operationId").GetString());
        Assert.Equal("createCommercialGroup", commercialGroupCollection.GetProperty("post").GetProperty("operationId").GetString());
        foreach (var status in new[] { "200", "401", "403", "422", "429" })
            Assert.True(commercialGroupCollection.GetProperty("get").GetProperty("responses").TryGetProperty(status, out _),
                $"Runtime OpenAPI is missing GET /api/v1/commercial-groups response {status}.");
        foreach (var status in new[] { "200", "201", "400", "401", "403", "409", "413", "422", "429" })
            Assert.True(commercialGroupCollection.GetProperty("post").GetProperty("responses").TryGetProperty(status, out _),
                $"Runtime OpenAPI is missing POST /api/v1/commercial-groups response {status}.");

        var commercialGroupDetail = paths.GetProperty("/api/v1/commercial-groups/{groupId}");
        Assert.Equal("getCommercialGroup", commercialGroupDetail.GetProperty("get").GetProperty("operationId").GetString());
        Assert.Equal("updateCommercialGroup", commercialGroupDetail.GetProperty("patch").GetProperty("operationId").GetString());
        Assert.Equal("deleteCommercialGroup", commercialGroupDetail.GetProperty("delete").GetProperty("operationId").GetString());
        foreach (var status in new[] { "204", "401", "403", "404", "409", "412", "428", "429" })
            Assert.True(commercialGroupDetail.GetProperty("delete").GetProperty("responses").TryGetProperty(status, out _),
                $"Runtime OpenAPI is missing DELETE /api/v1/commercial-groups/{{groupId}} response {status}.");

        var commitmentCollection = paths.GetProperty("/api/v1/commitments");
        Assert.Equal("listCommitments", commitmentCollection.GetProperty("get").GetProperty("operationId").GetString());
        Assert.Equal("createCommitment", commitmentCollection.GetProperty("post").GetProperty("operationId").GetString());
        foreach (var parameter in new[] { "page", "pageSize", "status", "category", "assignedUserId", "customerId", "activityId", "dueDateFrom", "dueDateTo", "withoutDueDate" })
            AssertParameter(commitmentCollection.GetProperty("get"), parameter);
        AssertParameter(commitmentCollection.GetProperty("post"), "X-CSRF-TOKEN");
        AssertParameter(commitmentCollection.GetProperty("post"), "Idempotency-Key");
        AssertHeader(commitmentCollection.GetProperty("post"), "201", "Location");
        AssertHeader(commitmentCollection.GetProperty("post"), "201", "ETag");
        AssertHeader(commitmentCollection.GetProperty("post"), "200", "Location");
        AssertHeader(commitmentCollection.GetProperty("post"), "200", "ETag");
        AssertCookieAndBearerSecurity(commitmentCollection.GetProperty("get"));
        AssertCookieAndBearerSecurity(commitmentCollection.GetProperty("post"));
        var commitmentDetail = paths.GetProperty("/api/v1/commitments/{commitmentId}");
        Assert.Equal("getCommitment", commitmentDetail.GetProperty("get").GetProperty("operationId").GetString());
        Assert.Equal("updateCommitment", commitmentDetail.GetProperty("patch").GetProperty("operationId").GetString());
        AssertParameter(commitmentDetail.GetProperty("patch"), "X-CSRF-TOKEN");
        AssertParameter(commitmentDetail.GetProperty("patch"), "If-Match");
        AssertHeader(commitmentDetail.GetProperty("get"), "200", "ETag");
        AssertHeader(commitmentDetail.GetProperty("patch"), "200", "ETag");
        AssertCookieAndBearerSecurity(commitmentDetail.GetProperty("get"));
        AssertCookieAndBearerSecurity(commitmentDetail.GetProperty("patch"));
        var commitmentDelete = commitmentDetail.GetProperty("delete");
        Assert.Equal("deleteCommitment", commitmentDelete.GetProperty("operationId").GetString());
        AssertParameter(commitmentDelete, "X-CSRF-TOKEN");
        AssertParameter(commitmentDelete, "If-Match");
        var deleteSecurity = Assert.Single(commitmentDelete.GetProperty("security").EnumerateArray());
        Assert.True(deleteSecurity.TryGetProperty("cookieAuth", out _));
        Assert.False(deleteSecurity.TryGetProperty("bearerAuth", out _));
        Assert.True(commitmentDelete.GetProperty("responses").TryGetProperty("204", out _));

        var privateNoteCollection = paths.GetProperty("/api/v1/private-notes");
        Assert.Equal("listPrivateNotes", privateNoteCollection.GetProperty("get").GetProperty("operationId").GetString());
        Assert.Equal("createPrivateNote", privateNoteCollection.GetProperty("post").GetProperty("operationId").GetString());
        foreach (var parameter in new[] { "page", "pageSize", "q", "customerId" })
            AssertParameter(privateNoteCollection.GetProperty("get"), parameter);
        AssertParameter(privateNoteCollection.GetProperty("post"), "X-CSRF-TOKEN");
        AssertParameter(privateNoteCollection.GetProperty("post"), "Idempotency-Key");
        AssertHeader(privateNoteCollection.GetProperty("post"), "201", "Location");
        AssertHeader(privateNoteCollection.GetProperty("post"), "201", "ETag");
        AssertCookieAndBearerSecurity(privateNoteCollection.GetProperty("get"));
        AssertCookieAndBearerSecurity(privateNoteCollection.GetProperty("post"));

        var privateNoteDetail = paths.GetProperty("/api/v1/private-notes/{noteId}");
        Assert.Equal("getPrivateNote", privateNoteDetail.GetProperty("get").GetProperty("operationId").GetString());
        Assert.Equal("updatePrivateNote", privateNoteDetail.GetProperty("patch").GetProperty("operationId").GetString());
        Assert.Equal("deletePrivateNote", privateNoteDetail.GetProperty("delete").GetProperty("operationId").GetString());
        AssertHeader(privateNoteDetail.GetProperty("get"), "200", "ETag");
        AssertParameter(privateNoteDetail.GetProperty("patch"), "X-CSRF-TOKEN");
        AssertParameter(privateNoteDetail.GetProperty("patch"), "If-Match");
        AssertParameter(privateNoteDetail.GetProperty("patch"), "Idempotency-Key");
        var patchContent = privateNoteDetail.GetProperty("patch").GetProperty("requestBody").GetProperty("content");
        Assert.True(patchContent.TryGetProperty("application/merge-patch+json", out _));
        Assert.True(patchContent.TryGetProperty("multipart/form-data", out _));
        Assert.Equal("application/json", patchContent.GetProperty("multipart/form-data").GetProperty("encoding").GetProperty("operations").GetProperty("contentType").GetString());
        AssertParameter(privateNoteDetail.GetProperty("delete"), "X-CSRF-TOKEN");
        AssertParameter(privateNoteDetail.GetProperty("delete"), "If-Match");
        var privateNoteAudio = paths.GetProperty("/api/v1/private-notes/{noteId}/audio");
        Assert.Equal("uploadPrivateNoteAudio", privateNoteAudio.GetProperty("post").GetProperty("operationId").GetString());
        Assert.Equal("downloadPrivateNoteAudio", privateNoteAudio.GetProperty("get").GetProperty("operationId").GetString());
        Assert.Equal("deletePrivateNoteAudio", privateNoteAudio.GetProperty("delete").GetProperty("operationId").GetString());
        AssertParameter(privateNoteAudio.GetProperty("get"), "format");
        var formatParameter = FindParameter(privateNoteAudio.GetProperty("get"), "format");
        Assert.Equal("original", formatParameter.GetProperty("schema").GetProperty("default").GetString());
        Assert.Equal(["original", "mp3"], formatParameter.GetProperty("schema").GetProperty("enum").EnumerateArray().Select(item => item.GetString()!).ToArray());
        AssertParameter(privateNoteAudio.GetProperty("post"), "X-CSRF-TOKEN");
        AssertParameter(privateNoteAudio.GetProperty("post"), "Idempotency-Key");
        AssertParameter(privateNoteAudio.GetProperty("post"), "If-Match");
        AssertParameter(privateNoteAudio.GetProperty("delete"), "X-CSRF-TOKEN");
        AssertParameter(privateNoteAudio.GetProperty("delete"), "If-Match");
        AssertHeader(privateNoteAudio.GetProperty("post"), "200", "ETag");
        AssertHeader(privateNoteAudio.GetProperty("get"), "200", "Content-Disposition");
        AssertHeader(privateNoteAudio.GetProperty("get"), "200", "Content-Length");
        Assert.False(privateNoteAudio.GetProperty("get").GetProperty("responses").GetProperty("200").GetProperty("content").TryGetProperty("audio/*", out _));
        foreach (var mediaType in new[] { "audio/mpeg", "audio/wav", "audio/mp4", "audio/webm" })
            Assert.True(privateNoteAudio.GetProperty("get").GetProperty("responses").GetProperty("200").GetProperty("content").TryGetProperty(mediaType, out _), $"Runtime OpenAPI is missing audio media type {mediaType}.");
        Assert.True(privateNoteAudio.GetProperty("get").GetProperty("responses").TryGetProperty("422", out _));
        Assert.True(privateNoteAudio.GetProperty("get").GetProperty("responses").TryGetProperty("503", out _));

        var privateNoteClipAudio = paths.GetProperty("/api/v1/private-notes/{noteId}/audio-clips/{clipId}/audio");
        Assert.Equal("downloadPrivateNoteAudioClip", privateNoteClipAudio.GetProperty("get").GetProperty("operationId").GetString());
        AssertParameter(privateNoteClipAudio.GetProperty("get"), "format");
        AssertParameter(privateNoteClipAudio.GetProperty("get"), "clipId");
        AssertHeader(privateNoteClipAudio.GetProperty("get"), "200", "Content-Disposition");

        var privateNoteResponseSchema = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("PrivateNote");
        Assert.False(privateNoteResponseSchema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(20_000, privateNoteResponseSchema.GetProperty("properties").GetProperty("text").GetProperty("maxLength").GetInt32());
        Assert.Equal(
            ["id", "customerId", "text", "audio", "audioClips", "createdAtUtc", "updatedAtUtc"],
            privateNoteResponseSchema.GetProperty("required").EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray());
        Assert.Equal(12, privateNoteResponseSchema.GetProperty("properties").GetProperty("audioClips").GetProperty("maxItems").GetInt32());
        var privateNoteRuntimeSchemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        Assert.True(privateNoteRuntimeSchemas.TryGetProperty("PrivateNoteAudio", out var privateNoteAudioSchema),
            $"Runtime OpenAPI schemas: {string.Join(", ", privateNoteRuntimeSchemas.EnumerateObject().Select(property => property.Name))}");
        Assert.False(privateNoteAudioSchema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(26_214_400, privateNoteAudioSchema.GetProperty("properties").GetProperty("byteLength").GetProperty("maximum").GetInt64());
        Assert.Equal(600, privateNoteAudioSchema.GetProperty("properties").GetProperty("durationSeconds").GetProperty("maximum").GetInt32());
        var privateNoteClipSchema = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("PrivateNoteAudioClip");
        Assert.False(privateNoteClipSchema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(255, privateNoteClipSchema.GetProperty("properties").GetProperty("originalFileName").GetProperty("maxLength").GetInt32());
        var privateNoteUploadSchema = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("PrivateNoteAudioUploadRequest");
        Assert.Equal(["audio"], privateNoteUploadSchema.GetProperty("required").EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray());
        var privateNoteCreateSchema = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("PrivateNoteCreateRequest");
        Assert.True(privateNoteCreateSchema.GetProperty("properties").TryGetProperty("audio", out var privateNoteCreateAudio),
            $"Runtime PrivateNoteCreateRequest properties: {string.Join(", ", privateNoteCreateSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name))}");
        Assert.Equal("array", privateNoteCreateAudio.GetProperty("type").GetString());
        Assert.Equal(12, privateNoteCreateAudio.GetProperty("maxItems").GetInt32());
        var privateNoteCreateAudioItem = privateNoteCreateAudio.GetProperty("items");
        Assert.True(privateNoteCreateAudioItem.TryGetProperty("format", out var privateNoteCreateAudioFormat),
            $"Runtime audio schema: {privateNoteCreateAudio}");
        Assert.Equal("binary", privateNoteCreateAudioFormat.GetString());
        Assert.Equal("string", privateNoteCreateAudioItem.GetProperty("type").GetString());
        Assert.Equal(26_214_400, privateNoteCreateAudioItem.GetProperty("maxLength").GetInt64());

        var privateNoteMultipartSchema = privateNoteRuntimeSchemas.GetProperty("PrivateNoteMultipartSaveRequest");
        Assert.Contains("operations", privateNoteMultipartSchema.GetProperty("required").EnumerateArray().Select(item => item.GetString() ?? string.Empty));
        Assert.Equal("array", privateNoteMultipartSchema.GetProperty("properties").GetProperty("audio").GetProperty("type").GetString());
        Assert.Equal(12, privateNoteMultipartSchema.GetProperty("properties").GetProperty("audio").GetProperty("maxItems").GetInt32());
        var operationsSchema = privateNoteRuntimeSchemas.GetProperty("PrivateNoteClipOperations");
        Assert.False(operationsSchema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal("array", operationsSchema.GetProperty("properties").GetProperty("removeClipIds").GetProperty("type").GetString());
        Assert.True(operationsSchema.GetProperty("properties").GetProperty("removeClipIds").GetProperty("uniqueItems").GetBoolean());

        var privateNotePatchSchema = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("PrivateNoteMergePatch");
        var customerIdPatch = privateNotePatchSchema.GetProperty("properties").GetProperty("customerId");
        Assert.Equal("uuid", customerIdPatch.GetProperty("format").GetString());
        Assert.True(customerIdPatch.GetProperty("type").EnumerateArray().Select(item => item.GetString()).ToHashSet()
            .SetEquals(["string", "null"]));
        var removeAudioPatch = privateNotePatchSchema.GetProperty("properties").GetProperty("removeAudio");
        Assert.Equal("boolean", removeAudioPatch.GetProperty("type").GetString());
        Assert.False(removeAudioPatch.GetProperty("default").GetBoolean());
        if (privateNotePatchSchema.TryGetProperty("required", out var patchRequired))
            Assert.DoesNotContain("customerId", patchRequired.EnumerateArray().Select(item => item.GetString() ?? string.Empty));

        static void AssertHeader(JsonElement operation, string status, string name) =>
            Assert.True(operation.GetProperty("responses").GetProperty(status).GetProperty("headers").TryGetProperty(name, out _),
                $"Runtime OpenAPI is missing response header {name} for status {status}.");
        static void AssertParameter(JsonElement operation, string name) =>
            Assert.Contains(operation.GetProperty("parameters").EnumerateArray(), parameter => parameter.GetProperty("name").GetString() == name);
        static JsonElement FindParameter(JsonElement operation, string name) =>
            operation.GetProperty("parameters").EnumerateArray()
                .Single(parameter => parameter.GetProperty("name").GetString() == name);
        static void AssertCookieAndBearerSecurity(JsonElement operation)
        {
            var alternatives = operation.GetProperty("security").EnumerateArray().ToArray();
            Assert.Contains(alternatives, alternative => alternative.TryGetProperty("cookieAuth", out _));
            Assert.Contains(alternatives, alternative => alternative.TryGetProperty("bearerAuth", out _));
        }
        static IEnumerable<string?> ReadEnumValues(JsonElement schema, JsonElement components)
        {
            if (schema.TryGetProperty("enum", out var values))
            {
                foreach (var value in values.EnumerateArray()) yield return value.GetString();
                yield break;
            }
            if (schema.TryGetProperty("$ref", out var reference))
            {
                var name = reference.GetString()!.Split('/').Last();
                foreach (var value in ReadEnumValues(components.GetProperty(name), components)) yield return value;
                yield break;
            }
            if (schema.TryGetProperty("oneOf", out var alternatives))
            {
                foreach (var alternative in alternatives.EnumerateArray())
                    foreach (var value in ReadEnumValues(alternative, components)) yield return value;
            }
            if (schema.TryGetProperty("allOf", out var allOf))
            {
                foreach (var alternative in allOf.EnumerateArray())
                    foreach (var value in ReadEnumValues(alternative, components)) yield return value;
            }
        }

        var components = root.GetProperty("components").GetProperty("schemas");
        var commitmentSchema = components.GetProperty("Commitment");
        Assert.Equal(2000, commitmentSchema.GetProperty("properties").GetProperty("description").GetProperty("maxLength").GetInt32());
        Assert.Equal("date", commitmentSchema.GetProperty("properties").GetProperty("dueDate").GetProperty("format").GetString());
        Assert.True(commitmentSchema.GetProperty("properties").TryGetProperty("assignedUserDisplayName", out _));
        Assert.Equal("uuid", commitmentSchema.GetProperty("properties").GetProperty("activityId").GetProperty("format").GetString());
        Assert.Equal("uuid", commitmentSchema.GetProperty("properties").GetProperty("customerId").GetProperty("format").GetString());
        Assert.Equal(new[] { "TASK", "FOLLOW_UP", "DELIVERABLE", "OTHER" }, components.GetProperty("CommitmentCategory").GetProperty("enum").EnumerateArray().Select(value => value.GetString()).ToArray());
        Assert.Equal(new[] { "OPEN", "COMPLETED", "CANCELLED" }, components.GetProperty("CommitmentStatus").GetProperty("enum").EnumerateArray().Select(value => value.GetString()).ToArray());
        var commitmentMergePatch = components.GetProperty("CommitmentMergePatch").GetProperty("properties");
        Assert.Equal("string", commitmentMergePatch.GetProperty("description").GetProperty("type").GetString());
        Assert.Equal("string", commitmentMergePatch.GetProperty("assignedUserId").GetProperty("type").GetString());
        var dueDateTypes = commitmentMergePatch.GetProperty("dueDate").GetProperty("type").EnumerateArray().Select(item => item.GetString()).ToArray();
        Assert.Contains("string", dueDateTypes);
        Assert.Contains("null", dueDateTypes);
        var activitySchema = components.GetProperty("Activity");
        var activityTypeSchema = activitySchema.GetProperty("properties").GetProperty("type");
        var activityTypeEnum = ReadEnumValues(activityTypeSchema, components).ToArray();
        Assert.Equal(new[] { "VISIT", "CALL", "EMAIL", "MEETING", "MESSAGE" }, activityTypeEnum);
        Assert.Equal(200, activitySchema.GetProperty("properties").GetProperty("title").GetProperty("maxLength").GetInt32());
        Assert.True(activitySchema.GetProperty("properties").TryGetProperty("responsibleUserDisplayName", out _));
        var createActivitySchema = components.GetProperty("CreateActivityRequest");
        var createRequired = createActivitySchema.GetProperty("required").EnumerateArray().Select(item => item.GetString()).ToArray();
        Assert.Contains("title", createRequired);
        Assert.Equal(JsonValueKind.String, createActivitySchema.GetProperty("properties").GetProperty("title").GetProperty("type").ValueKind);
        Assert.Equal("string", createActivitySchema.GetProperty("properties").GetProperty("title").GetProperty("type").GetString());
        Assert.Equal(1, createActivitySchema.GetProperty("properties").GetProperty("title").GetProperty("minLength").GetInt32());
        Assert.Equal(200, createActivitySchema.GetProperty("properties").GetProperty("title").GetProperty("maxLength").GetInt32());
        var activityPatchSchema = components.GetProperty("ActivityMergePatch");
        Assert.Equal(200, activityPatchSchema.GetProperty("properties").GetProperty("title").GetProperty("maxLength").GetInt32());
        var patchTitleTypes = activityPatchSchema.GetProperty("properties").GetProperty("title").GetProperty("type").EnumerateArray().Select(item => item.GetString()).ToArray();
        Assert.Contains("string", patchTitleTypes);
        Assert.Contains("null", patchTitleTypes);
        var activityTimelineSchema = components.GetProperty("ActivityTimelineResponse");
        Assert.Equal(2048, activityTimelineSchema.GetProperty("properties").GetProperty("nextCursor").GetProperty("maxLength").GetInt32());
        Assert.Equal(2048, activityTimelineSchema.GetProperty("properties").GetProperty("timelineReference").GetProperty("maxLength").GetInt32());
        Assert.Equal("#/components/schemas/ActivitySection", activityTimelineSchema.GetProperty("properties").GetProperty("section").GetProperty("$ref").GetString());
        var activeUserListSchema = components.GetProperty("ActiveUserListResponse");
        Assert.Equal("#/components/schemas/ActiveUserResponse",
            activeUserListSchema.GetProperty("properties").GetProperty("items").GetProperty("items").GetProperty("$ref").GetString());

        var groupCreate = commercialGroupCollection.GetProperty("post");
        AssertParameter(groupCreate, "X-CSRF-TOKEN");
        AssertParameter(groupCreate, "Idempotency-Key");
        AssertHeader(groupCreate, "201", "Location");
        AssertHeader(groupCreate, "201", "ETag");
        AssertHeader(groupCreate, "200", "Location");
        AssertHeader(groupCreate, "200", "ETag");
        AssertCookieAndBearerSecurity(commercialGroupCollection.GetProperty("get"));
        AssertCookieAndBearerSecurity(groupCreate);

        var groupGet = commercialGroupDetail.GetProperty("get");
        var groupPatch = commercialGroupDetail.GetProperty("patch");
        AssertHeader(groupGet, "200", "ETag");
        AssertParameter(groupPatch, "X-CSRF-TOKEN");
        AssertParameter(groupPatch, "If-Match");
        Assert.True(groupPatch.GetProperty("requestBody").GetProperty("content").TryGetProperty("application/merge-patch+json", out _));
        AssertHeader(groupPatch, "200", "ETag");
        AssertCookieAndBearerSecurity(groupPatch);
        var groupDelete = commercialGroupDetail.GetProperty("delete");
        AssertParameter(groupDelete, "X-CSRF-TOKEN");
        AssertParameter(groupDelete, "If-Match");
        AssertCookieAndBearerSecurity(groupDelete);

        var contactCollection = paths.GetProperty("/api/v1/customers/{customerId}/contacts");
        Assert.Equal("listCustomerContacts", contactCollection.GetProperty("get").GetProperty("operationId").GetString());
        Assert.Equal("createCustomerContact", contactCollection.GetProperty("post").GetProperty("operationId").GetString());
        var contactResponseReference = contactCollection.GetProperty("post").GetProperty("responses").GetProperty("201")
            .GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString();
        Assert.Equal("#/components/schemas/Contact", contactResponseReference);
        Assert.False(components.TryGetProperty("ContactResponse", out _));
        AssertParameter(contactCollection.GetProperty("get"), "q");
        AssertParameter(contactCollection.GetProperty("get"), "page");
        AssertParameter(contactCollection.GetProperty("get"), "pageSize");
        AssertParameter(contactCollection.GetProperty("post"), "X-CSRF-TOKEN");
        AssertParameter(contactCollection.GetProperty("post"), "Idempotency-Key");
        AssertHeader(contactCollection.GetProperty("post"), "201", "Location");
        AssertHeader(contactCollection.GetProperty("post"), "201", "ETag");
        AssertHeader(contactCollection.GetProperty("post"), "429", "Retry-After");
        Assert.True(contactCollection.GetProperty("post").GetProperty("responses").TryGetProperty("404", out _));
        AssertCookieAndBearerSecurity(contactCollection.GetProperty("get"));
        AssertCookieAndBearerSecurity(contactCollection.GetProperty("post"));

        var contactList = contactCollection.GetProperty("get");
        var page = FindParameter(contactList, "page");
        Assert.Equal(1, page.GetProperty("schema").GetProperty("minimum").GetInt32());
        Assert.Equal(1, page.GetProperty("schema").GetProperty("default").GetInt32());
        var pageSize = FindParameter(contactList, "pageSize");
        Assert.Equal(1, pageSize.GetProperty("schema").GetProperty("minimum").GetInt32());
        Assert.Equal(100, pageSize.GetProperty("schema").GetProperty("maximum").GetInt32());
        Assert.Equal(25, pageSize.GetProperty("schema").GetProperty("default").GetInt32());
        var query = FindParameter(contactList, "q");
        Assert.Equal(100, query.GetProperty("schema").GetProperty("maxLength").GetInt32());

        var contactCreate = contactCollection.GetProperty("post");
        var csrf = FindParameter(contactCreate, "X-CSRF-TOKEN");
        Assert.False(csrf.TryGetProperty("required", out var csrfRequired) && csrfRequired.GetBoolean());
        Assert.Equal(1, csrf.GetProperty("schema").GetProperty("minLength").GetInt32());
        var idempotency = FindParameter(contactCreate, "Idempotency-Key");
        Assert.True(idempotency.GetProperty("required").GetBoolean());
        Assert.Equal(16, idempotency.GetProperty("schema").GetProperty("minLength").GetInt32());
        Assert.Equal(128, idempotency.GetProperty("schema").GetProperty("maxLength").GetInt32());

        var createContactSchema = components.GetProperty("CreateContactRequest");
        var contactCreateRequired = createContactSchema.GetProperty("required").EnumerateArray().Select(item => item.GetString()!).ToArray();
        Assert.Equal(["name"], contactCreateRequired);
        Assert.False(createContactSchema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal("email", createContactSchema.GetProperty("properties").GetProperty("email").GetProperty("format").GetString());

        var problemDetails = components.GetProperty("ProblemDetails");
        var problemRequired = problemDetails.GetProperty("required").EnumerateArray().Select(item => item.GetString()!).ToArray();
        Assert.Contains("correlationId", problemRequired);
        Assert.Equal("string", problemDetails.GetProperty("properties").GetProperty("type").GetProperty("type").GetString());
        Assert.Equal("integer", problemDetails.GetProperty("properties").GetProperty("status").GetProperty("type").GetString());
        Assert.Equal("uri-reference", problemDetails.GetProperty("properties").GetProperty("instance").GetProperty("format").GetString());
        Assert.True(problemDetails.GetProperty("properties").TryGetProperty("code", out _));
        Assert.True(problemDetails.GetProperty("properties").TryGetProperty("correlationId", out _));

        var contactDetail = paths.GetProperty("/api/v1/customers/{customerId}/contacts/{contactId}");
        Assert.Equal("getCustomerContact", contactDetail.GetProperty("get").GetProperty("operationId").GetString());
        Assert.Equal("updateCustomerContact", contactDetail.GetProperty("patch").GetProperty("operationId").GetString());
        Assert.Equal("deleteCustomerContact", contactDetail.GetProperty("delete").GetProperty("operationId").GetString());
        AssertHeader(contactDetail.GetProperty("get"), "200", "ETag");
        AssertHeader(contactDetail.GetProperty("get"), "429", "Retry-After");
        AssertParameter(contactDetail.GetProperty("patch"), "X-CSRF-TOKEN");
        AssertParameter(contactDetail.GetProperty("patch"), "If-Match");
        AssertHeader(contactDetail.GetProperty("patch"), "429", "Retry-After");
        AssertParameter(contactDetail.GetProperty("delete"), "X-CSRF-TOKEN");
        AssertParameter(contactDetail.GetProperty("delete"), "If-Match");
        AssertHeader(contactDetail.GetProperty("delete"), "429", "Retry-After");
        AssertCookieAndBearerSecurity(contactDetail.GetProperty("patch"));
        AssertCookieAndBearerSecurity(contactDetail.GetProperty("delete"));

        var contactPatchSchemaReference = contactDetail.GetProperty("patch").GetProperty("requestBody")
            .GetProperty("content").GetProperty("application/merge-patch+json").GetProperty("schema")
            .GetProperty("$ref").GetString();
        Assert.Equal("#/components/schemas/ContactMergePatch", contactPatchSchemaReference);
        var contactPatchSchema = components.GetProperty("ContactMergePatch");
        Assert.False(contactPatchSchema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal("email", contactPatchSchema.GetProperty("properties").GetProperty("email").GetProperty("format").GetString());
        var ifMatch = FindParameter(contactDetail.GetProperty("patch"), "If-Match");
        Assert.True(ifMatch.GetProperty("required").GetBoolean());
        Assert.Equal(1, ifMatch.GetProperty("schema").GetProperty("minLength").GetInt32());

        var customers = paths.GetProperty("/api/v1/customers");
        var customerList = customers.GetProperty("get");
        AssertParameter(customerList, "groupId");
        AssertParameter(customerList, "withoutGroup");
        AssertCookieAndBearerSecurity(customerList);
        var customerPatch = paths.GetProperty("/api/v1/customers/{customerId}").GetProperty("patch");
        AssertParameter(customerPatch, "X-CSRF-TOKEN");
        AssertParameter(customerPatch, "If-Match");
        Assert.True(customerPatch.GetProperty("requestBody").GetProperty("content").TryGetProperty("application/merge-patch+json", out _));
        AssertHeader(customerPatch, "200", "ETag");
        var customerSchemaReference = customerPatch.GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString();
        Assert.NotNull(customerSchemaReference);
        var customerSchema = root.GetProperty("components").GetProperty("schemas").GetProperty(customerSchemaReference!.Split('/').Last());
        Assert.True(customerSchema.GetProperty("properties").TryGetProperty("commercialGroupId", out _));
    }

    private static WebApplicationFactory<Program> CreateFactory(string connectionString) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Postgres"] = connectionString,
                    ["Database:ApplyMigrations"] = "false"
                }));
        });

    private sealed record HealthPayload(string Status);
}
