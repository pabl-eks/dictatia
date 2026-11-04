using Dictatia.Api.Infrastructure;
using Dictatia.Api.Identity.Api;
using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Customers.Api;
using Dictatia.Api.Contacts.Api;
using Dictatia.Api.Activities.Api;
using Dictatia.Api.Commitments.Api;
using Dictatia.Api.Recordings.Api;
using Dictatia.Api.AIProcessing.Api;
using Microsoft.OpenApi;
using Microsoft.AspNetCore.HttpOverrides;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Net;

var builder = WebApplication.CreateBuilder(args);

// Multipart Private Note Saves may contain the approved aggregate audio
// limit. Endpoint-level checks still reject requests outside that boundary.
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
    options.MultipartBodyLengthLimit = Dictatia.Api.Recordings.Application.PrivateNoteAudioStorage.MaxAggregateBytes + 1_048_576);

builder.Services.AddOpenApi("v1", options =>
{
    options.OpenApiVersion = Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_1;
    options.AddDocumentTransformer((document, _, _) =>
    {
        document.Info.Title = "Dictatia API";
        document.Info.Version = "1.0.0";
        var components = document.Components ??= new OpenApiComponents();
        components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        components.SecuritySchemes["cookieAuth"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Cookie,
            Name = "dictatia.session"
        };
        components.SecuritySchemes["bearerAuth"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "dtia_<key-id>.<secret>"
        };

        static OpenApiOperation? FindOperation(OpenApiDocument openApiDocument, string operationId) =>
            openApiDocument.Paths.Values
                .SelectMany(pathItem => pathItem.Operations is null ? Enumerable.Empty<OpenApiOperation>() : pathItem.Operations.Values)
                .FirstOrDefault(operation => operation.OperationId == operationId);

        static void AddParameter(OpenApiOperation operation, string name, ParameterLocation location, bool required,
            JsonSchemaType type, string? format = null, decimal? minimum = null, decimal? maximum = null,
            int? minLength = null, int? maxLength = null, object? defaultValue = null)
        {
            operation.Parameters ??= [];
            var existing = operation.Parameters.FirstOrDefault(item => item.Name == name && item.In == location);
            if (existing is not null && existing is not OpenApiParameter)
                return;

            var parameter = existing as OpenApiParameter;
            if (parameter is null)
            {
                parameter = new OpenApiParameter { Name = name, In = location, Required = required };
                operation.Parameters.Add(parameter);
            }

            parameter.Required = required;
            var schema = parameter.Schema as OpenApiSchema ?? new OpenApiSchema();
            schema.Type = type;
            schema.Format = format;
            schema.Minimum = minimum?.ToString(CultureInfo.InvariantCulture);
            schema.Maximum = maximum?.ToString(CultureInfo.InvariantCulture);
            schema.MinLength = minLength;
            schema.MaxLength = maxLength;
            schema.Default = defaultValue is null ? null : JsonValue.Create(defaultValue);
            parameter.Schema = schema;
        }

        static void AddResponseHeader(OpenApiOperation operation, string status, string name, string? format = null,
            JsonSchemaType type = JsonSchemaType.String, decimal? minimum = null)
        {
            if (operation.Responses is null || !operation.Responses.TryGetValue(status, out var response)) return;
            if (response.Headers is null && response is OpenApiResponse concreteResponse)
                concreteResponse.Headers = new Dictionary<string, IOpenApiHeader>();
            if (response.Headers is null) return;
            response.Headers[name] = new OpenApiHeader
            {
                Schema = new OpenApiSchema
                {
                    Type = type,
                    Format = format,
                    Minimum = minimum?.ToString(CultureInfo.InvariantCulture)
                }
            };
        }

        static void AddEtag(OpenApiOperation operation, params string[] statuses)
        {
            foreach (var status in statuses) AddResponseHeader(operation, status, "ETag");
        }

        static OpenApiSchema ObjectSchema(Dictionary<string, IOpenApiSchema> properties, params string[] required) => new()
        {
            Type = JsonSchemaType.Object,
            AdditionalPropertiesAllowed = false,
            Properties = properties,
            Required = new HashSet<string>(required, StringComparer.Ordinal)
        };

        static OpenApiSchema StringSchema(
            string? format = null,
            int? minLength = null,
            int? maxLength = null,
            string? pattern = null,
            string? description = null) => new()
            {
                Type = JsonSchemaType.String,
                Format = format,
                MinLength = minLength,
                MaxLength = maxLength,
                Pattern = pattern,
                Description = description
            };

        static OpenApiSchema ArraySchema(IOpenApiSchema items, int? minItems = null, int? maxItems = null, bool uniqueItems = false) => new()
        {
            Type = JsonSchemaType.Array,
            Items = items,
            MinItems = minItems,
            MaxItems = maxItems,
            UniqueItems = uniqueItems
        };

        foreach (var (path, pathItem) in document.Paths)
        {
            if (pathItem is null)
            {
                continue;
            }

            var operations = pathItem.Operations;
            if (operations is null)
            {
                continue;
            }

            foreach (var operation in operations.Values)
            {
                var aiJobOperation = path.StartsWith("/api/v1/ai-jobs", StringComparison.Ordinal);
                var customerOrReference = path.StartsWith("/api/v1/customers", StringComparison.Ordinal) ||
                                           path.StartsWith("/api/v1/activities", StringComparison.Ordinal) ||
                                           path.StartsWith("/api/v1/commercial-groups", StringComparison.Ordinal) ||
                                           path.StartsWith("/api/v1/commitments", StringComparison.Ordinal) ||
                                           path.StartsWith("/api/v1/private-notes", StringComparison.Ordinal) ||
                                           path.StartsWith("/api/v1/ai/activity-summary", StringComparison.Ordinal) ||
                                           path == "/api/v1/users/active" ||
                                           path == "/api/v1/reference/countries";
                var customerDelete = path == "/api/v1/customers/{customerId}" && operation.OperationId == "deleteCustomer";
                var scheme = aiJobOperation
                    ? "cookieAuth"
                    : customerDelete
                    ? "cookieAuth"
                    : customerOrReference
                    ? null
                    : path == "/api/v1/integrations/self"
                    ? "bearerAuth"
                    : path.StartsWith("/api/v1/admin/", StringComparison.Ordinal) ||
                      path is "/api/v1/auth/me" or "/api/v1/auth/logout" or "/api/v1/auth/password/change"
                        ? "cookieAuth"
                        : null;
                if (scheme is null)
                {
                    if (customerOrReference)
                    {
                        operation.Security =
                        [
                            new OpenApiSecurityRequirement
                            {
                                [new OpenApiSecuritySchemeReference("cookieAuth", document, null)] = []
                            },
                            new OpenApiSecurityRequirement
                            {
                                [new OpenApiSecuritySchemeReference("bearerAuth", document, null)] = []
                            }
                        ];
                    }
                    continue;
                }

                operation.Security =
                [
                    new OpenApiSecurityRequirement
                    {
                        [new OpenApiSecuritySchemeReference(scheme, document, null)] = []
                    }
                ];
            }
        }

        foreach (var operationId in new[] { "createCommercialGroup", "createCustomerContact", "createCustomerActivity", "createCommitment" })
        {
            if (FindOperation(document, operationId) is not { } operation) continue;
            AddParameter(operation, "X-CSRF-TOKEN", ParameterLocation.Header, false, JsonSchemaType.String);
            AddParameter(operation, "Idempotency-Key", ParameterLocation.Header, true, JsonSchemaType.String);
            AddResponseHeader(operation, "200", "Location", "uri-reference");
            AddResponseHeader(operation, "201", "Location", "uri-reference");
            AddEtag(operation, "200", "201");
        }

        foreach (var operationId in new[] { "createPrivateNote", "uploadPrivateNoteAudio" })
        {
            if (FindOperation(document, operationId) is not { } operation) continue;
            AddParameter(operation, "X-CSRF-TOKEN", ParameterLocation.Header, false, JsonSchemaType.String);
            AddParameter(operation, "Idempotency-Key", ParameterLocation.Header, true, JsonSchemaType.String,
                minLength: 16, maxLength: 128);
            AddResponseHeader(operation, "200", "Location", "uri-reference");
            AddResponseHeader(operation, "201", "Location", "uri-reference");
            AddEtag(operation, "200", "201");
        }

        if (FindOperation(document, "createAiJob") is { } createAiJobOperation)
        {
            AddParameter(createAiJobOperation, "X-CSRF-TOKEN", ParameterLocation.Header, true, JsonSchemaType.String, minLength: 1);
            AddParameter(createAiJobOperation, "Idempotency-Key", ParameterLocation.Header, true, JsonSchemaType.String, minLength: 16, maxLength: 128);
            AddResponseHeader(createAiJobOperation, "200", "Location", "uri-reference");
            AddResponseHeader(createAiJobOperation, "202", "Location", "uri-reference");
        }

        if (FindOperation(document, "retryAiJob") is { } retryAiJobOperation)
        {
            AddParameter(retryAiJobOperation, "X-CSRF-TOKEN", ParameterLocation.Header, true, JsonSchemaType.String, minLength: 1);
            AddParameter(retryAiJobOperation, "Idempotency-Key", ParameterLocation.Header, true, JsonSchemaType.String, minLength: 16, maxLength: 128);
            AddResponseHeader(retryAiJobOperation, "200", "Location", "uri-reference");
            AddResponseHeader(retryAiJobOperation, "202", "Location", "uri-reference");
        }

        if (FindOperation(document, "generateActivitySummary") is { } activitySummaryOperation)
        {
            AddParameter(activitySummaryOperation, "X-CSRF-TOKEN", ParameterLocation.Header, false, JsonSchemaType.String,
                minLength: 1);
        }

        foreach (var operationId in new[] { "updateCommercialGroup", "deleteCommercialGroup", "updateCustomer", "updateCustomerContact", "deleteCustomerContact", "updateCustomerActivity", "deleteCustomerActivity", "updateCommitment" })
        {
            if (FindOperation(document, operationId) is not { } operation) continue;
            AddParameter(operation, "X-CSRF-TOKEN", ParameterLocation.Header, false, JsonSchemaType.String);
            AddParameter(operation, "If-Match", ParameterLocation.Header, true, JsonSchemaType.String);
        }

        foreach (var operationId in new[] { "updatePrivateNote", "deletePrivateNote", "uploadPrivateNoteAudio" })
        {
            if (FindOperation(document, operationId) is not { } operation) continue;
            AddParameter(operation, "X-CSRF-TOKEN", ParameterLocation.Header, false, JsonSchemaType.String);
            AddParameter(operation, "If-Match", ParameterLocation.Header, true, JsonSchemaType.String, minLength: 1);
        }

        if (FindOperation(document, "updatePrivateNote") is { } privateNoteUpdate)
            AddParameter(privateNoteUpdate, "Idempotency-Key", ParameterLocation.Header, false, JsonSchemaType.String,
                minLength: 16, maxLength: 128);

        foreach (var operationId in new[] { "deletePrivateNoteAudio" })
        {
            if (FindOperation(document, operationId) is not { } operation) continue;
            AddParameter(operation, "X-CSRF-TOKEN", ParameterLocation.Header, false, JsonSchemaType.String);
            AddParameter(operation, "If-Match", ParameterLocation.Header, true, JsonSchemaType.String, minLength: 1);
        }

        if (FindOperation(document, "downloadPrivateNoteAudio") is { } downloadPrivateNoteAudio)
        {
            AddParameter(downloadPrivateNoteAudio, "format", ParameterLocation.Query, false, JsonSchemaType.String,
                maxLength: 8, defaultValue: "original");
            if (downloadPrivateNoteAudio.Parameters?.FirstOrDefault(item => item.Name == "format" && item.In == ParameterLocation.Query) is OpenApiParameter formatParameter &&
                formatParameter.Schema is OpenApiSchema formatSchema)
            {
                formatSchema.Enum = [JsonValue.Create("original"), JsonValue.Create("mp3")];
            }
            AddResponseHeader(downloadPrivateNoteAudio, "200", "Content-Disposition", "string");
            AddResponseHeader(downloadPrivateNoteAudio, "200", "Content-Length", format: "int64", type: JsonSchemaType.Integer);
        }

        if (FindOperation(document, "downloadPrivateNoteAudioClip") is { } downloadPrivateNoteAudioClip)
        {
            AddParameter(downloadPrivateNoteAudioClip, "format", ParameterLocation.Query, false, JsonSchemaType.String,
                maxLength: 8, defaultValue: "original");
            if (downloadPrivateNoteAudioClip.Parameters?.FirstOrDefault(item => item.Name == "format" && item.In == ParameterLocation.Query) is OpenApiParameter formatParameter &&
                formatParameter.Schema is OpenApiSchema formatSchema)
                formatSchema.Enum = [JsonValue.Create("original"), JsonValue.Create("mp3")];
            AddResponseHeader(downloadPrivateNoteAudioClip, "200", "Content-Disposition", "string");
            AddResponseHeader(downloadPrivateNoteAudioClip, "200", "Content-Length", format: "int64", type: JsonSchemaType.Integer);
        }

        foreach (var operationId in new[] { "getCommercialGroup", "updateCommercialGroup", "getCustomer", "updateCustomer", "getCustomerContact", "updateCustomerContact", "getCustomerActivity", "updateCustomerActivity", "getCommitment", "updateCommitment", "getPrivateNote", "uploadPrivateNoteAudio" })
        {
            if (FindOperation(document, operationId) is { } operation) AddEtag(operation, "200");
        }

        if (FindOperation(document, "listCommercialGroups") is { } commercialGroupList)
        {
            AddParameter(commercialGroupList, "page", ParameterLocation.Query, false, JsonSchemaType.Integer);
            AddParameter(commercialGroupList, "pageSize", ParameterLocation.Query, false, JsonSchemaType.Integer);
            AddParameter(commercialGroupList, "query", ParameterLocation.Query, false, JsonSchemaType.String);
        }

        if (FindOperation(document, "listPrivateNotes") is { } privateNoteList)
        {
            AddParameter(privateNoteList, "page", ParameterLocation.Query, false, JsonSchemaType.Integer,
                minimum: 1, defaultValue: 1);
            AddParameter(privateNoteList, "pageSize", ParameterLocation.Query, false, JsonSchemaType.Integer,
                minimum: 1, maximum: 100, defaultValue: 25);
            AddParameter(privateNoteList, "q", ParameterLocation.Query, false, JsonSchemaType.String, maxLength: 100);
            AddParameter(privateNoteList, "customerId", ParameterLocation.Query, false, JsonSchemaType.String, "uuid");
        }

        if (document.Components is { Schemas: { } privateNoteSchemas })
        {
            foreach (var schemaName in new[] { "PrivateNote", "PrivateNoteAudio", "PrivateNoteAudioClip", "PrivateNoteCreateRequest", "PrivateNoteAudioUploadRequest", "PrivateNoteMergePatch", "PrivateNoteClipOperations", "PrivateNoteMultipartSaveRequest" })
            {
                if (!privateNoteSchemas.TryGetValue(schemaName, out var component) || component is not OpenApiSchema schema)
                    continue;

                schema.AdditionalPropertiesAllowed = false;
                if (schemaName is "PrivateNoteCreateRequest" or "PrivateNoteMergePatch" or "PrivateNoteClipOperations")
                    schema.Required = new HashSet<string>(StringComparer.Ordinal);
                if (schema.Properties is { } properties && properties.TryGetValue("text", out var text) && text is OpenApiSchema textSchema)
                    textSchema.MaxLength = 20_000;
                if (schemaName is "PrivateNoteCreateRequest" or "PrivateNoteAudioUploadRequest" &&
                    schema.Properties is { } multipartProperties)
                {
                    multipartProperties["audio"] = new OpenApiSchema
                    {
                        Type = schemaName == "PrivateNoteCreateRequest" ? JsonSchemaType.Array : JsonSchemaType.String,
                        Items = schemaName == "PrivateNoteCreateRequest" ? new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary", MaxLength = 26_214_400 } : null,
                        Format = schemaName == "PrivateNoteCreateRequest" ? null : "binary",
                        MaxLength = schemaName == "PrivateNoteCreateRequest" ? null : 26_214_400,
                        MaxItems = schemaName == "PrivateNoteCreateRequest" ? 12 : null
                    };
                }

                if (schemaName == "PrivateNoteMultipartSaveRequest" && schema.Properties is { } multipartSaveProperties)
                {
                    schema.Required = new HashSet<string>(["operations"], StringComparer.Ordinal);
                    multipartSaveProperties["operations"] = new OpenApiSchemaReference("PrivateNoteClipOperations", document);
                    multipartSaveProperties["audio"] = new OpenApiSchema
                    {
                        Type = JsonSchemaType.Array,
                        MaxItems = 12,
                        Items = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary", MaxLength = 26_214_400 }
                    };
                }
                if (schemaName == "PrivateNoteClipOperations" && schema.Properties is { } operationProperties)
                {
                    schema.AdditionalPropertiesAllowed = false;
                    schema.Required = new HashSet<string>(StringComparer.Ordinal);
                    if (operationProperties.TryGetValue("text", out var operationText) && operationText is OpenApiSchema operationTextSchema)
                    {
                        operationTextSchema.Type = JsonSchemaType.String | JsonSchemaType.Null;
                        operationTextSchema.MaxLength = 20_000;
                    }
                    if (operationProperties.TryGetValue("customerId", out var operationCustomer) && operationCustomer is OpenApiSchema operationCustomerSchema)
                    {
                        operationCustomerSchema.Type = JsonSchemaType.String | JsonSchemaType.Null;
                        operationCustomerSchema.Format = "uuid";
                    }
                    if (operationProperties.TryGetValue("removeClipIds", out var operationRemovals) && operationRemovals is OpenApiSchema operationRemovalsSchema)
                    {
                        operationRemovalsSchema.Type = JsonSchemaType.Array;
                        operationRemovalsSchema.MaxItems = 12;
                        operationRemovalsSchema.UniqueItems = true;
                        operationRemovalsSchema.Items = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" };
                    }
                }
            }

            // The PATCH handler reads both representations from HttpContext,
            // so the merge-patch DTO is not present in endpoint binding
            // metadata. Keep its approved component explicit for clients.
            if (!privateNoteSchemas.ContainsKey("PrivateNoteMergePatch"))
            {
                privateNoteSchemas["PrivateNoteMergePatch"] = new OpenApiSchema
                {
                    Type = JsonSchemaType.Object,
                    AdditionalPropertiesAllowed = false,
                    Properties = new Dictionary<string, IOpenApiSchema>
                    {
                        ["text"] = new OpenApiSchema { Type = JsonSchemaType.String | JsonSchemaType.Null, MaxLength = 20_000 },
                        ["customerId"] = new OpenApiSchema { Type = JsonSchemaType.String | JsonSchemaType.Null, Format = "uuid" },
                        ["removeAudio"] = new OpenApiSchema { Type = JsonSchemaType.Boolean, Default = JsonValue.Create(false) }
                    }
                };
            }

            // Stream is an implementation detail of the multipart endpoint;
            // expose the approved binary part shape instead of a runtime
            // component schema for System.IO.Stream.
            privateNoteSchemas.Remove("Stream");

            if (privateNoteSchemas.TryGetValue("PrivateNote", out var responseComponent) &&
                responseComponent is OpenApiSchema responseSchema)
            {
                responseSchema.Required = new HashSet<string>(["id", "customerId", "text", "audio", "audioClips", "createdAtUtc", "updatedAtUtc"], StringComparer.Ordinal);
                if (responseSchema.Properties is { } responseProperties &&
                    responseProperties.TryGetValue("audioClips", out var audioClips) && audioClips is OpenApiSchema audioClipsSchema)
                    audioClipsSchema.MaxItems = 12;
            }

            if (FindOperation(document, "updatePrivateNote") is { } updatePrivateNote &&
                updatePrivateNote.RequestBody is OpenApiRequestBody updateRequestBody)
            {
                updateRequestBody.Content ??= new Dictionary<string, OpenApiMediaType>();
                updateRequestBody.Content["application/merge-patch+json"] = new OpenApiMediaType
                {
                    Schema = new OpenApiSchemaReference("PrivateNoteMergePatch", document)
                };
                if (updateRequestBody.Content["multipart/form-data"] is OpenApiMediaType multipartMedia)
                {
                    multipartMedia.Encoding ??= new Dictionary<string, OpenApiEncoding>();
                    multipartMedia.Encoding["operations"] = new OpenApiEncoding { ContentType = "application/json" };
                }
            }
        }

        if (FindOperation(document, "listCustomerContacts") is { } contactList)
        {
            AddParameter(contactList, "page", ParameterLocation.Query, false, JsonSchemaType.Integer,
                minimum: 1, defaultValue: 1);
            AddParameter(contactList, "pageSize", ParameterLocation.Query, false, JsonSchemaType.Integer,
                minimum: 1, maximum: 100, defaultValue: 25);
            AddParameter(contactList, "q", ParameterLocation.Query, false, JsonSchemaType.String,
                maxLength: 100);
        }

        if (FindOperation(document, "listCommitments") is { } commitmentList)
        {
            AddParameter(commitmentList, "page", ParameterLocation.Query, false, JsonSchemaType.Integer, minimum: 1, defaultValue: 1);
            AddParameter(commitmentList, "pageSize", ParameterLocation.Query, false, JsonSchemaType.Integer, minimum: 1, maximum: 100, defaultValue: 25);
            AddParameter(commitmentList, "status", ParameterLocation.Query, false, JsonSchemaType.String);
            AddParameter(commitmentList, "category", ParameterLocation.Query, false, JsonSchemaType.String);
            AddParameter(commitmentList, "assignedUserId", ParameterLocation.Query, false, JsonSchemaType.String, "uuid");
            AddParameter(commitmentList, "customerId", ParameterLocation.Query, false, JsonSchemaType.String, "uuid");
            AddParameter(commitmentList, "activityId", ParameterLocation.Query, false, JsonSchemaType.String, "uuid");
            AddParameter(commitmentList, "dueDateFrom", ParameterLocation.Query, false, JsonSchemaType.String, "date");
            AddParameter(commitmentList, "dueDateTo", ParameterLocation.Query, false, JsonSchemaType.String, "date");
            AddParameter(commitmentList, "withoutDueDate", ParameterLocation.Query, false, JsonSchemaType.Boolean);
        }

        foreach (var operationId in new[] { "listActivities", "listCustomerActivities" })
        {
            if (FindOperation(document, operationId) is not { } activityList) continue;
            AddParameter(activityList, "type", ParameterLocation.Query, false, JsonSchemaType.String);
            AddParameter(activityList, "status", ParameterLocation.Query, false, JsonSchemaType.String);
            AddParameter(activityList, "q", ParameterLocation.Query, false, JsonSchemaType.String, maxLength: 100);
            AddParameter(activityList, "fromUtc", ParameterLocation.Query, false, JsonSchemaType.String, "date-time");
            AddParameter(activityList, "toUtc", ParameterLocation.Query, false, JsonSchemaType.String, "date-time");
            AddParameter(activityList, "section", ParameterLocation.Query, false, JsonSchemaType.String);
            AddParameter(activityList, "cursor", ParameterLocation.Query, false, JsonSchemaType.String, maxLength: 2048);
            AddParameter(activityList, "timelineReference", ParameterLocation.Query, false, JsonSchemaType.String, maxLength: 2048);
            AddParameter(activityList, "limit", ParameterLocation.Query, false, JsonSchemaType.Integer,
                minimum: 1, maximum: 100, defaultValue: 25);
        }

        if (FindOperation(document, "listActivities") is { } globalActivityList)
        {
            AddParameter(globalActivityList, "customerId", ParameterLocation.Query, false, JsonSchemaType.String, "uuid");
            AddParameter(globalActivityList, "commercialGroupId", ParameterLocation.Query, false, JsonSchemaType.String, "uuid");
        }

        foreach (var operationId in new[] { "createCustomerContact", "createCustomerActivity" })
        {
            if (FindOperation(document, operationId) is not { } createOperation) continue;
            AddParameter(createOperation, "X-CSRF-TOKEN", ParameterLocation.Header, false, JsonSchemaType.String,
                minLength: 1);
            AddParameter(createOperation, "Idempotency-Key", ParameterLocation.Header, true, JsonSchemaType.String,
                minLength: 16, maxLength: 128);
        }

        if (FindOperation(document, "createCommitment") is { } commitmentCreateOperation)
        {
            AddParameter(commitmentCreateOperation, "X-CSRF-TOKEN", ParameterLocation.Header, false, JsonSchemaType.String, minLength: 1);
            AddParameter(commitmentCreateOperation, "Idempotency-Key", ParameterLocation.Header, true, JsonSchemaType.String, minLength: 16, maxLength: 128);
        }

        if (FindOperation(document, "updateCommitment") is { } commitmentUpdateOperation)
        {
            AddParameter(commitmentUpdateOperation, "X-CSRF-TOKEN", ParameterLocation.Header, false, JsonSchemaType.String, minLength: 1);
            AddParameter(commitmentUpdateOperation, "If-Match", ParameterLocation.Header, true, JsonSchemaType.String, minLength: 1);
        }

        foreach (var operationId in new[] { "updateCustomerContact", "deleteCustomerContact", "updateCustomerActivity", "deleteCustomerActivity" })
        {
            if (FindOperation(document, operationId) is not { } operation) continue;
            AddParameter(operation, "X-CSRF-TOKEN", ParameterLocation.Header, false, JsonSchemaType.String,
                minLength: 1);
            AddParameter(operation, "If-Match", ParameterLocation.Header, true, JsonSchemaType.String,
                minLength: 1);
        }

        foreach (var operationId in new[] { "listCustomerContacts", "createCustomerContact", "getCustomerContact", "updateCustomerContact", "deleteCustomerContact", "listActivities", "listCustomerActivities", "createCustomerActivity", "getCustomerActivity", "updateCustomerActivity", "deleteCustomerActivity", "generateActivitySummary", "listCommitments", "createCommitment", "getCommitment", "updateCommitment" })
        {
            if (FindOperation(document, operationId) is { } operation)
                AddResponseHeader(operation, "429", "Retry-After", type: JsonSchemaType.Integer, minimum: 1);
        }

        foreach (var operationId in new[] { "listPrivateNotes", "createPrivateNote", "getPrivateNote", "updatePrivateNote", "deletePrivateNote", "uploadPrivateNoteAudio", "downloadPrivateNoteAudio", "deletePrivateNoteAudio", "createAiJob", "retryAiJob" })
        {
            if (FindOperation(document, operationId) is { } operation)
                AddResponseHeader(operation, "429", "Retry-After", type: JsonSchemaType.Integer, minimum: 1);
        }

        foreach (var schemaName in new[] { "CreateContactRequest", "Contact", "ContactMergePatch" })
        {
            if (document.Components is not { Schemas: { } schemas } ||
                !schemas.TryGetValue(schemaName, out var component) || component is not OpenApiSchema schema)
                continue;

            schema.AdditionalPropertiesAllowed = false;
            if (schema.Properties is { } properties && properties.TryGetValue("email", out var email) && email is OpenApiSchema emailSchema)
                emailSchema.Format = "email";
        }

        if (document.Components is { Schemas: { } activitySchemas })
        {
            static void SetStringEnum(OpenApiSchema schema, params string[] values)
            {
                schema.Type = JsonSchemaType.String;
                schema.Enum = values.Select(value => (JsonNode)JsonValue.Create(value)!).ToList();
            }

            if (activitySchemas.TryGetValue("ActivityType", out var activityTypeComponent) && activityTypeComponent is OpenApiSchema activityTypeSchema)
                SetStringEnum(activityTypeSchema, "VISIT", "CALL", "EMAIL", "MEETING", "MESSAGE");
            if (activitySchemas.TryGetValue("ActivityStatus", out var activityStatusComponent) && activityStatusComponent is OpenApiSchema activityStatusSchema)
                SetStringEnum(activityStatusSchema, "PLANNED", "COMPLETED", "CANCELLED");

            foreach (var schemaName in new[] { "Activity", "CreateActivityRequest", "ActivityMergePatch" })
            {
                if (!activitySchemas.TryGetValue(schemaName, out var component) || component is not OpenApiSchema schema || schema.Properties is null)
                    continue;
                if (schema.Properties.TryGetValue("title", out var title) && title is OpenApiSchema titleSchema)
                {
                    titleSchema.MaxLength = 200;
                    if (!string.Equals(schemaName, "ActivityMergePatch", StringComparison.Ordinal))
                    {
                        titleSchema.Type = JsonSchemaType.String;
                        titleSchema.MinLength = 1;
                    }
                }
                schema.AdditionalPropertiesAllowed = false;
                if (schema.Properties.TryGetValue("notes", out var notes) && notes is OpenApiSchema notesSchema) notesSchema.MaxLength = 20_000;
                if (schema.Properties.TryGetValue("summary", out var summary) && summary is OpenApiSchema summarySchema) summarySchema.MaxLength = 2_000;
                if (schema.Properties.TryGetValue("location", out var location) && location is OpenApiSchema locationSchema) locationSchema.MaxLength = 500;
                if (schema.Properties.TryGetValue("contactIds", out var contactIds) && contactIds is OpenApiSchema contactsSchema)
                {
                    contactsSchema.MaxItems = 100;
                    contactsSchema.UniqueItems = true;
                }
            }

            if (activitySchemas.TryGetValue("CreateActivityRequest", out var createComponent) && createComponent is OpenApiSchema createSchema)
            {
                createSchema.Required = new HashSet<string>(["title", "type", "startsAtUtc"], StringComparer.Ordinal);
                if (createSchema.Properties is { } properties && properties.TryGetValue("status", out var status) && status is OpenApiSchema statusSchema && statusSchema.OneOf is { } alternatives)
                {
                    var reference = alternatives.FirstOrDefault(alternative => alternative is OpenApiSchemaReference);
                    if (reference is not null)
                    {
                        properties["status"] = new OpenApiSchema
                        {
                            AllOf = [reference],
                            Default = JsonValue.Create("PLANNED")
                        };
                    }
                }
                if (createSchema.Properties is { } createProperties && createProperties.TryGetValue("contactIds", out var createContacts) && createContacts is OpenApiSchema createContactsSchema)
                    createContactsSchema.Type = JsonSchemaType.Array;
            }

            if (activitySchemas.TryGetValue("ActivityMergePatch", out var patchComponent) && patchComponent is OpenApiSchema patchSchema)
            {
                patchSchema.Required = new HashSet<string>(StringComparer.Ordinal);
                if (patchSchema.Properties is { } properties)
                {
                    foreach (var name in new[] { "type", "status" })
                    {
                        if (properties.TryGetValue(name, out var property) && property is OpenApiSchema propertySchema && propertySchema.OneOf is { } alternatives)
                        {
                            var reference = alternatives.FirstOrDefault(alternative => alternative is OpenApiSchemaReference);
                            if (reference is not null) properties[name] = reference;
                        }
                    }
                    properties["startsAtUtc"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "date-time" };
                    if (properties.TryGetValue("contactIds", out var contacts) && contacts is OpenApiSchema contactsSchema)
                    {
                        contactsSchema.Type = JsonSchemaType.Array;
                        contactsSchema.MaxItems = 100;
                        contactsSchema.UniqueItems = true;
                    }
                }
            }

            if (activitySchemas.TryGetValue("ActivityTimelineResponse", out var timelineComponent) &&
                timelineComponent is OpenApiSchema timelineSchema && timelineSchema.Properties is { } timelineProperties)
            {
                if (timelineProperties.TryGetValue("nextCursor", out var nextCursor) && nextCursor is OpenApiSchema nextCursorSchema)
                    nextCursorSchema.MaxLength = 2048;
                if (timelineProperties.TryGetValue("timelineReference", out var timelineReference) && timelineReference is OpenApiSchema timelineReferenceSchema)
                    timelineReferenceSchema.MaxLength = 2048;
                if (timelineProperties.ContainsKey("section"))
                    timelineProperties["section"] = new OpenApiSchemaReference("ActivitySection", document);
            }
        }

        // The AI summary endpoint is intentionally transport-only in Slice 1.
        // Keep its generated schema aligned with the approved contract even
        // though the application performs the same bounded validation before
        // invoking the provider port.
        if (document.Components is { Schemas: { } summarySchemas })
        {
            if (summarySchemas.TryGetValue("ActivitySummaryLength", out var lengthComponent) &&
                lengthComponent is OpenApiSchema lengthSchema)
            {
                lengthSchema.Type = JsonSchemaType.String;
                lengthSchema.Enum = new[] { "SHORT", "MEDIUM", "LONG" }
                    .Select(value => (JsonNode)JsonValue.Create(value)!).ToList();
            }

            if (summarySchemas.TryGetValue("GenerateActivitySummaryRequest", out var requestComponent) &&
                requestComponent is OpenApiSchema requestSchema && requestSchema.Properties is { } requestProperties)
            {
                requestSchema.AdditionalPropertiesAllowed = false;
                requestSchema.Description = "Current Activity form snapshot used only to propose a Summary. The request never identifies or mutates a persisted Activity.";
                requestSchema.Required = new HashSet<string>(["notes"], StringComparer.Ordinal);
                if (requestProperties.TryGetValue("notes", out var notesComponent) && notesComponent is OpenApiSchema notesSchema)
                {
                    notesSchema.Type = JsonSchemaType.String;
                    notesSchema.MinLength = 1;
                    notesSchema.MaxLength = 20_000;
                    notesSchema.Description = "Current Notes value; whitespace-only values are rejected by the API.";
                }

                if (requestProperties.ContainsKey("activityType"))
                    requestProperties["activityType"] = new OpenApiSchema
                    {
                        AllOf = [new OpenApiSchemaReference("ActivityType", document)],
                        Description = "Optional Activity type context. It may be omitted for a new form before a type is selected."
                    };

                if (requestProperties.ContainsKey("length"))
                    requestProperties["length"] = new OpenApiSchema
                    {
                        AllOf = [new OpenApiSchemaReference("ActivitySummaryLength", document)],
                        Default = JsonValue.Create("MEDIUM"),
                        Description = "Requested detail target. Omitting it uses MEDIUM."
                    };
            }

            if (summarySchemas.TryGetValue("ActivitySummaryProposal", out var proposalComponent) &&
                proposalComponent is OpenApiSchema proposalSchema && proposalSchema.Properties is { } proposalProperties)
            {
                proposalSchema.AdditionalPropertiesAllowed = false;
                proposalSchema.Required = new HashSet<string>(["summary"], StringComparer.Ordinal);
                if (proposalProperties.TryGetValue("summary", out var summaryComponent) && summaryComponent is OpenApiSchema summarySchema)
                {
                    summarySchema.Type = JsonSchemaType.String;
                    summarySchema.MinLength = 1;
                    summarySchema.MaxLength = 2_000;
                    summarySchema.Description = "Untrusted proposal text. It is not persisted until the user accepts it and saves the Activity normally.";
                }
            }
        }

        if (document.Components is { Schemas: { } commitmentSchemas })
        {
            static void SetCommitmentEnum(OpenApiSchema schema, params string[] values)
            {
                schema.Type = JsonSchemaType.String;
                schema.Enum = values.Select(value => (JsonNode)JsonValue.Create(value)!).ToList();
            }
            if (commitmentSchemas.TryGetValue("CommitmentCategory", out var categoryComponent) && categoryComponent is OpenApiSchema categorySchema)
                SetCommitmentEnum(categorySchema, "TASK", "FOLLOW_UP", "DELIVERABLE", "OTHER");
            if (commitmentSchemas.TryGetValue("CommitmentStatus", out var statusComponent) && statusComponent is OpenApiSchema statusSchema)
                SetCommitmentEnum(statusSchema, "OPEN", "COMPLETED", "CANCELLED");
            foreach (var schemaName in new[] { "Commitment", "CreateCommitmentRequest", "CommitmentMergePatch" })
            {
                if (!commitmentSchemas.TryGetValue(schemaName, out var component) || component is not OpenApiSchema schema) continue;
                schema.AdditionalPropertiesAllowed = false;
                if (schema.Properties is { } properties && properties.TryGetValue("description", out var description) && description is OpenApiSchema descriptionSchema)
                    descriptionSchema.MaxLength = 2_000;
            }
            if (commitmentSchemas.TryGetValue("Commitment", out var commitmentComponent) &&
                commitmentComponent is OpenApiSchema commitmentResponseSchema && commitmentResponseSchema.Properties is { } commitmentProperties &&
                commitmentProperties.TryGetValue("assignedUserDisplayName", out var assignedDisplay) && assignedDisplay is OpenApiSchema assignedDisplaySchema)
                assignedDisplaySchema.MaxLength = 200;
            if (commitmentSchemas.TryGetValue("CommitmentMergePatch", out var patchComponent) &&
                patchComponent is OpenApiSchema patchSchema && patchSchema.Properties is { } patchProperties)
            {
                patchSchema.Required = new HashSet<string>(StringComparer.Ordinal);
                if (patchProperties.TryGetValue("category", out var category) && category is OpenApiSchema patchCategorySchema)
                    patchProperties["category"] = new OpenApiSchema { AllOf = [new OpenApiSchemaReference("CommitmentCategory", document)] };
                if (patchProperties.TryGetValue("status", out var status) && status is OpenApiSchema patchStatusSchema)
                    patchProperties["status"] = new OpenApiSchema { AllOf = [new OpenApiSchemaReference("CommitmentStatus", document)] };
                foreach (var name in new[] { "description", "assignedUserId", "dueDate" })
                {
                    if (!patchProperties.TryGetValue(name, out var property) || property is not OpenApiSchema propertySchema) continue;
                    propertySchema.Type = name == "dueDate" ? JsonSchemaType.String | JsonSchemaType.Null : JsonSchemaType.String;
                    if (name == "description") propertySchema.MinLength = 1;
                    if (name == "assignedUserId") propertySchema.Format = "uuid";
                    if (name == "dueDate") propertySchema.Format = "date";
                }
            }
        }

        if (document.Components is { Schemas: { } aiJobSchemas })
        {
            if (aiJobSchemas.TryGetValue("AiJobCreateRequest", out var requestComponent) &&
                requestComponent is OpenApiSchema requestSchema && requestSchema.Properties is { } requestProperties)
            {
                requestSchema.AdditionalPropertiesAllowed = false;
                requestSchema.Required = new HashSet<string>(["privateNoteId", "clipIds"], StringComparer.Ordinal);
                if (requestProperties.TryGetValue("clipIds", out var clipIdsComponent) && clipIdsComponent is OpenApiSchema clipIdsSchema)
                {
                    clipIdsSchema.MinItems = 1;
                    clipIdsSchema.MaxItems = 12;
                    clipIdsSchema.UniqueItems = true;
                }
            }

            if (aiJobSchemas.TryGetValue("AiJobResponse", out var responseComponent) &&
                responseComponent is OpenApiSchema responseSchema && responseSchema.Properties is { } responseProperties)
            {
                responseSchema.AdditionalPropertiesAllowed = false;
                responseSchema.Required = new HashSet<string>(
                    ["id", "privateNoteId", "sourceClipIds", "status", "executionNumber", "automaticAttemptsInExecution", "totalAutomaticAttempts", "lastFailureCode", "lastFailureRecoverable", "nextAttemptAtUtc", "createdAtUtc", "updatedAtUtc"], StringComparer.Ordinal);
                if (responseProperties.TryGetValue("status", out var statusComponent) && statusComponent is OpenApiSchema statusSchema)
                {
                    statusSchema.Type = JsonSchemaType.String;
                    statusSchema.Enum =
                    [
                        JsonValue.Create("PENDING")!,
                        JsonValue.Create("PROCESSING")!,
                        JsonValue.Create("COMPLETED")!,
                        JsonValue.Create("FAILED")!
                    ];
                }
                if (responseProperties.TryGetValue("sourceClipIds", out var sourceClipIdsComponent) && sourceClipIdsComponent is OpenApiSchema sourceClipIdsSchema)
                {
                    sourceClipIdsSchema.MinItems = 1;
                    sourceClipIdsSchema.MaxItems = 12;
                    sourceClipIdsSchema.UniqueItems = true;
                }
                if (responseProperties.TryGetValue("executionNumber", out var executionComponent) && executionComponent is OpenApiSchema executionSchema)
                {
                    executionSchema.Type = JsonSchemaType.Integer;
                    executionSchema.Format = "int64";
                    executionSchema.Minimum = "1";
                }
                if (responseProperties.TryGetValue("automaticAttemptsInExecution", out var attemptsComponent) && attemptsComponent is OpenApiSchema attemptsSchema)
                {
                    attemptsSchema.Type = JsonSchemaType.Integer;
                    attemptsSchema.Minimum = "0";
                    attemptsSchema.Maximum = "3";
                }
                if (responseProperties.TryGetValue("totalAutomaticAttempts", out var totalAttemptsComponent) && totalAttemptsComponent is OpenApiSchema totalAttemptsSchema)
                {
                    totalAttemptsSchema.Type = JsonSchemaType.Integer;
                    totalAttemptsSchema.Format = "int64";
                    totalAttemptsSchema.Minimum = "0";
                }
                if (responseProperties.TryGetValue("lastFailureRecoverable", out var recoverableComponent) && recoverableComponent is OpenApiSchema recoverableSchema)
                    recoverableSchema.Type = JsonSchemaType.Boolean;

                if (aiJobSchemas.TryGetValue("AiJobRetryRequest", out var retryRequestComponent) &&
                    retryRequestComponent is OpenApiSchema retryRequestSchema && retryRequestSchema.Properties is { } retryRequestProperties)
                {
                    retryRequestSchema.AdditionalPropertiesAllowed = false;
                    retryRequestSchema.Required = new HashSet<string>(["expectedExecutionNumber"], StringComparer.Ordinal);
                    if (retryRequestProperties.TryGetValue("expectedExecutionNumber", out var expectedExecutionComponent) &&
                        expectedExecutionComponent is OpenApiSchema expectedExecutionSchema)
                    {
                        expectedExecutionSchema.Type = JsonSchemaType.Integer;
                        expectedExecutionSchema.Format = "int64";
                        expectedExecutionSchema.Minimum = "1";
                    }
                }

                var legacySourceClipIds = ArraySchema(StringSchema(format: "uuid"), minItems: 1, maxItems: 12, uniqueItems: true);
                legacySourceClipIds.Description = "Exact source clip order selected by the owner.";
                aiJobSchemas["AiJobResultSource"] = ObjectSchema(
                    new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
                    {
                        ["privateNoteId"] = StringSchema(format: "uuid"),
                        ["clipIds"] = legacySourceClipIds
                    },
                    "privateNoteId", "clipIds");
                aiJobSchemas["AiJobResultExtraction"] = ObjectSchema(
                    new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
                    {
                        ["summary"] = StringSchema(),
                        ["keyPoints"] = ArraySchema(StringSchema())
                    },
                    "summary", "keyPoints");
                aiJobSchemas["AiJobResultProviders"] = ObjectSchema(
                    new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
                    {
                        ["transcriptionProvider"] = StringSchema(),
                        ["transcriptionModel"] = StringSchema(),
                        ["extractionProvider"] = StringSchema(),
                        ["extractionModel"] = StringSchema()
                    },
                    "transcriptionProvider", "transcriptionModel", "extractionProvider", "extractionModel");
                var legacyResultSchema = ObjectSchema(
                    new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
                    {
                        ["schemaVersion"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Enum = [JsonValue.Create(1)!] },
                        ["source"] = new OpenApiSchemaReference("AiJobResultSource", document),
                        ["status"] = new OpenApiSchema { Type = JsonSchemaType.String, Enum = [JsonValue.Create("COMPLETED")!] },
                        ["transcript"] = StringSchema(),
                        ["extraction"] = new OpenApiSchemaReference("AiJobResultExtraction", document),
                        ["providers"] = new OpenApiSchemaReference("AiJobResultProviders", document)
                    },
                    "schemaVersion", "source", "status", "transcript", "extraction", "providers");
                legacyResultSchema.Description = "Version 1 single-result payload retained for existing jobs.";
                aiJobSchemas["AiJobResult"] = legacyResultSchema;

                var multiClipIdsSchema = ArraySchema(StringSchema(format: "uuid"), minItems: 1, maxItems: 12, uniqueItems: true);
                multiClipIdsSchema.Description = "Exact source clip order selected by the owner.";
                var multiClipSourceSchema = ObjectSchema(
                    new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
                    {
                        ["privateNoteId"] = StringSchema(format: "uuid"),
                        ["clipIds"] = multiClipIdsSchema,
                        ["sourceFingerprint"] = StringSchema(pattern: "^[a-f0-9]{64}$")
                    },
                    "privateNoteId", "clipIds", "sourceFingerprint");
                aiJobSchemas["AiJobMultiClipSource"] = multiClipSourceSchema;
                aiJobSchemas["AiJobClipTranscript"] = ObjectSchema(
                    new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
                    {
                        ["clipId"] = StringSchema(format: "uuid"),
                        ["transcript"] = StringSchema(description: "UTF-8 byte size is bounded by the configured per-clip limit."),
                        ["transcriptionProvider"] = StringSchema(minLength: 1, maxLength: 128),
                        ["transcriptionModel"] = StringSchema(minLength: 1, maxLength: 128)
                    },
                    "clipId", "transcript", "transcriptionProvider", "transcriptionModel");
                var structuredExtractionV1Schema = ObjectSchema(
                    new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
                    {
                        ["schemaVersion"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Enum = [JsonValue.Create(1)!] },
                        ["summary"] = StringSchema(minLength: 1),
                        ["keyPoints"] = ArraySchema(StringSchema(minLength: 1), maxItems: 50),
                        ["provider"] = StringSchema(minLength: 1, maxLength: 128),
                        ["model"] = StringSchema(minLength: 1, maxLength: 128)
                    },
                    "schemaVersion", "summary", "keyPoints", "provider", "model");
                structuredExtractionV1Schema.Description = "Historical strict version 1 extraction schema; encoded size is bounded by configuration.";
                aiJobSchemas["AiJobStructuredExtractionV1"] = structuredExtractionV1Schema;

                var extractedCommercialItemSchema = ObjectSchema(
                    new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
                    {
                        ["kind"] = new OpenApiSchema
                        {
                            Type = JsonSchemaType.String,
                            Enum =
                            [
                                JsonValue.Create("CUSTOMER_MENTION")!, JsonValue.Create("CONTACT_MENTION")!,
                                JsonValue.Create("VISIT_PURPOSE")!, JsonValue.Create("CUSTOMER_NEED")!,
                                JsonValue.Create("PRODUCT_MENTION")!, JsonValue.Create("COMPETITOR_MENTION")!,
                                JsonValue.Create("ACTIVITY")!, JsonValue.Create("PENDING_ACTION")!,
                                JsonValue.Create("COMMITMENT")!, JsonValue.Create("DATE")!, JsonValue.Create("FOLLOW_UP")!
                            ]
                        },
                        ["text"] = StringSchema(minLength: 1, maxLength: 2_000),
                        ["evidence"] = StringSchema(minLength: 1, maxLength: 1_000),
                        ["certainty"] = new OpenApiSchema
                        {
                            Type = JsonSchemaType.String,
                            Enum = [JsonValue.Create("EXPLICIT")!, JsonValue.Create("UNCERTAIN")!]
                        },
                        ["clipId"] = StringSchema(format: "uuid")
                    },
                    "kind", "text", "evidence", "certainty", "clipId");
                extractedCommercialItemSchema.Description = "Untrusted private commercial detail with exact transcript evidence and source clip provenance.";
                aiJobSchemas["AiJobExtractedCommercialItem"] = extractedCommercialItemSchema;

                var structuredExtractionV2Schema = ObjectSchema(
                    new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
                    {
                        ["schemaVersion"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Enum = [JsonValue.Create(2)!] },
                        ["summary"] = StringSchema(minLength: 1, maxLength: 4_000),
                        ["keyPoints"] = ArraySchema(StringSchema(minLength: 1, maxLength: 2_000), maxItems: 50),
                        ["items"] = ArraySchema(new OpenApiSchemaReference("AiJobExtractedCommercialItem", document), maxItems: 50),
                        ["promptVersion"] = StringSchema(minLength: 1, maxLength: 128),
                        ["provider"] = StringSchema(minLength: 1, maxLength: 128),
                        ["model"] = StringSchema(minLength: 1, maxLength: 128)
                    },
                    "schemaVersion", "summary", "keyPoints", "items", "promptVersion", "provider", "model");
                structuredExtractionV2Schema.Description = "Strict version 2 extraction schema; items are private suggestions and do not represent CRM writes. Encoded size is bounded by configuration.";
                aiJobSchemas["AiJobStructuredExtractionV2"] = structuredExtractionV2Schema;

                var structuredExtractionSchema = new OpenApiSchema
                {
                    OneOf =
                    [
                        new OpenApiSchemaReference("AiJobStructuredExtractionV1", document),
                        new OpenApiSchemaReference("AiJobStructuredExtractionV2", document)
                    ],
                    Description = "Versioned extraction schema independent of the enclosing multi-clip result document version. Historical version 1 results remain readable."
                };
                aiJobSchemas["AiJobStructuredExtraction"] = structuredExtractionSchema;
                var completedTranscriptionsSchema = ArraySchema(
                    new OpenApiSchemaReference("AiJobClipTranscript", document), minItems: 1, maxItems: 12);
                completedTranscriptionsSchema.Description = "Completed clip transcriptions in source order; this is a prefix until all clips are complete. Each transcript and the aggregate are bounded by configured UTF-8 byte limits.";
                var multiClipResultSchema = ObjectSchema(
                    new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
                    {
                        ["schemaVersion"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Enum = [JsonValue.Create(2)!] },
                        ["source"] = new OpenApiSchemaReference("AiJobMultiClipSource", document),
                        ["status"] = new OpenApiSchema
                        {
                            Type = JsonSchemaType.String,
                            Enum = [JsonValue.Create("PARTIAL")!, JsonValue.Create("COMPLETED")!]
                        },
                        ["transcriptions"] = completedTranscriptionsSchema,
                        ["extraction"] = new OpenApiSchema
                        {
                            OneOf =
                            [
                                new OpenApiSchemaReference("AiJobStructuredExtraction", document),
                                new OpenApiSchema { Type = JsonSchemaType.Null }
                            ]
                        }
                    },
                    "schemaVersion", "source", "status", "transcriptions", "extraction");
                multiClipResultSchema.Description = "Version 2 ordered, incrementally persisted multi-clip result document; its schemaVersion is independent from extraction.schemaVersion. Configurable UTF-8 defaults are 65536 bytes per transcript, 524288 bytes total transcripts, 65536 bytes for extraction and 1048576 bytes for the full persisted JSON document.";
                aiJobSchemas["AiJobMultiClipResult"] = multiClipResultSchema;
                responseProperties["result"] = new OpenApiSchema
                {
                    OneOf =
                    [
                        new OpenApiSchemaReference("AiJobResult", document),
                        new OpenApiSchemaReference("AiJobMultiClipResult", document),
                        new OpenApiSchema { Type = JsonSchemaType.Null }
                    ]
                };
            }

            if (aiJobSchemas.TryGetValue("AiJobResult", out var resultComponent) &&
                resultComponent is OpenApiSchema resultSchema && resultSchema.Properties is { } resultProperties)
            {
                resultSchema.AdditionalPropertiesAllowed = false;
                resultSchema.Required = new HashSet<string>(
                    ["schemaVersion", "source", "status", "transcript", "extraction", "providers"], StringComparer.Ordinal);
                if (resultProperties.TryGetValue("schemaVersion", out var versionComponent) && versionComponent is OpenApiSchema versionSchema)
                {
                    versionSchema.Type = JsonSchemaType.Integer;
                    versionSchema.Enum = [JsonValue.Create(1)!];
                }
                if (resultProperties.TryGetValue("status", out var resultStatusComponent) && resultStatusComponent is OpenApiSchema resultStatusSchema)
                {
                    resultStatusSchema.Type = JsonSchemaType.String;
                    resultStatusSchema.Enum = [JsonValue.Create("COMPLETED")!];
                }
            }

            foreach (var schemaShape in new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["AiJobResultSource"] = ["privateNoteId", "clipIds"],
                ["AiJobResultExtraction"] = ["summary", "keyPoints"],
                ["AiJobResultProviders"] = ["transcriptionProvider", "transcriptionModel", "extractionProvider", "extractionModel"]
            })
            {
                if (aiJobSchemas.TryGetValue(schemaShape.Key, out var component) &&
                    component is OpenApiSchema schema)
                {
                    schema.AdditionalPropertiesAllowed = false;
                    schema.Required = new HashSet<string>(schemaShape.Value, StringComparer.Ordinal);
                    if (schemaShape.Key == "AiJobResultSource" && schema.Properties is { } sourceProperties &&
                        sourceProperties.TryGetValue("clipIds", out var resultClipIdsComponent) &&
                        resultClipIdsComponent is OpenApiSchema resultClipIdsSchema)
                    {
                        resultClipIdsSchema.MinItems = 1;
                        resultClipIdsSchema.MaxItems = 12;
                        resultClipIdsSchema.UniqueItems = true;
                    }
                }
            }
        }

        if (document.Components is { Schemas: { } problemSchemas } &&
            problemSchemas.TryGetValue("ProblemDetails", out var problemComponent) && problemComponent is OpenApiSchema problemDetails)
        {
            if (problemDetails.Properties is { } properties)
            {
                properties["type"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri-reference" };
                properties["title"] = new OpenApiSchema { Type = JsonSchemaType.String };
                properties["status"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int32" };
                properties["detail"] = new OpenApiSchema { Type = JsonSchemaType.String };
                properties["instance"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri-reference" };
                properties["code"] = new OpenApiSchema { Type = JsonSchemaType.String };
                properties["correlationId"] = new OpenApiSchema { Type = JsonSchemaType.String };
            }

            problemDetails.Required = new HashSet<string>(StringComparer.Ordinal)
            {
                "type", "title", "status", "correlationId"
            };
        }

        if (FindOperation(document, "listCustomers") is { } customerList)
        {
            AddParameter(customerList, "groupId", ParameterLocation.Query, false, JsonSchemaType.String, "uuid");
            AddParameter(customerList, "withoutGroup", ParameterLocation.Query, false, JsonSchemaType.Boolean);
        }

        return Task.CompletedTask;
    });
});
builder.Services.AddHealthChecks()
    .AddCheck<PostgresHealthCheck>("postgres", tags: ["ready"]);
builder.Services.AddDictatiaIdentity(builder.Configuration, builder.Environment);
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    // Forwarded headers are ignored by default. They become effective only
    // when the deployment explicitly lists the proxy IPs or CIDR networks
    // that are allowed to send them.
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownProxies.Clear();
    options.KnownIPNetworks.Clear();

    foreach (var value in builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").GetChildren()
                 .Select(child => child.Value!)
                 .Where(value => !string.IsNullOrWhiteSpace(value)))
    {
        if (!IPAddress.TryParse(value, out var address))
        {
            throw new InvalidOperationException($"ForwardedHeaders:KnownProxies contains an invalid IP address: {value}");
        }

        options.KnownProxies.Add(address);
    }

    foreach (var value in builder.Configuration.GetSection("ForwardedHeaders:KnownNetworks").GetChildren()
                 .Select(child => child.Value!)
                 .Where(value => !string.IsNullOrWhiteSpace(value)))
    {
        try
        {
            options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(value));
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException($"ForwardedHeaders:KnownNetworks contains an invalid CIDR network: {value}", exception);
        }
    }
});

builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(options =>
{
    options.IncludeScopes = true;
    options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffzzz ";
});

var app = builder.Build();
var hasExplicitForwardedHeaderTrust =
    app.Configuration.GetSection("ForwardedHeaders:KnownProxies").GetChildren()
        .Any(child => !string.IsNullOrWhiteSpace(child.Value)) ||
    app.Configuration.GetSection("ForwardedHeaders:KnownNetworks").GetChildren()
        .Any(child => !string.IsNullOrWhiteSpace(child.Value));

if (builder.Configuration.GetValue("Database:ApplyMigrations", true))
{
    await using var migrationScope = app.Services.CreateAsyncScope();
    await migrationScope.ServiceProvider.GetRequiredService<DatabaseMigrationRunner>()
        .ApplyAsync(CancellationToken.None);
}

if (!hasExplicitForwardedHeaderTrust)
{
    // ASP.NET Core treats empty KnownProxies/KnownIPNetworks as unrestricted.
    // Strip forwarded identity headers until an operator explicitly configures
    // the proxy addresses or CIDR networks allowed to send them.
    app.Use(async (context, next) =>
    {
        context.Request.Headers.Remove("X-Forwarded-For");
        context.Request.Headers.Remove("X-Forwarded-Proto");
        await next();
    });
}

