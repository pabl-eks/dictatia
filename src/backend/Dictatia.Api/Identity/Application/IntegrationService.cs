using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Identity.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Identity.Application;

/// <summary>
/// Application use cases for the Identity-owned technical integration model.
/// Secrets cross this boundary only in the creation result and are never
/// loaded from persistence after the transaction has committed.
/// </summary>
public sealed class IntegrationService(
    DictatiaDbContext db,
    IIntegrationCredentialSecretService secretService)
{
    public async Task<IntegrationCreationResult> CreateAsync(
        Guid adminUserId,
        string identifier,
        string name,
        string credentialName,
        IReadOnlyCollection<string> permissions,
        int? expiresInDays,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var normalizedIdentifier = identifier.Trim().ToLowerInvariant();
        var normalizedName = name.Trim();
        var normalizedCredentialName = credentialName.Trim();
        var normalizedPermissions = NormalizePermissions(permissions);
        var lifetimeDays = expiresInDays ?? IntegrationCredential.DefaultLifetimeDays;
        if (lifetimeDays is < IntegrationCredential.MinimumLifetimeDays or > IntegrationCredential.MaximumLifetimeDays)
        {
            return IntegrationCreationResult.Validation;
        }

        var fingerprint = Fingerprint(
            "integration.create",
            normalizedIdentifier,
            normalizedName,
            normalizedCredentialName,
            lifetimeDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
            string.Join(',', normalizedPermissions));

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync($"integration-create:{adminUserId:D}:{idempotencyKey}", cancellationToken);

        var existing = await db.Integrations.SingleOrDefaultAsync(
            integration => integration.CreatedByUserId == adminUserId &&
                           integration.CreationIdempotencyKey == idempotencyKey,
            cancellationToken);
        if (existing is not null)
        {
            var existingCredential = await db.IntegrationCredentials.SingleOrDefaultAsync(
                credential => credential.IntegrationId == existing.Id &&
                              credential.CreatedByUserId == adminUserId &&
                              credential.CreationOperation == IntegrationCredential.IntegrationCreationOperation &&
                              credential.CreationIdempotencyKey == idempotencyKey,
                cancellationToken);
            if (existingCredential is null)
            {
                return IntegrationCreationResult.Conflict;
            }

            return existing.CreationRequestFingerprint == fingerprint
                ? IntegrationCreationResult.Created(existing, existingCredential, secret: null, replayed: true)
                : IntegrationCreationResult.Conflict;
        }

        if (await db.Integrations.AnyAsync(integration => integration.Identifier == normalizedIdentifier, cancellationToken))
        {
            return IntegrationCreationResult.Conflict;
        }

        var generated = secretService.Generate();
        var nowUtc = DateTime.UtcNow;
        var integration = new Integration(
            normalizedIdentifier,
            normalizedName,
            adminUserId,
            nowUtc,
            idempotencyKey,
            fingerprint);
        var credential = new IntegrationCredential(
            integration.Id,
            normalizedCredentialName,
            generated.KeyId,
            generated.SecretHash,
            normalizedPermissions,
            nowUtc,
            lifetimeDays,
            adminUserId,
            idempotencyKey,
            Fingerprint(
                "credential.create",
                integration.Id.ToString("D"),
                normalizedCredentialName,
                lifetimeDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
                string.Join(',', normalizedPermissions)),
                creationOperation: IntegrationCredential.IntegrationCreationOperation);

        db.Integrations.Add(integration);
        db.IntegrationCredentials.Add(credential);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            return IntegrationCreationResult.Conflict;
        }

        return IntegrationCreationResult.Created(integration, credential, generated.Token, replayed: false);
    }

    public async Task<IntegrationCredentialCreationResult> CreateCredentialAsync(
        Guid adminUserId,
        Guid integrationId,
        string credentialName,
        IReadOnlyCollection<string> permissions,
        int? expiresInDays,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var normalizedCredentialName = credentialName.Trim();
        var normalizedPermissions = NormalizePermissions(permissions);
        var lifetimeDays = expiresInDays ?? IntegrationCredential.DefaultLifetimeDays;
        if (lifetimeDays is < IntegrationCredential.MinimumLifetimeDays or > IntegrationCredential.MaximumLifetimeDays)
        {
            return IntegrationCredentialCreationResult.Validation;
        }

        var fingerprint = Fingerprint(
            "credential.create",
            integrationId.ToString("D"),
            normalizedCredentialName,
            lifetimeDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
            string.Join(',', normalizedPermissions));

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync($"credential-create:{adminUserId:D}:{integrationId:D}:{idempotencyKey}", cancellationToken);

        // Serialize credential creation with integration deactivation. The
        // parent row remains locked until this transaction commits, so the
        // active-state check cannot race a concurrent deactivation.
        await LockIntegrationAsync(integrationId, cancellationToken);
        var integration = await db.Integrations.SingleOrDefaultAsync(item => item.Id == integrationId, cancellationToken);

        var existing = await db.IntegrationCredentials.SingleOrDefaultAsync(
            credential => credential.IntegrationId == integrationId &&
                          credential.CreatedByUserId == adminUserId &&
                          credential.CreationOperation == IntegrationCredential.CredentialCreationOperation &&
                          credential.CreationIdempotencyKey == idempotencyKey,
            cancellationToken);
        if (existing is not null)
        {
            if (integration is null)
            {
                return IntegrationCredentialCreationResult.NotFound;
            }

            return existing.CreationRequestFingerprint == fingerprint
                ? IntegrationCredentialCreationResult.Created(integration, existing, secret: null, replayed: true)
                : IntegrationCredentialCreationResult.Conflict;
        }

        if (integration is null)
        {
            return IntegrationCredentialCreationResult.NotFound;
        }

        if (!integration.IsActive)
        {
            return IntegrationCredentialCreationResult.Conflict;
        }

        var generated = secretService.Generate();
        var credential = new IntegrationCredential(
            integrationId,
            normalizedCredentialName,
            generated.KeyId,
            generated.SecretHash,
            normalizedPermissions,
            DateTime.UtcNow,
            lifetimeDays,
            adminUserId,
            idempotencyKey,
            fingerprint,
            creationOperation: IntegrationCredential.CredentialCreationOperation);
        db.IntegrationCredentials.Add(credential);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            return IntegrationCredentialCreationResult.Conflict;
        }

        return IntegrationCredentialCreationResult.Created(integration, credential, generated.Token, replayed: false);
    }

    public async Task<IntegrationListResult> ListIntegrationsAsync(int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = db.Integrations.AsNoTracking()
            .OrderByDescending(item => item.CreatedAtUtc)
            .ThenByDescending(item => item.Id);
        var total = await query.CountAsync(cancellationToken);
        var items = await query.Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(cancellationToken);
        return new IntegrationListResult(items, page, pageSize, total);
    }

    public async Task<IntegrationCredentialListResult> ListCredentialsAsync(Guid integrationId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var integrationExists = await db.Integrations.AsNoTracking().AnyAsync(item => item.Id == integrationId, cancellationToken);
        if (!integrationExists)
        {
            return IntegrationCredentialListResult.NotFound;
        }

        var query = db.IntegrationCredentials.AsNoTracking()
            .Where(item => item.IntegrationId == integrationId)
            .OrderByDescending(item => item.CreatedAtUtc)
            .ThenByDescending(item => item.Id);
        var total = await query.CountAsync(cancellationToken);
        var items = await query.Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(cancellationToken);
        return new IntegrationCredentialListResult(items, page, pageSize, total, Found: true);
    }

    public async Task<IntegrationCredentialMutationResult> RevokeCredentialAsync(
        Guid integrationId,
        Guid credentialId,
        Guid adminUserId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT \"Id\" FROM dictatia.\"IntegrationCredentials\" WHERE \"Id\" = {credentialId} AND \"IntegrationId\" = {integrationId} FOR UPDATE",
            cancellationToken);
        var credential = await db.IntegrationCredentials.SingleOrDefaultAsync(
            item => item.Id == credentialId && item.IntegrationId == integrationId,
            cancellationToken);
        if (credential is null)
        {
            return IntegrationCredentialMutationResult.NotFound;
        }

        credential.Revoke(DateTime.UtcNow, adminUserId);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return IntegrationCredentialMutationResult.Conflict;
        }

        return IntegrationCredentialMutationResult.Success(credential);
    }

    public async Task<IntegrationMutationResult> DeactivateAsync(
        Guid integrationId,
        Guid adminUserId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT \"Id\" FROM dictatia.\"Integrations\" WHERE \"Id\" = {integrationId} FOR UPDATE",
            cancellationToken);
        var integration = await db.Integrations.SingleOrDefaultAsync(item => item.Id == integrationId, cancellationToken);
        if (integration is null)
        {
            return IntegrationMutationResult.NotFound;
        }

        integration.Deactivate(DateTime.UtcNow, adminUserId);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return IntegrationMutationResult.Conflict;
        }

        return IntegrationMutationResult.Success(integration);
    }

    public async Task<IntegrationSelfModel?> GetSelfAsync(ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        if (!principal.TryGetIntegrationId(out var integrationId) || !principal.TryGetCredentialId(out var credentialId))
        {
            return null;
        }

        var integration = await db.Integrations
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == integrationId, cancellationToken);
        var credential = await db.IntegrationCredentials
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == credentialId && item.IntegrationId == integrationId, cancellationToken);
        if (integration is null || credential is null)
        {
            return null;
        }

        var nowUtc = DateTime.UtcNow;
        var result = new IntegrationSelfModel(
            integration.Id,
            integration.Identifier,
            integration.Name,
            integration.GetStatus(),
            credential.Id,
            credential.GetStatus(nowUtc),
            credential.Permissions,
            credential.CreatedAtUtc,
            credential.ExpiresAtUtc,
            integration.IsActive && credential.IsUsable(nowUtc, true));

        return result.EffectiveUsable ? result : null;
    }

    private static string[] NormalizePermissions(IEnumerable<string> permissions) =>
        permissions
            .Where(permission => !string.IsNullOrWhiteSpace(permission))
            .Select(permission => permission.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(permission => permission, StringComparer.Ordinal)
            .ToArray();

    private static string Fingerprint(string operation, params string[] values)
    {
        var payload = operation + "\0" + string.Join("\0", values);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    private async Task LockAsync(string key, CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))",
            cancellationToken);
    }

    private async Task LockIntegrationAsync(Guid integrationId, CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT \"Id\" FROM dictatia.\"Integrations\" WHERE \"Id\" = {integrationId} FOR UPDATE",
            cancellationToken);
    }
}

