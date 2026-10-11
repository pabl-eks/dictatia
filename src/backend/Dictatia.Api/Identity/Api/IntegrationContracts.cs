using System.ComponentModel.DataAnnotations;

namespace Dictatia.Api.Identity.Api;

public sealed record CreateIntegrationRequest(
    [property: Required, RegularExpression("^[a-z0-9][a-z0-9._-]*$"), MaxLength(100)] string Identifier,
    [property: Required, MinLength(1), MaxLength(120)] string Name,
    [property: Required, MinLength(1), MaxLength(120)] string CredentialName,
    [property: Required, MinLength(1), MaxLength(8)] string[] Permissions,
    [property: Range(1, 1825)] int? ExpiresInDays);

public sealed record CreateIntegrationCredentialRequest(
    [property: Required, MinLength(1), MaxLength(120)] string CredentialName,
    [property: Required, MinLength(1), MaxLength(8)] string[] Permissions,
    [property: Range(1, 1825)] int? ExpiresInDays);

public sealed record IntegrationSummary(
    Guid Id,
    string Identifier,
    string Name,
    string Status,
    DateTime CreatedAtUtc,
    DateTime? DeactivatedAtUtc);

public sealed record IntegrationCredentialMetadata(
    Guid Id,
    Guid IntegrationId,
    string KeyId,
    string Name,
    IReadOnlyCollection<string> Permissions,
    string Status,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    DateTime? RevokedAtUtc);

public sealed record IntegrationCredentialSecretResponse(
    IntegrationSummary Integration,
    IntegrationCredentialMetadata Credential,
    string? Secret,
    bool Replayed);

public sealed record IntegrationListResponse(
    IReadOnlyCollection<IntegrationSummary> Items,
    int Page,
    int PageSize,
    int TotalCount);

public sealed record IntegrationCredentialListResponse(
    IReadOnlyCollection<IntegrationCredentialMetadata> Items,
    int Page,
    int PageSize,
    int TotalCount);

public sealed record IntegrationSelfResponse(
    Guid IntegrationId,
    string IntegrationIdentifier,
    string IntegrationName,
    string IntegrationStatus,
    Guid CredentialId,
    string CredentialStatus,
    IReadOnlyCollection<string> Permissions,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc);
