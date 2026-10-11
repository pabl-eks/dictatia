using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Domain;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Identity.Infrastructure.Security;

/// <summary>
/// Resolves a technical credential without creating an ASP.NET Identity user.
/// Lifecycle checks happen on every authentication attempt so revocation,
/// expiry and integration deactivation take effect immediately for new
/// requests.
/// </summary>
public sealed class IntegrationCredentialResolver(
    DictatiaDbContext db,
    IIntegrationCredentialSecretService secrets)
    : IIntegrationCredentialResolver
{
    public async Task<IntegrationCredentialAuthentication?> ResolveAsync(
        string keyId,
        ReadOnlyMemory<byte> secretBytes,
        CancellationToken cancellationToken)
    {
        var credential = await db.IntegrationCredentials
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.KeyId == keyId, cancellationToken);

        if (credential is null)
        {
            return null;
        }

        var integration = await db.Integrations
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == credential.IntegrationId, cancellationToken);

        if (integration is null ||
            !credential.IsUsable(DateTime.UtcNow, integration.IsActive) ||
            !secrets.VerifyHash(secretBytes.Span, credential.SecretHash))
        {
            return null;
        }

        return new IntegrationCredentialAuthentication(
            integration.Id,
            credential.Id,
            credential.KeyId,
            credential.Permissions);
    }
}