public sealed record IntegrationCreationResult(
    Integration? Integration,
    IntegrationCredential? Credential,
    string? Secret,
    bool Replayed,
    IntegrationCreationKind Kind)
{
    public static IntegrationCreationResult Validation { get; } = new(null, null, null, false, IntegrationCreationKind.Validation);
    public static IntegrationCreationResult Conflict { get; } = new(null, null, null, false, IntegrationCreationKind.Conflict);
    public static IntegrationCreationResult Created(Integration integration, IntegrationCredential credential, string? secret, bool replayed) => new(integration, credential, secret, replayed, IntegrationCreationKind.Created);
}

public enum IntegrationCreationKind
{
    Created,
    Validation,
    Conflict
}

public sealed record IntegrationCredentialCreationResult(
    Integration? Integration,
    IntegrationCredential? Credential,
    string? Secret,
    bool Replayed,
    IntegrationCredentialCreationKind Kind)
{
    public static IntegrationCredentialCreationResult Validation { get; } = new(null, null, null, false, IntegrationCredentialCreationKind.Validation);
    public static IntegrationCredentialCreationResult Conflict { get; } = new(null, null, null, false, IntegrationCredentialCreationKind.Conflict);
    public static IntegrationCredentialCreationResult NotFound { get; } = new(null, null, null, false, IntegrationCredentialCreationKind.NotFound);
    public static IntegrationCredentialCreationResult Created(Integration integration, IntegrationCredential credential, string? secret, bool replayed) => new(integration, credential, secret, replayed, IntegrationCredentialCreationKind.Created);
}

