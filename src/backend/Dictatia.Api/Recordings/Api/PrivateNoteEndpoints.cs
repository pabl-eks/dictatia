using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dictatia.Api.Customers.Api;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Infrastructure.Security;
using Dictatia.Api.Infrastructure;
using Dictatia.Api.Recordings.Application;
using Dictatia.Api.Recordings.Domain;
using Microsoft.AspNetCore.Antiforgery;

namespace Dictatia.Api.Recordings.Api;

public static class PrivateNoteEndpoints
{
    private const long LegacyMaxBodyBytes = PrivateNoteAudioStorage.MaxBytes + 65_536;
    private const long MultipartMaxBodyBytes = PrivateNoteAudioStorage.MaxAggregateBytes + 1_048_576;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static IEndpointRouteBuilder MapPrivateNoteEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var notes = endpoints.MapGroup("/api/v1/private-notes").RequireAuthorization().WithTags("PrivateNotes");
        notes.MapGet("", List).WithName("listPrivateNotes")
            .Produces<PrivateNoteListResponse>().ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        notes.MapPost("", Create).WithName("createPrivateNote")
            .Accepts<PrivateNoteCreateRequest>("multipart/form-data")
            .Produces<PrivateNote>(StatusCodes.Status201Created).Produces<PrivateNote>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge).ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status429TooManyRequests);
        notes.MapGet("/{noteId:guid}", Get).WithName("getPrivateNote")
            .Produces<PrivateNote>().ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        notes.MapPatch("/{noteId:guid}", Patch).WithName("updatePrivateNote")
            .Accepts<PrivateNoteMultipartSaveRequest>("application/merge-patch+json", "multipart/form-data").Produces<PrivateNote>()
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge).ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        notes.MapDelete("/{noteId:guid}", Delete).WithName("deletePrivateNote")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired).ProducesProblem(StatusCodes.Status429TooManyRequests);
        notes.MapPost("/{noteId:guid}/audio", UploadAudio).WithName("uploadPrivateNoteAudio")
            .Accepts<PrivateNoteAudioUploadRequest>("multipart/form-data").Produces<PrivateNote>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge).ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable).ProducesProblem(StatusCodes.Status429TooManyRequests);
        notes.MapGet("/{noteId:guid}/audio", DownloadAudio).WithName("downloadPrivateNoteAudio")
            .Produces<byte[]>(StatusCodes.Status200OK, "audio/mpeg", "audio/wav", "audio/mp4", "audio/webm")
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable).ProducesProblem(StatusCodes.Status429TooManyRequests);
        notes.MapGet("/{noteId:guid}/audio-clips/{clipId:guid}/audio", DownloadAudioClip).WithName("downloadPrivateNoteAudioClip")
            .Produces<byte[]>(StatusCodes.Status200OK, "audio/mpeg", "audio/wav", "audio/mp4", "audio/webm")
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable).ProducesProblem(StatusCodes.Status429TooManyRequests);
        notes.MapDelete("/{noteId:guid}/audio", DeleteAudio).WithName("deletePrivateNoteAudio")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable).ProducesProblem(StatusCodes.Status429TooManyRequests);
        return endpoints;
    }

    private static async Task<IResult> List(HttpContext context, AuthenticationService authentication,
        PrivateNoteService service, CancellationToken cancellationToken)
    {
        var owner = await AuthorizeAsync(context, authentication, false, cancellationToken);
        if (owner is null) return Results.Empty;
        if (!TryParseListQuery(context, out var query, out var errors)) return await Validation(context, errors);
        var result = await service.ListAsync(owner.Value, query, cancellationToken);
        return Results.Ok(new PrivateNoteListResponse(result.Items.Select(ToResponse).ToArray(), result.Page, result.PageSize, result.Total));
    }

    private static async Task<IResult> Create(HttpContext context, IAntiforgery antiforgery,
        AuthenticationService authentication, PrivateNoteService service, CancellationToken cancellationToken)
    {
        var owner = await AuthorizeAsync(context, authentication, true, cancellationToken);
        if (owner is null) return Results.Empty;
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        var key = context.Request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(key) || key.Length is < 16 or > 128)
            return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        if (!(context.Request.ContentType?.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase) ?? false))
            return await Problem(context, StatusCodes.Status415UnsupportedMediaType, "Unsupported Media Type", "unsupported_media_type");

        IFormCollection form;
        try
        {
            if (context.Request.ContentLength > MultipartMaxBodyBytes)
                return await Problem(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", "payload_too_large");
            form = await context.Request.ReadFormAsync(cancellationToken);
        }
        catch (InvalidDataException)
        {
            return await Problem(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", "payload_too_large");
        }
        var text = form["text"].FirstOrDefault();
        Guid? customerId = null;
        var customerText = form["customerId"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(customerText) && (!Guid.TryParse(customerText, out var parsedCustomerId)))
            return await Validation(context, new Dictionary<string, string[]>(StringComparer.Ordinal) { ["customerId"] = ["CustomerId must be a valid UUID."] });
        else if (Guid.TryParse(customerText, out parsedCustomerId)) customerId = parsedCustomerId;
        if (form.Keys.Any(keyName => keyName is not ("text" or "customerId" or "recordedAtUtc" or "fileLastModifiedAtUtc")))
            return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        if (form.Files.Any(file => !string.Equals(file.Name, "audio", StringComparison.Ordinal)))
            return await Validation(context, new Dictionary<string, string[]>(StringComparer.Ordinal) { ["audio"] = ["Only audio fields are allowed."] });
        var (uploads, recordedAtErrors) = ParseUploads(form.Files, form["recordedAtUtc"], form["fileLastModifiedAtUtc"]);
        if (recordedAtErrors.Count > 0) return await Validation(context, recordedAtErrors);
        var fingerprintDocument = JsonSerializer.SerializeToDocument(new
        {
            customerId,
            text,
            recordedAtUtc = uploads.Select(upload => upload.RecordedAtUtc).ToArray(),
            fileLastModifiedAtUtc = uploads.Select(upload => upload.ImportedFileModifiedAtUtc).ToArray()
        }, JsonOptions);
        try
        {
            var result = await service.CreateAsync(owner.Value, text, customerId, key, CanonicalJson.Fingerprint(fingerprintDocument), uploads, cancellationToken);
            if (result.Errors.Count > 0) return await Validation(context, result.Errors);
            if (result.ConflictCode is not null) return await HandleConflict(context, result.ConflictCode);
            var note = result.Note!;
            context.Response.Headers.ETag = ETagUtility.Format(note.ConcurrencyToken);
            context.Response.Headers.Location = $"/api/v1/private-notes/{note.Id:D}";
            return result.Replayed ? Results.Ok(ToResponse(note)) : Results.Created(context.Response.Headers.Location.ToString(), ToResponse(note));
        }
        finally { foreach (var upload in uploads) upload.Content.Dispose(); }
    }

    private static async Task<IResult> Get(Guid noteId, HttpContext context, AuthenticationService authentication,
        PrivateNoteService service, CancellationToken cancellationToken)
    {
        var owner = await AuthorizeAsync(context, authentication, false, cancellationToken);
        if (owner is null) return Results.Empty;
        var note = await service.GetAsync(owner.Value, noteId, cancellationToken);
        if (note is null) return await Problem(context, StatusCodes.Status404NotFound, "Not Found", "not_found");
        context.Response.Headers.ETag = ETagUtility.Format(note.ConcurrencyToken);
        return Results.Ok(ToResponse(note));
    }

    private static async Task<IResult> Patch(Guid noteId, HttpContext context, IAntiforgery antiforgery,
        AuthenticationService authentication, PrivateNoteService service, CancellationToken cancellationToken)
    {
        var owner = await AuthorizeAsync(context, authentication, true, cancellationToken);
        if (owner is null) return Results.Empty;
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        if (context.Request.ContentType?.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase) ?? false)
            return await PatchMultipart(noteId, context, authentication, service, cancellationToken);
        if (!(context.Request.ContentType?.StartsWith("application/merge-patch+json", StringComparison.OrdinalIgnoreCase) ?? false))
            return await Problem(context, StatusCodes.Status415UnsupportedMediaType, "Unsupported Media Type", "unsupported_media_type");
        var body = await ReadBodyAsync(context, cancellationToken);
        if (body is null) return Results.Empty;
        JsonNode? node;
        try { node = JsonNode.Parse(body); }
        catch (JsonException) { return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json"); }
        if (node is not JsonObject patch) return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        var result = await service.UpdateAsync(owner.Value, noteId, patch, context.Request.Headers.IfMatch.ToString(), cancellationToken);
        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        if (result.ConflictCode is not null) return await HandleMutationConflict(context, result.ConflictCode);
        context.Response.Headers.ETag = ETagUtility.Format(result.Note!.ConcurrencyToken);
        return Results.Ok(ToResponse(result.Note));
    }

    private static async Task<IResult> PatchMultipart(Guid noteId, HttpContext context, AuthenticationService authentication, PrivateNoteService service, CancellationToken cancellationToken)
    {
        var key = context.Request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(key) || key.Length is < 16 or > 128)
            return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        if (string.IsNullOrWhiteSpace(context.Request.Headers.IfMatch))
            return await Problem(context, StatusCodes.Status428PreconditionRequired, "Precondition Required", "precondition_required");
        IFormCollection form;
        try
        {
            if (context.Request.ContentLength > MultipartMaxBodyBytes) return await Problem(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", "payload_too_large");
            form = await context.Request.ReadFormAsync(cancellationToken);
        }
        catch (InvalidDataException) { return await Problem(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", "payload_too_large"); }
        if (form.Keys.Any(name => name != "operations") || form.Files.Any(file => !string.Equals(file.Name, "audio", StringComparison.Ordinal)) || form["operations"].Count != 1)
            return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        JsonNode? node;
        var operationsJson = form["operations"].SingleOrDefault();
        if (string.IsNullOrWhiteSpace(operationsJson)) return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        try { node = JsonNode.Parse(operationsJson); }
        catch (JsonException) { return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json"); }
        if (node is not JsonObject operations) return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        var fingerprintDocument = JsonDocument.Parse(operations.ToJsonString(JsonOptions));
        var uploads = form.Files.Select(file => new PrivateNoteAudioUpload(file.OpenReadStream(), file.ContentType, file.FileName)).ToArray();
        try
        {
            var owner = await AuthorizeAsync(context, authentication, true, cancellationToken);
            if (owner is null) return Results.Empty;
            var result = await service.SaveMultipartAsync(owner.Value, noteId, operations, uploads, context.Request.Headers.IfMatch.ToString(), key, CanonicalJson.Fingerprint(fingerprintDocument), cancellationToken);
            if (result.Errors.Count > 0) return await Validation(context, result.Errors);
            if (result.ConflictCode is not null) return await HandleMutationConflict(context, result.ConflictCode);
            context.Response.Headers.ETag = ETagUtility.Format(result.Note!.ConcurrencyToken);
            return Results.Ok(ToResponse(result.Note));
        }
        finally { foreach (var upload in uploads) upload.Content.Dispose(); }
    }

    private static async Task<IResult> Delete(Guid noteId, HttpContext context, IAntiforgery antiforgery,
        AuthenticationService authentication, PrivateNoteService service, CancellationToken cancellationToken)
    {
        var owner = await AuthorizeAsync(context, authentication, true, cancellationToken);
        if (owner is null) return Results.Empty;
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        var result = await service.DeleteAsync(owner.Value, noteId, context.Request.Headers.IfMatch.ToString(), cancellationToken);
        if (result.ConflictCode is not null) return await HandleMutationConflict(context, result.ConflictCode);
        return Results.NoContent();
    }

    private static async Task<IResult> UploadAudio(Guid noteId, HttpContext context, IAntiforgery antiforgery,
        AuthenticationService authentication, PrivateNoteService service, CancellationToken cancellationToken)
    {
        var owner = await AuthorizeAsync(context, authentication, true, cancellationToken);
        if (owner is null) return Results.Empty;
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        var key = context.Request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(key) || key.Length is < 16 or > 128) return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        if (string.IsNullOrWhiteSpace(context.Request.Headers.IfMatch)) return await Problem(context, StatusCodes.Status428PreconditionRequired, "Precondition Required", "precondition_required");
        if (!(context.Request.ContentType?.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase) ?? false)) return await Problem(context, StatusCodes.Status415UnsupportedMediaType, "Unsupported Media Type", "unsupported_media_type");
        IFormCollection form;
        try { if (context.Request.ContentLength > LegacyMaxBodyBytes) return await Problem(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", "payload_too_large"); form = await context.Request.ReadFormAsync(cancellationToken); }
        catch (InvalidDataException) { return await Problem(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", "payload_too_large"); }
        if (form.Keys.Any(keyName => keyName is not ("audio" or "recordedAtUtc" or "fileLastModifiedAtUtc")) || form.Files.Count != 1 || !string.Equals(form.Files[0].Name, "audio", StringComparison.Ordinal)) return await Validation(context, new() { ["audio"] = ["Exactly one audio field is required."] });
        var (uploads, captureErrors) = ParseUploads(form.Files, form["recordedAtUtc"], form["fileLastModifiedAtUtc"]);
        if (captureErrors.Count > 0) return await Validation(context, captureErrors);
        using var stream = uploads[0].Content;
        var recordedAtFingerprint = uploads[0].RecordedAtUtc?.ToString("O", System.Globalization.CultureInfo.InvariantCulture) ?? "none";
        var fileTimestampFingerprint = uploads[0].ImportedFileModifiedAtUtc?.ToString("O", System.Globalization.CultureInfo.InvariantCulture) ?? "none";
        var result = await service.AttachAudioAsync(owner.Value, noteId, context.Request.Headers.IfMatch.ToString(), key,
            $"{noteId:D}|{recordedAtFingerprint}|{fileTimestampFingerprint}", new PrivateNoteAudioUpload(stream, uploads[0].DeclaredContentType, uploads[0].FileName, uploads[0].RecordedAtUtc, uploads[0].ImportedFileModifiedAtUtc), cancellationToken);
        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        if (result.ConflictCode is not null) return await HandleMutationConflict(context, result.ConflictCode);
        context.Response.Headers.ETag = ETagUtility.Format(result.Note!.ConcurrencyToken);
        return Results.Ok(ToResponse(result.Note));
    }

    private static async Task<IResult> DownloadAudio(Guid noteId, string? format, HttpContext context, AuthenticationService authentication, PrivateNoteService service, CancellationToken cancellationToken)
    {
        var owner = await AuthorizeAsync(context, authentication, false, cancellationToken);
        if (owner is null) return Results.Empty;
        var requestedFormat = string.IsNullOrWhiteSpace(format) ? "original" : format.Trim().ToLowerInvariant();
        if (requestedFormat is not ("original" or "mp3"))
            return await Validation(context, new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["format"] = ["format must be original or mp3."]
            });
        var result = await service.OpenAudioAsync(owner.Value, noteId, requestedFormat, cancellationToken);
        if (result.ConflictCode is not null) return await HandleConflict(context, result.ConflictCode);
        var contentType = requestedFormat == "mp3" ? "audio/mpeg" : result.Note!.AudioClips.Single().ContentType;
        var extension = contentType switch
        {
            "audio/mpeg" => ".mp3",
            "audio/wav" => ".wav",
            "audio/mp4" => ".m4a",
            "audio/webm" => ".webm",
            _ => ".audio"
        };
        var fileName = $"private-note-{noteId:D}{extension}";
        context.Response.Headers.ContentDisposition = $"inline; filename=\"{fileName}\"";
        return Results.Stream(result.Stream!, contentType, enableRangeProcessing: true);
    }

    private static async Task<IResult> DownloadAudioClip(Guid noteId, Guid clipId, string? format, HttpContext context, AuthenticationService authentication, PrivateNoteService service, CancellationToken cancellationToken)
    {
        var owner = await AuthorizeAsync(context, authentication, false, cancellationToken);
        if (owner is null) return Results.Empty;
        var requestedFormat = string.IsNullOrWhiteSpace(format) ? "original" : format.Trim().ToLowerInvariant();
        if (requestedFormat is not ("original" or "mp3"))
            return await Validation(context, new Dictionary<string, string[]>(StringComparer.Ordinal) { ["format"] = ["format must be original or mp3."] });
        var result = await service.OpenAudioClipAsync(owner.Value, noteId, clipId, requestedFormat, cancellationToken);
        if (result.ConflictCode is not null) return await HandleConflict(context, result.ConflictCode);
        var contentType = requestedFormat == "mp3" ? "audio/mpeg" : result.Clip!.ContentType;
        var extension = contentType switch
        {
            "audio/mpeg" => ".mp3",
            "audio/wav" => ".wav",
            "audio/mp4" => ".m4a",
            "audio/webm" => ".webm",
            _ => ".audio"
        };
        var fileName = SafeDownloadFileName(result.Clip!.OriginalFileName, extension, noteId, clipId);
        context.Response.Headers.ContentDisposition = $"inline; filename=\"{fileName}\"";
        return Results.Stream(result.Stream!, contentType, enableRangeProcessing: true);
    }

    private static async Task<IResult> DeleteAudio(Guid noteId, HttpContext context, IAntiforgery antiforgery,
        AuthenticationService authentication, PrivateNoteService service, CancellationToken cancellationToken)
    {
        var owner = await AuthorizeAsync(context, authentication, true, cancellationToken);
        if (owner is null) return Results.Empty;
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        var result = await service.DeleteAudioAsync(owner.Value, noteId, context.Request.Headers.IfMatch.ToString(), cancellationToken);
        if (result.ConflictCode is not null) return await HandleMutationConflict(context, result.ConflictCode);
        context.Response.Headers.ETag = ETagUtility.Format(result.Note!.ConcurrencyToken);
        return Results.NoContent();
    }

    private static async Task<Guid?> AuthorizeAsync(HttpContext context, AuthenticationService authentication, bool write, CancellationToken cancellationToken)
    {
        // App-only integration credentials intentionally fail closed: the
        // existing Bearer handler has no verifiable end-user identity.
        if (context.User.IsIntegrationPrincipal())
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden");
            return null;
        }
        var identity = await authentication.GetActiveIdentityAsync(context.User, cancellationToken);
        if (identity is null)
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized");
            return null;
        }
        return identity.User.Id;
    }

    private static bool TryParseListQuery(HttpContext context, out PrivateNoteListQuery query, out Dictionary<string, string[]> errors)
    {
        errors = new(StringComparer.Ordinal);
        var page = ParsePositive(context.Request.Query["page"].ToString(), 1, 10_000, errors, "page");
        var pageSize = ParsePositive(context.Request.Query["pageSize"].ToString(), 25, 100, errors, "pageSize");
        var q = context.Request.Query["q"].ToString();
        if (q.Length > 100) errors["q"] = ["q must not exceed 100 characters."];
        Guid? customerId = null;
        var customerText = context.Request.Query["customerId"].ToString();
        if (!string.IsNullOrWhiteSpace(customerText) && !Guid.TryParse(customerText, out var parsedCustomerId)) errors["customerId"] = ["customerId must be a valid UUID."];
        else if (Guid.TryParse(customerText, out parsedCustomerId)) customerId = parsedCustomerId;
        query = new PrivateNoteListQuery(string.IsNullOrWhiteSpace(q) ? null : q, customerId, page, pageSize);
        return errors.Count == 0;
    }

    private static int ParsePositive(string value, int fallback, int max, Dictionary<string, string[]> errors, string name)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        if (int.TryParse(value, out var parsed) && parsed >= 1 && parsed <= max) return parsed;
        errors[name] = [$"{name} must be between 1 and {max}."];
        return fallback;
    }

    private static async Task<byte[]?> ReadBodyAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (context.Request.ContentLength > LegacyMaxBodyBytes)
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", "payload_too_large");
            return null;
        }
        await using var stream = new MemoryStream();
        var buffer = new byte[8192];
        var total = 0;
        int read;
        while ((read = await context.Request.Body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;
            if (total > LegacyMaxBodyBytes)
            {
                await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", "payload_too_large");
                return null;
            }
            await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        return stream.ToArray();
    }

    private static async Task<bool> ValidateCsrfAsync(HttpContext context, IAntiforgery antiforgery)
    {
        try { await antiforgery.ValidateRequestAsync(context); return true; }
        catch (AntiforgeryValidationException)
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "CSRF Validation Failed", "csrf_validation_failed");
            return false;
        }
    }

    private static async Task<IResult> Validation(HttpContext context, Dictionary<string, string[]> errors)
    {
        await ProblemDetailsResponse.WriteValidationAsync(context, errors);
        return Results.Empty;
    }

    private static Task<IResult> Problem(HttpContext context, int status, string title, string code) => WriteProblem(context, status, title, code);

    private static async Task<IResult> WriteProblem(HttpContext context, int status, string title, string code)
    {
        await ProblemDetailsResponse.WriteAsync(context, status, title, code);
        return Results.Empty;
    }

    private static Task<IResult> HandleConflict(HttpContext context, string code) => code switch
    {
        "not_found" => Problem(context, StatusCodes.Status404NotFound, "Not Found", code),
        "payload_too_large" => Problem(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", code),
        "unsupported_media_type" => Problem(context, StatusCodes.Status415UnsupportedMediaType, "Unsupported Media Type", code),
        "private_note_audio_conversion_failed" or "private_note_audio_conversion_unavailable" or "private_note_audio_conversion_timeout" => Problem(context, StatusCodes.Status503ServiceUnavailable, "Audio Conversion Unavailable", code),
        "audio_duration_exceeded" or "audio_duration_unknown" or "invalid_audio" or "private_note_clip_limit_exceeded" or "private_note_audio_aggregate_limit_exceeded" => Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", code),
        "private_note_storage_failure" => Problem(context, StatusCodes.Status503ServiceUnavailable, "Storage Failure", code),
        _ => Problem(context, StatusCodes.Status409Conflict, "Private Note Conflict", code)
    };

    private static Task<IResult> HandleMutationConflict(HttpContext context, string code) => code switch
    {
        "not_found" => Problem(context, StatusCodes.Status404NotFound, "Not Found", code),
        "precondition_required" => Problem(context, StatusCodes.Status428PreconditionRequired, "Precondition Required", code),
        "precondition_failed" => Problem(context, StatusCodes.Status412PreconditionFailed, "Precondition Failed", code),
        "payload_too_large" => Problem(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", code),
        "unsupported_media_type" => Problem(context, StatusCodes.Status415UnsupportedMediaType, "Unsupported Media Type", code),
        "audio_duration_exceeded" or "audio_duration_unknown" or "invalid_audio" or "private_note_clip_limit_exceeded" or "private_note_audio_aggregate_limit_exceeded" => Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", code),
        "private_note_empty" => Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", code),
        "private_note_storage_failure" => Problem(context, StatusCodes.Status503ServiceUnavailable, "Storage Failure", code),
        _ => Problem(context, StatusCodes.Status409Conflict, "Private Note Conflict", code)
    };

    private static PrivateNote ToResponse(Dictatia.Api.Recordings.Domain.PrivateNote note) =>
        new(note.Id, note.CustomerId, note.Text,
            note.AudioClips.Count == 1
                ? new PrivateNoteAudio(note.AudioClips.Single().ContentType, note.AudioClips.Single().ByteLength,
                    note.AudioClips.Single().DurationSeconds, note.AudioClips.Single().RecordedAtUtc)
                : null,
            note.AudioClips
                .OrderBy(item => item.CreatedAtUtc)
                .ThenBy(item => item.Id)
                .Select(item => new PrivateNoteAudioClip(item.Id, item.OriginalFileName, item.ContentType,
                    item.ByteLength, item.DurationSeconds, item.CreatedAtUtc, item.RecordedAtUtc, item.ImportedFileModifiedAtUtc))
                .ToArray(),
            note.CreatedAtUtc, note.UpdatedAtUtc);

    private static (PrivateNoteAudioUpload[] Uploads, Dictionary<string, string[]> Errors) ParseUploads(
        IFormFileCollection files,
        Microsoft.Extensions.Primitives.StringValues recordedAtValues,
        Microsoft.Extensions.Primitives.StringValues fileLastModifiedValues)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (recordedAtValues.Count != 0 && recordedAtValues.Count != files.Count)
        {
            errors["recordedAtUtc"] = ["Provide one capture timestamp for each audio part or omit the field."];
            return ([], errors);
        }
        if (fileLastModifiedValues.Count != 0 && fileLastModifiedValues.Count != files.Count)
        {
            errors["fileLastModifiedAtUtc"] = ["Provide one file timestamp for each audio part or omit the field."];
            return ([], errors);
        }

        var timestamps = new DateTimeOffset?[files.Count];
        var fileTimestamps = new DateTimeOffset?[files.Count];
        for (var index = 0; index < files.Count; index++)
        {
            if (recordedAtValues.Count > 0 && !string.IsNullOrWhiteSpace(recordedAtValues[index]))
            {
                var value = recordedAtValues[index]!;
                var offsetIndex = value.Length - 6;
                var hasExplicitOffset = value.EndsWith('Z') || value.EndsWith('z') ||
                    (offsetIndex >= 0 && (value[offsetIndex] == '+' || value[offsetIndex] == '-') && value[offsetIndex + 3] == ':');
                if (!hasExplicitOffset || !DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var parsed))
                {
                    errors["recordedAtUtc"] = ["Capture timestamps must be ISO 8601 values with an explicit UTC offset."];
                    return ([], errors);
                }
                timestamps[index] = parsed.ToUniversalTime();
            }
            if (fileLastModifiedValues.Count > 0 && TryParseExplicitOffsetDateTime(fileLastModifiedValues[index], out var importedTimestamp) &&
                importedTimestamp > DateTimeOffset.UnixEpoch && importedTimestamp <= DateTimeOffset.UtcNow.AddDays(1))
                fileTimestamps[index] = importedTimestamp.ToUniversalTime();
        }

        var uploads = new PrivateNoteAudioUpload[files.Count];
        for (var index = 0; index < files.Count; index++)
        {
            var file = files[index];
            uploads[index] = new PrivateNoteAudioUpload(file.OpenReadStream(), file.ContentType, file.FileName, timestamps[index], fileTimestamps[index]);
        }

        return (uploads, errors);
    }

    private static bool TryParseExplicitOffsetDateTime(string? text, out DateTimeOffset value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var offsetIndex = text.Length - 6;
        var hasExplicitOffset = text.EndsWith('Z') || text.EndsWith('z') ||
            (offsetIndex >= 0 && (text[offsetIndex] == '+' || text[offsetIndex] == '-') && text[offsetIndex + 3] == ':');
        return hasExplicitOffset && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out value);
    }

    private static string SafeDownloadFileName(string original, string extension, Guid noteId, Guid clipId)
    {
        var candidate = Path.GetFileName(original).Replace('"', '_');
        candidate = string.Concat(candidate.Where(character => !char.IsControl(character)));
        if (string.IsNullOrWhiteSpace(candidate) || candidate is "." or "..") candidate = $"private-note-{noteId:D}-clip-{clipId:D}";
        return Path.ChangeExtension(candidate, extension);
    }
}
