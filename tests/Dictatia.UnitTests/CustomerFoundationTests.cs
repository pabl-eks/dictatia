using System.Text.Json;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Customers.Api;
using Dictatia.Api.Customers.Domain;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class CustomerFoundationTests
{
    [Fact]
    public void Customer_creation_origin_defaults_to_standard_and_supports_human_confirmed_ai_proposals()
    {
        var now = DateTime.SpecifyKind(new DateTime(2026, 11, 22), DateTimeKind.Utc);
        var standard = new Customer("Demo standard", null, null, "ES", null, null, null, null, null,
            null, now, Guid.NewGuid(), null);
        var confirmed = new Customer("Demo confirmed", null, null, "ES", null, null, null, null, null,
            null, now, Guid.NewGuid(), null,
            creationOrigin: CustomerCreationOrigin.HUMAN_CONFIRMED_AI_PROPOSAL);

        Assert.Equal(CustomerCreationOrigin.STANDARD, standard.CreationOrigin);
        Assert.Equal(CustomerCreationOrigin.HUMAN_CONFIRMED_AI_PROPOSAL, confirmed.CreationOrigin);
    }

    [Fact]
    public void Legal_name_normalization_collapses_whitespace_without_removing_accents()
    {
        Assert.Equal("ACME N S.A.", CustomerNormalization.NormalizeLegalName("  acme   n  s.a. "));
    }

    [Theory]
    [InlineData("12345678Z", true)]
    [InlineData("X1234567L", true)]
    [InlineData("B12345674", true)]
    [InlineData("12345678A", false)]
    public void Spanish_tax_identifiers_use_strict_control_validation(string value, bool expected)
    {
        Assert.Equal(expected, SpanishTaxValidator.IsValid(value));
    }

    [Fact]
    public void Tax_prefix_is_removed_only_for_spain_and_non_spain_eu_prefix_is_required()
    {
        Assert.Null(CustomerNormalization.ValidateTaxIdentifier(" ES 12345678 Z ", "ES", out var es));
        Assert.Equal("12345678Z", es);
        Assert.Null(CustomerNormalization.ValidateTaxIdentifier("DE123456789", "DE", out var de));
        Assert.Equal("DE123456789", de);
        Assert.NotNull(CustomerNormalization.ValidateTaxIdentifier("123456789", "DE", out _));
    }

    [Fact]
    public void Canonical_json_ignores_property_order_and_formatting()
    {
        using var first = JsonDocument.Parse("{ \"notes\": \"x\", \"legalName\": \"Acme\" }");
        using var second = JsonDocument.Parse("{\"legalName\":\"Acme\",\"notes\":\"x\"}");
        Assert.Equal(CanonicalJson.Fingerprint(first), CanonicalJson.Fingerprint(second));
    }

    [Fact]
    public void Country_catalog_contains_spain_and_the_eu_members_and_is_sorted()
    {
        Assert.Contains(CountryCatalog.All, country => country.Code == "ES");
        foreach (var code in CountryCatalog.EuCodes) Assert.Contains(CountryCatalog.All, country => country.Code == code);
        Assert.Equal(CountryCatalog.All.OrderBy(country => country.Name, StringComparer.Ordinal).ThenBy(country => country.Code, StringComparer.Ordinal), CountryCatalog.All);
    }

    [Fact]
    public void Etag_is_strong_opaque_and_quoted()
    {
        var etag = ETagUtility.Format(Guid.Parse("00000000-0000-0000-0000-000000000001"));
        Assert.StartsWith("\"", etag);
        Assert.EndsWith("\"", etag);
        Assert.DoesNotContain("W/", etag);
    }

    [Fact]
    public void Search_normalization_is_case_and_accent_insensitive()
    {
        Assert.Equal("MALAGA SERVICIOS", CustomerNormalization.NormalizeSearchValue("  Málaga   Servicios "));
        Assert.Equal("MALAGA SERVICIOS", CustomerNormalization.NormalizeSearchValue("malaga servicios"));
    }
}