public enum IntegrationCredentialCreationKind
{
    Created,
    Validation,
    Conflict,
    NotFound
}

public sealed record IntegrationListResult(IReadOnlyCollection<Integration> Items, int Page, int PageSize, int TotalCount);

public sealed record IntegrationCredentialListResult(
    IReadOnlyCollection<IntegrationCredential> Items,
    int Page = 0,
    int PageSize = 0,
    int TotalCount = 0,
    bool Found = false)
{
    public static IntegrationCredentialListResult NotFound { get; } = new([], 0, 0, 0, false);
}

public sealed record IntegrationCredentialMutationResult(IntegrationCredentialMutationKind Kind, IntegrationCredential? Credential)
{
    public static IntegrationCredentialMutationResult NotFound { get; } = new(IntegrationCredentialMutationKind.NotFound, null);
    public static IntegrationCredentialMutationResult Conflict { get; } = new(IntegrationCredentialMutationKind.Conflict, null);
    public static IntegrationCredentialMutationResult Success(IntegrationCredential credential) => new(IntegrationCredentialMutationKind.Success, credential);
}

public enum IntegrationCredentialMutationKind
{
    Success,
    NotFound,
    Conflict
}

public sealed record IntegrationMutationResult(IntegrationMutationKind Kind, Integration? Integration)
{
    public static IntegrationMutationResult NotFound { get; } = new(IntegrationMutationKind.NotFound, null);
    public static IntegrationMutationResult Conflict { get; } = new(IntegrationMutationKind.Conflict, null);
    public static IntegrationMutationResult Success(Integration integration) => new(IntegrationMutationKind.Success, integration);
}

public enum IntegrationMutationKind
{
    Success,
    NotFound,
    Conflict
}

public sealed record IntegrationSelfModel(
    Guid IntegrationId,
    string IntegrationIdentifier,
    string IntegrationName,
    string IntegrationStatus,
    Guid CredentialId,
    string CredentialStatus,
    IReadOnlyCollection<string> Permissions,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    bool EffectiveUsable);
