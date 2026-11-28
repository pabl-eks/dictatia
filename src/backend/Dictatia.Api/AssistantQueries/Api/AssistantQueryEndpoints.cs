using System.Text.Json;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Serialization;
using Dictatia.Api.AIProcessing.Application;
using Dictatia.Api.AIProcessing.Domain;
using Dictatia.Api.AssistantQueries.Application;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Infrastructure.Security;
using Dictatia.Api.Infrastructure;
using Dictatia.Api.Recordings.Application;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace Dictatia.Api.AssistantQueries.Api;

public static class AssistantQueryEndpoints
{
    private const int MaxJsonBodyBytes = 262_144;
    private const long MaxVoiceAudioBytes = 25_000_000;
    private const long MaxMultipartBodyBytes = MaxVoiceAudioBytes + 131_072;
    private const int MaxQueryTextLength = 2_000;
    private const int MaxConversationContextLength = 8_192;
    private const int MaxTimeZoneIdLength = 64;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) }
    };

    public static IEndpointRouteBuilder MapAssistantQueryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/v1/assistant/queries", QueryText)
            .WithName("queryAssistant").WithTags("Assistant").RequireAuthorization()
            .Accepts<AssistantQueryRequest>("application/json")
            .Produces<AssistantQueryResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType).ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests).ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable).ProducesProblem(StatusCodes.Status504GatewayTimeout);
        endpoints.MapPost("/api/v1/assistant/queries/voice", QueryVoice)
            .WithName("queryAssistantByVoice").WithTags("Assistant").RequireAuthorization()
            .Accepts<AssistantQueryVoiceRequest>("multipart/form-data")
            .Produces<AssistantQueryResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType).ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests).ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable).ProducesProblem(StatusCodes.Status504GatewayTimeout);
        return endpoints;
    }

    private static async Task<IResult> QueryText(HttpContext context, IAntiforgery antiforgery,
        AuthenticationService authentication, AuthRateLimiter rateLimiter, AssistantQueryService service,
        ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("Dictatia.AssistantQueryEndpoints");
        var startedAt = Stopwatch.GetTimestamp();
        using var correlationScope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["CorrelationId"] = context.TraceIdentifier
        });
        SetNoStore(context);
        var actor = await AuthorizeAsync(context, authentication, cancellationToken);
        if (actor is null) return Results.Empty;
        if (actor.UserId is not null && !await ValidateCsrfAsync(context, antiforgery, logger)) return Results.Empty;
        if (!await TryConsumeRateLimitAsync(context, rateLimiter, actor, logger)) return Results.Empty;
        if (!(context.Request.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) ?? false))
            return await Problem(context, 415, "Unsupported Media Type", "unsupported_media_type");

        var body = await ReadBoundedBodyAsync(context, MaxJsonBodyBytes, cancellationToken);
        if (body is null) return Results.Empty;
        if (!TryParseTextRequest(body, out var request, out var errors, out var invalidJson))
        {
            if (invalidJson)
            {
                LogAssistantFailure(logger, context, "input_validation", 400, "invalid_json", startedAt);
                return await Problem(context, 400, "Bad Request", "invalid_json");
            }
            LogAssistantFailure(logger, context, "input_validation", 422, "validation_error", startedAt);
            return await Validation(context, errors!);
        }
        if (!ValidateTimeZoneId(request!.TimeZoneId, out var timeZoneError))
        {
            LogAssistantFailure(logger, context, "input_validation", 422, "validation_error", startedAt);
            return await Validation(context, new(StringComparer.Ordinal) { ["timeZoneId"] = [timeZoneError!] });
        }

        try
        {
            var answer = await service.QueryAsync(request.QueryText!.Trim(), actor, request.TimeZoneId, null,
                cancellationToken, request.ConversationContext, context.TraceIdentifier);
            logger.LogInformation("Assistant query completed. CorrelationId={CorrelationId} Operation=text Intent={Intent} Status={Status} HttpStatus=200 DurationMs={DurationMs}",
                context.TraceIdentifier, answer.Intent, answer.Status, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
            return Results.Json(ToResponse(answer), JsonOptions);
        }
        catch (AssistantQueryAuthorizationException)
        {
            LogAssistantFailure(logger, context, "authorization", 403, "forbidden", startedAt);
            return await Problem(context, 403, "Forbidden", "forbidden");
        }
        catch (AssistantQueryValidationException exception)
        {
            LogAssistantFailure(logger, context, "validation", 422, "validation_error", startedAt);
            return await Validation(context, new(StringComparer.Ordinal) { [exception.Field] = [exception.Message] });
        }
        catch (AssistantQueryInterpreterException exception) when (exception.Unavailable)
        {
            LogAssistantFailure(logger, context, "intent_interpretation", 503, "assistant_query_unavailable", startedAt, exception.FailureCode);
            return await Problem(context, 503, "Service Unavailable", "assistant_query_unavailable");
        }
        catch (AssistantQueryInterpreterException exception) when (exception.Timeout)
        {
            LogAssistantFailure(logger, context, "intent_interpretation", 504, "assistant_query_timeout", startedAt, exception.FailureCode);
            return await Problem(context, 504, "Gateway Timeout", "assistant_query_timeout");
        }
        catch (AssistantQueryInterpreterException exception)
        {
            LogAssistantFailure(logger, context, "intent_interpretation", 502, "assistant_query_provider_failure", startedAt,
                exception.FailureCode, exception.InnerException);
            return await Problem(context, 502, "Bad Gateway", "assistant_query_provider_failure");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation("Assistant query canceled. CorrelationId={CorrelationId} Phase=processing DurationMs={DurationMs}",
                context.TraceIdentifier, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
            return Results.Empty;
        }
        catch (Exception exception)
        {
            LogAssistantFailure(logger, context, "request_processing", 500, "internal_error", startedAt, exception.GetType().Name, exception);
            return await Problem(context, 500, "Internal Server Error", "internal_error");
        }
    }

    private static async Task<IResult> QueryVoice(HttpContext context, IAntiforgery antiforgery,
        AuthenticationService authentication, AuthRateLimiter rateLimiter, IPrivateNoteAudioStorage audioStorage,
        IAiTranscriptionProvider transcriptionProvider, AssistantQueryService service,
        ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("Dictatia.AssistantQueryEndpoints");
        var startedAt = Stopwatch.GetTimestamp();
        using var correlationScope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["CorrelationId"] = context.TraceIdentifier
        });
        SetNoStore(context);
        var actor = await AuthorizeAsync(context, authentication, cancellationToken);
        if (actor is null) return Results.Empty;
        if (actor.UserId is not null && !await ValidateCsrfAsync(context, antiforgery, logger)) return Results.Empty;
        if (!await TryConsumeRateLimitAsync(context, rateLimiter, actor, logger)) return Results.Empty;
        if (!(context.Request.ContentType?.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase) ?? false))
            return await Problem(context, 415, "Unsupported Media Type", "unsupported_media_type");
        if (context.Request.ContentLength > MaxMultipartBodyBytes)
            return await Problem(context, 413, "Payload Too Large", "payload_too_large");

        string? tempPath = null;
        string? transcribedQueryText = null;
        var phase = "upload_validation";
        try
        {
            var upload = await StageVoiceUploadAsync(context, audioStorage, cancellationToken);
            tempPath = upload.TempPath;
            if (upload.Errors is not null) return await Validation(context, upload.Errors);
            if (upload.Audio is null || tempPath is null)
                return await Validation(context, new(StringComparer.Ordinal) { ["audio"] = ["Exactly one supported audio file is required."] });
            if (upload.Audio.ByteLength > MaxVoiceAudioBytes)
                return await Problem(context, 413, "Payload Too Large", "payload_too_large");
            if (!ValidateTimeZoneId(upload.TimeZoneId, out var timezoneError))
                return await Validation(context, new(StringComparer.Ordinal) { ["timeZoneId"] = [timezoneError!] });
            AssistantQueryConversationContext? boundedContext;
            try { boundedContext = AssistantQueryService.ValidateConversationContext(upload.ConversationContext); }
            catch (AssistantQueryValidationException exception)
            { return await Validation(context, new(StringComparer.Ordinal) { [exception.Field] = [exception.Message] }); }

            await using var audio = new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            phase = "transcription";
            var transcriptionStartedAt = Stopwatch.GetTimestamp();
            var transcript = await transcriptionProvider.TranscribeTransientAsync(
                new AiEphemeralTranscriptionRequest(audio, upload.Audio.ContentType, upload.Audio.ByteLength), cancellationToken);
            if (string.IsNullOrWhiteSpace(transcript.Transcript) || transcript.Transcript.Length > MaxQueryTextLength)
                return await Problem(context, 502, "Bad Gateway", "assistant_query_transcription_failure");
            var text = transcript.Transcript.Trim();
            transcribedQueryText = text;
            logger.LogInformation("Assistant voice phase completed. CorrelationId={CorrelationId} Phase=transcription HttpStatus=200 DurationMs={DurationMs}",
                context.TraceIdentifier, Stopwatch.GetElapsedTime(transcriptionStartedAt).TotalMilliseconds);
            phase = "intent_interpretation_and_crm_query";
            var answer = await service.QueryAsync(text, actor, upload.TimeZoneId, text, cancellationToken,
                boundedContext, context.TraceIdentifier);
            logger.LogInformation("Assistant voice query completed. CorrelationId={CorrelationId} Operation=voice Intent={Intent} Status={Status} HttpStatus=200 DurationMs={DurationMs}",
                context.TraceIdentifier, answer.Intent, answer.Status, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
            return Results.Json(ToResponse(answer), JsonOptions);
        }
        catch (AudioValidationException exception) when (exception.Code == "payload_too_large")
        { LogAssistantFailure(logger, context, phase, 413, "payload_too_large", startedAt); return await Problem(context, 413, "Payload Too Large", "payload_too_large", transcribedQueryText); }
        catch (AudioValidationException exception)
        { LogAssistantFailure(logger, context, phase, 422, "validation_error", startedAt, exception.Code); return await Validation(context, new(StringComparer.Ordinal) { ["audio"] = [exception.Code] }); }
        catch (AiProviderException exception) when (exception.FailureCode == AiJobFailureCodes.ProviderTimeout)
        { LogAssistantFailure(logger, context, phase, 504, "assistant_query_transcription_timeout", startedAt, exception.FailureCode); return await Problem(context, 504, "Gateway Timeout", "assistant_query_transcription_timeout", transcribedQueryText); }
        catch (AiProviderException)
        { LogAssistantFailure(logger, context, phase, 502, "assistant_query_transcription_failure", startedAt); return await Problem(context, 502, "Bad Gateway", "assistant_query_transcription_failure", transcribedQueryText); }
        catch (AssistantQueryAuthorizationException) { LogAssistantFailure(logger, context, phase, 403, "forbidden", startedAt); return await Problem(context, 403, "Forbidden", "forbidden", transcribedQueryText); }
        catch (AssistantQueryValidationException exception)
        { LogAssistantFailure(logger, context, phase, 422, "validation_error", startedAt); return await Validation(context, new(StringComparer.Ordinal) { [exception.Field] = [exception.Message] }, transcribedQueryText); }
        catch (AssistantQueryInterpreterException exception) when (exception.Unavailable)
        { LogAssistantFailure(logger, context, phase, 503, "assistant_query_unavailable", startedAt, exception.FailureCode); return await Problem(context, 503, "Service Unavailable", "assistant_query_unavailable", transcribedQueryText); }
        catch (AssistantQueryInterpreterException exception) when (exception.Timeout)
        { LogAssistantFailure(logger, context, phase, 504, "assistant_query_timeout", startedAt, exception.FailureCode); return await Problem(context, 504, "Gateway Timeout", "assistant_query_timeout", transcribedQueryText); }
        catch (AssistantQueryInterpreterException exception)
        { LogAssistantFailure(logger, context, phase, 502, "assistant_query_provider_failure", startedAt, exception.FailureCode, exception.InnerException); return await Problem(context, 502, "Bad Gateway", "assistant_query_provider_failure", transcribedQueryText); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        { logger.LogInformation("Assistant voice query canceled. CorrelationId={CorrelationId} Phase={Phase} DurationMs={DurationMs}", context.TraceIdentifier, phase, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds); return Results.Empty; }
        catch (IOException)
        { LogAssistantFailure(logger, context, phase, 503, "assistant_query_transcription_unavailable", startedAt); return await Problem(context, 503, "Service Unavailable", "assistant_query_transcription_unavailable", transcribedQueryText); }
        catch (Exception exception)
        { LogAssistantFailure(logger, context, phase, 500, "internal_error", startedAt, exception.GetType().Name, exception); return await Problem(context, 500, "Internal Server Error", "internal_error", transcribedQueryText); }
        finally
        {
            if (tempPath is not null)
            {
                try { File.Delete(tempPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
    private static async Task<(string? TempPath, ValidatedAudio? Audio, string? TimeZoneId, AssistantQueryConversationContext? ConversationContext, Dictionary<string, string[]>? Errors)> StageVoiceUploadAsync(
        HttpContext context, IPrivateNoteAudioStorage storage, CancellationToken cancellationToken)
    {
        if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var mediaType))
            return InvalidVoice("The multipart content type is invalid.");
        var boundary = HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value;
        if (string.IsNullOrWhiteSpace(boundary) || boundary.Length > 128)
            return InvalidVoice("The multipart boundary is invalid.");

        var reader = new MultipartReader(boundary, context.Request.Body) { BodyLengthLimit = MaxMultipartBodyBytes };
        string? tempPath = null;
        ValidatedAudio? audio = null;
        string? timeZoneId = null;
        AssistantQueryConversationContext? conversationContext = null;
        var sawAudio = false;
        var sawTimeZone = false;
        var sawConversationContext = false;
        try
        {
            MultipartSection? section;
            while ((section = await reader.ReadNextSectionAsync(cancellationToken)) is not null)
            {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition) ||
                    !string.Equals(disposition.DispositionType.Value, "form-data", StringComparison.OrdinalIgnoreCase))
                    return InvalidVoice("A multipart field is invalid.", tempPath, audio, timeZoneId, conversationContext);
                var name = HeaderUtilities.RemoveQuotes(disposition.Name).Value;
                if (string.Equals(name, "audio", StringComparison.Ordinal))
                {
                    if (sawAudio || !disposition.FileName.HasValue)
                        return InvalidVoice("Exactly one audio file is supported.", tempPath, audio, timeZoneId, conversationContext);
                    sawAudio = true;
                    var fileName = HeaderUtilities.RemoveQuotes(disposition.FileName).Value;
                    var staged = await storage.StageAsync(new PrivateNoteAudioUpload(section.Body, section.ContentType, fileName), cancellationToken);
                    tempPath = staged.TempPath;
                    audio = staged.Audio;
                }
                else if (string.Equals(name, "timeZoneId", StringComparison.Ordinal))
                {
                    if (sawTimeZone || disposition.FileName.HasValue)
                        return new(tempPath, audio, timeZoneId, conversationContext, new(StringComparer.Ordinal) { ["timeZoneId"] = ["timeZoneId may be supplied once as a text field."] });
                    sawTimeZone = true;
                    timeZoneId = await ReadBoundedTextFieldAsync(section.Body, MaxTimeZoneIdLength, cancellationToken);
                    if (timeZoneId is null)
                        return new(tempPath, audio, null, conversationContext, new(StringComparer.Ordinal) { ["timeZoneId"] = ["timeZoneId must not exceed 64 characters."] });
                    timeZoneId = timeZoneId.Trim();
                    if (string.IsNullOrWhiteSpace(timeZoneId)) timeZoneId = null;
                }
                else if (string.Equals(name, "conversationContext", StringComparison.Ordinal))
                {
                    if (disposition.FileName.HasValue || sawConversationContext)
                        return new(tempPath, audio, timeZoneId, conversationContext, new(StringComparer.Ordinal) { ["conversationContext"] = ["conversationContext may be supplied once as a JSON text field."] });
                    sawConversationContext = true;
                    var serializedContext = await ReadBoundedTextFieldAsync(section.Body, MaxConversationContextLength, cancellationToken);
                    if (serializedContext is null)
                        return new(tempPath, audio, timeZoneId, null, new(StringComparer.Ordinal) { ["conversationContext"] = ["conversationContext exceeds its size limit."] });
                    try { conversationContext = JsonSerializer.Deserialize<AssistantQueryConversationContext>(serializedContext, JsonOptions); }
                    catch (JsonException) { return new(tempPath, audio, timeZoneId, null, new(StringComparer.Ordinal) { ["conversationContext"] = ["conversationContext must be valid JSON using the documented schema."] }); }
                }
                else
                {
                    return InvalidVoice("Only audio, timeZoneId and conversationContext fields are supported.", tempPath, audio, timeZoneId, conversationContext);
                }
            }
        }
        catch (InvalidDataException)
        {
            return InvalidVoice("The multipart body is malformed or exceeds its size limit.", tempPath, audio, timeZoneId, conversationContext);
        }
        if (!sawAudio) return InvalidVoice("Exactly one audio file is required.", tempPath, audio, timeZoneId, conversationContext);
        return new(tempPath, audio, timeZoneId, conversationContext, null);
    }

    private static (string? TempPath, ValidatedAudio? Audio, string? TimeZoneId, AssistantQueryConversationContext? ConversationContext, Dictionary<string, string[]>? Errors) InvalidVoice(
        string message, string? tempPath = null, ValidatedAudio? audio = null, string? timeZoneId = null, AssistantQueryConversationContext? conversationContext = null) =>
        (tempPath, audio, timeZoneId, conversationContext, new(StringComparer.Ordinal) { ["audio"] = [message] });

    private static async Task<string?> ReadBoundedTextFieldAsync(Stream stream, int maxLength, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
        var buffer = new char[Math.Min(1_024, maxLength + 1)];
        var result = new StringBuilder(Math.Min(maxLength, buffer.Length));
        var total = 0;
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, maxLength + 1 - total)), cancellationToken);
            if (read == 0) return result.ToString();
            total += read;
            if (total > maxLength) return null;
            result.Append(buffer, 0, read);
        }
    }

    private static bool TryParseTextRequest(byte[] body, out AssistantQueryRequest? request,
        out Dictionary<string, string[]>? errors, out bool invalidJson)
    {
        request = null;
        errors = null;
        invalidJson = false;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object) { invalidJson = true; return false; }
            var fieldErrors = new Dictionary<string, string[]>(StringComparer.Ordinal);
            if (document.RootElement.TryGetProperty("queryText", out var text) && text.ValueKind != JsonValueKind.String)
                fieldErrors["queryText"] = ["queryText must be a string."];
            if (document.RootElement.TryGetProperty("timeZoneId", out var zone) && zone.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                fieldErrors["timeZoneId"] = ["timeZoneId must be a string."];
            if (document.RootElement.TryGetProperty("conversationContext", out var context) && context.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null))
                fieldErrors["conversationContext"] = ["conversationContext must be an object."];
            if (fieldErrors.Count > 0) { errors = fieldErrors; return false; }
            request = document.RootElement.Deserialize<AssistantQueryRequest>(JsonOptions);
            if (request is null) { invalidJson = true; return false; }
            var queryText = request.QueryText?.Trim();
            if (string.IsNullOrWhiteSpace(queryText)) fieldErrors["queryText"] = ["queryText is required."];
            else if (queryText.Length > MaxQueryTextLength) fieldErrors["queryText"] = ["queryText must not exceed 2000 characters."];
            if (request.TimeZoneId is { } timeZoneId && timeZoneId.Length is 0 or > MaxTimeZoneIdLength)
                fieldErrors["timeZoneId"] = ["timeZoneId must contain between 1 and 64 characters."];
            if (fieldErrors.Count > 0) { errors = fieldErrors; return false; }
            request = request with { QueryText = queryText, TimeZoneId = string.IsNullOrWhiteSpace(request.TimeZoneId) ? null : request.TimeZoneId };
            return true;
        }
        catch (JsonException) { invalidJson = true; return false; }
    }

    private static async Task<byte[]?> ReadBoundedBodyAsync(HttpContext context, int maxBytes, CancellationToken cancellationToken)
    {
        if (context.Request.ContentLength > maxBytes)
        {
            await Problem(context, 413, "Payload Too Large", "payload_too_large");
            return null;
        }
        await using var output = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await context.Request.Body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (output.Length + read > maxBytes)
            {
                await Problem(context, 413, "Payload Too Large", "payload_too_large");
                return null;
            }
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        return output.ToArray();
    }

    private static bool ValidateTimeZoneId(string? timeZoneId, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(timeZoneId)) return true;
        try { _ = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId); return true; }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            error = "timeZoneId must be a supported IANA time-zone identifier.";
            return false;
        }
    }
    private static async Task<AssistantQueryActor?> AuthorizeAsync(HttpContext context,
        AuthenticationService authentication, CancellationToken cancellationToken)
    {
        if (context.User.IsIntegrationPrincipal())
        {
            if (!context.User.TryGetIntegrationId(out _))
            {
                await ProblemDetailsResponse.WriteAsync(context, 403, "Forbidden", "forbidden");
                return null;
            }
            var permissions = new HashSet<string>(StringComparer.Ordinal);
            foreach (var permission in new[] { IntegrationPermissions.CommitmentsRead, IntegrationPermissions.ActivitiesRead, IntegrationPermissions.CustomersRead })
                if (context.User.HasIntegrationPermission(permission)) permissions.Add(permission);
            if (permissions.Count == 0)
            {
                await ProblemDetailsResponse.WriteAsync(context, 403, "Forbidden", "forbidden");
                return null;
            }
            return new AssistantQueryActor(null, true, permissions);
        }
        if (await authentication.GetActiveUserIdAsync(context.User, cancellationToken) is not { } userId)
        {
            await ProblemDetailsResponse.WriteAsync(context, 401, "Unauthorized", "unauthorized");
            return null;
        }
        return new AssistantQueryActor(userId, false, new HashSet<string>(StringComparer.Ordinal));
    }

    private static async Task<bool> TryConsumeRateLimitAsync(HttpContext context, AuthRateLimiter limiter, AssistantQueryActor actor, ILogger logger)
    {
        var identity = actor.IsIntegration ? "integration" : "user";
        if (actor.UserId is { } userId) identity = $"user:{userId:D}";
        else if (context.User.TryGetIntegrationId(out var integrationId)) identity = $"integration:{integrationId:D}";
        var decision = limiter.TryConsumeAssistantQuery(context.Connection.RemoteIpAddress?.ToString() ?? "unknown", identity);
        if (decision.Allowed) return true;
        context.Response.Headers.RetryAfter = decision.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        logger.LogWarning("Assistant request rejected by rate limit. CorrelationId={CorrelationId} Phase=rate_limit HttpStatus=429 ProblemCode=rate_limited", context.TraceIdentifier);
        await ProblemDetailsResponse.WriteAsync(context, 429, "Too Many Requests", "rate_limited");
        return false;
    }

    private static async Task<bool> ValidateCsrfAsync(HttpContext context, IAntiforgery antiforgery, ILogger logger)
    {
        try { await antiforgery.ValidateRequestAsync(context); return true; }
        catch (AntiforgeryValidationException)
        {
            logger.LogWarning("Assistant request rejected by antiforgery validation. CorrelationId={CorrelationId} Phase=csrf_validation HttpStatus=403 ProblemCode=csrf_validation_failed", context.TraceIdentifier);
            await ProblemDetailsResponse.WriteAsync(context, 403, "CSRF Validation Failed", "csrf_validation_failed");
            return false;
        }
    }

    private static async Task<IResult> Validation(HttpContext context, Dictionary<string, string[]> errors, string? transcribedQueryText = null)
    {
        await ProblemDetailsResponse.WriteValidationAsync(context, errors, transcribedQueryText);
        return Results.Empty;
    }

    private static async Task<IResult> Problem(HttpContext context, int status, string title, string code, string? transcribedQueryText = null)
    {
        await ProblemDetailsResponse.WriteAsync(context, status, title, code, transcribedQueryText);
        return Results.Empty;
    }

    private static void LogAssistantFailure(ILogger logger, HttpContext context, string phase, int status,
        string problemCode, long startedAt, string? failureCode = null, Exception? exception = null) =>
        logger.LogWarning("Assistant request failed. CorrelationId={CorrelationId} Phase={Phase} HttpStatus={HttpStatus} ProblemCode={ProblemCode} FailureCode={FailureCode} ExceptionType={ExceptionType} DurationMs={DurationMs}",
            context.TraceIdentifier, phase, status, problemCode, failureCode, exception?.GetType().Name, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);

    private static void SetNoStore(HttpContext context) => context.Response.Headers.CacheControl = "no-store";

    private static AssistantQueryResponse ToResponse(AssistantQueryAnswer answer) => new(
        Enum.Parse<AssistantQueryResponseStatus>(answer.Status),
        Enum.Parse<AssistantQueryResponseIntent>(answer.Intent),
        answer.Scope,
        answer.AnswerText,
        answer.AsOfUtc,
        answer.Items.Select(item => new AssistantQueryItemResponse(Enum.Parse<AssistantQueryRecordType>(item.RecordType),
            item.RecordId, item.Title, item.Detail, item.DueDate, item.StartsAtUtc, item.Status, item.Href, item.CustomerId)).ToArray(),
        answer.Total, answer.HasMore,
        answer.ClarificationCode is null ? null : Enum.Parse<AssistantQueryClarificationCode>(answer.ClarificationCode),
        answer.TranscribedQueryText, answer.ConversationContext, answer.AppliedPeriod);
}