app.UseForwardedHeaders();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<SafeExceptionMiddleware>();
app.UseAuthentication();
app.UseAuthorization();
app.UseStatusCodePages(async statusContext =>
{
    var context = statusContext.HttpContext;
    if (context.Response.StatusCode < StatusCodes.Status400BadRequest ||
        context.Response.HasStarted ||
        context.Response.ContentLength is not null)
    {
        return;
    }

    var title = context.Response.StatusCode == StatusCodes.Status404NotFound
        ? "Resource Not Found"
        : "Request Failed";
    await ProblemDetailsResponse.WriteAsync(context, context.Response.StatusCode, title, "http_error");
});

app.MapOpenApi("/openapi/{documentName}.json");
app.MapGet("/health/live", HealthEndpointHandlers.GetLiveness)
    .WithName("getLiveness")
    .WithTags("Operations")
    .Produces<HealthResponse>(StatusCodes.Status200OK)
    .ProducesProblem(StatusCodes.Status404NotFound);
app.MapGet("/health/ready", HealthEndpointHandlers.GetReadiness)
    .WithName("getReadiness")
    .WithTags("Operations")
    .Produces<HealthResponse>(StatusCodes.Status200OK)
    .Produces<HealthResponse>(StatusCodes.Status503ServiceUnavailable)
    .ProducesProblem(StatusCodes.Status404NotFound);
app.MapIdentityEndpoints();
app.MapInvitationEndpoints();
app.MapUserCatalogEndpoints();
app.MapIntegrationEndpoints();
app.MapCustomerEndpoints();
app.MapCommercialGroupEndpoints();
app.MapContactEndpoints();
app.MapActivityEndpoints();
app.MapActivitySummaryEndpoints();
app.MapCommitmentEndpoints();
app.MapPrivateNoteEndpoints();
app.MapAiJobEndpoints();

if (app.Environment.IsEnvironment("Testing"))
{
    // This route exists only in the test host so the global error contract is
    // exercised without exposing a diagnostic endpoint in a real deployment.
    app.MapGet("/__test__/throw", (HttpContext _) => throw new InvalidOperationException("test-internal-detail"));
}

app.Run();

public partial class Program
{
}
