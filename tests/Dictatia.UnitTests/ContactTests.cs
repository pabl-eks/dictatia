using Dictatia.Api.Contacts.Domain;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class ContactTests
{
    [Fact]
    public void Name_normalization_trims_collapses_whitespace_and_uses_nfc()
    {
        var decomposed = "  Jose\u0301\t  Garcia  ";

        Assert.Equal("José Garcia", Contact.NormalizeName(decomposed));
    }

    [Fact]
    public void Optional_values_trim_and_blank_values_become_null()
    {
        Assert.Equal("Manager", Contact.NormalizeOptional("  Manager "));
        Assert.Null(Contact.NormalizeOptional(" \t\n "));
    }

    [Fact]
    public void Contacts_with_repeated_names_are_identified_by_uuid()
    {
        var customerId = Guid.NewGuid();
        var first = new Contact(customerId, "Alex", null, null, null, DateTime.UtcNow, Guid.NewGuid(), null);
        var second = new Contact(customerId, "Alex", null, null, null, DateTime.UtcNow, Guid.NewGuid(), null);

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(first.Name, second.Name);
    }
}