public sealed record AssistantQueryRequest([property: Required, StringLength(2_000, MinimumLength = 1)] string? QueryText, [property: StringLength(64, MinimumLength = 1)] string? TimeZoneId, AssistantQueryConversationContext? ConversationContext);
public sealed record AssistantQueryVoiceRequest([property: Required] Microsoft.AspNetCore.Http.IFormFile Audio, [property: StringLength(64, MinimumLength = 1)] string? TimeZoneId, AssistantQueryConversationContext? ConversationContext);
public enum AssistantQueryResponseStatus { ANSWER, CLARIFICATION, PROPOSAL_REQUIRED }
public enum AssistantQueryResponseIntent { CAPABILITY_DISCOVERY, PENDING_COMMITMENTS, RECENT_VISITS, RECENT_CALLS, RECENT_ACTIVITIES, UPCOMING_ACTIVITIES, CUSTOMER_LAST_VISIT, CUSTOMER_LAST_CALL, CUSTOMER_ACTIVITY_GAPS, RECORD_INSTRUCTION, UNSUPPORTED }
public enum AssistantQueryRecordType { COMMITMENT, ACTIVITY, CUSTOMER }
public enum AssistantQueryClarificationCode { AMBIGUOUS_INTENT, AMBIGUOUS_CUSTOMER, TEMPORAL_REFERENCE_UNRESOLVED, UNSUPPORTED_INTENT, RECORD_REVIEW_REQUIRED, INVALID_INTENT_RESPONSE }
public sealed record AssistantQueryResponse(AssistantQueryResponseStatus Status, AssistantQueryResponseIntent Intent,
    AssistantQueryScope? Scope, [property: Required, StringLength(1_000, MinimumLength = 1)] string AnswerText, DateTime AsOfUtc, IReadOnlyList<AssistantQueryItemResponse> Items,
    int Total, bool HasMore, AssistantQueryClarificationCode? ClarificationCode, [property: StringLength(2_000)] string? TranscribedQueryText, AssistantQueryConversationContext? ConversationContext,
    AssistantQueryAppliedPeriod? AppliedPeriod);
public sealed record AssistantQueryItemResponse(AssistantQueryRecordType RecordType, Guid RecordId, [property: Required, StringLength(AssistantQueryLimits.MaximumItemTitleLength, MinimumLength = 1)] string Title,
    [property: StringLength(500)] string? Detail, DateOnly? DueDate, DateTime? StartsAtUtc, [property: StringLength(32)] string? Status, [property: Required, StringLength(200, MinimumLength = 1)] string Href, Guid? CustomerId);
