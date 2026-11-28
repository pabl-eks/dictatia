using Microsoft.AspNetCore.Identity;

namespace Dictatia.Api.Identity.Infrastructure;

public sealed class ApplicationUser : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string? PreferredLanguage { get; set; }
}
