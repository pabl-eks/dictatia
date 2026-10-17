using System.Text;
using System.Text.RegularExpressions;

namespace Dictatia.Api.Contacts.Domain;

public sealed class Contact
{
    private Contact() { }

    public Contact(Guid customerId, string name, string? role, string? email, string? phone,
        DateTime nowUtc, Guid? userId, Guid? integrationId, Guid? id = null)
    {
        Id = id ?? Guid.NewGuid();
        CustomerId = customerId;
        ApplyValues(name, role, email, phone);
        CreatedAtUtc = UpdatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        CreatedByUserId = UpdatedByUserId = userId;
        CreatedByIntegrationId = UpdatedByIntegrationId = integrationId;
        ConcurrencyToken = Guid.NewGuid();
    }

    public Guid Id { get; private set; }
    public Guid CustomerId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string? Role { get; private set; }
    public string? Email { get; private set; }
    public string? Phone { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    public Guid? CreatedByUserId { get; private set; }
    public Guid? CreatedByIntegrationId { get; private set; }
    public Guid? UpdatedByUserId { get; private set; }
    public Guid? UpdatedByIntegrationId { get; private set; }
    public Guid ConcurrencyToken { get; private set; }

    public void ApplyUpdate(string name, string? role, string? email, string? phone,
        DateTime nowUtc, Guid? userId, Guid? integrationId)
    {
        ApplyValues(name, role, email, phone);
        UpdatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        UpdatedByUserId = userId;
        UpdatedByIntegrationId = integrationId;
        ConcurrencyToken = Guid.NewGuid();
    }

    private void ApplyValues(string name, string? role, string? email, string? phone)
    {
        Name = NormalizeName(name);
        Role = NormalizeOptional(role);
        Email = NormalizeOptional(email);
        Phone = NormalizeOptional(phone);
    }

    public static string NormalizeName(string value) =>
        Regex.Replace(value.Trim().Normalize(NormalizationForm.FormC), "\\s+", " ", RegexOptions.CultureInvariant);

    public static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
