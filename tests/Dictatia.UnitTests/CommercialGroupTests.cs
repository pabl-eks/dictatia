using Dictatia.Api.Customers.Domain;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class CommercialGroupTests
{
    [Fact]
    public void Display_normalization_trims_collapses_unicode_whitespace_and_preserves_accents()
    {
        var display = CommercialGroupNameNormalization.NormalizeDisplay("  Café\t  North  ");

        Assert.Equal("Café North", display);
        Assert.Equal("CAFÉ NORTH", CommercialGroupNameNormalization.NormalizeComparison(display));
    }

    [Fact]
    public void Comparison_normalization_collides_on_case_and_spacing_but_not_accents()
    {
        var first = CommercialGroupNameNormalization.NormalizeDisplay(" Retail   North ");
        var same = CommercialGroupNameNormalization.NormalizeDisplay("retail North");
        var different = CommercialGroupNameNormalization.NormalizeDisplay("Retail Nórth");

        Assert.Equal(CommercialGroupNameNormalization.NormalizeComparison(first), CommercialGroupNameNormalization.NormalizeComparison(same));
        Assert.NotEqual(CommercialGroupNameNormalization.NormalizeComparison(first), CommercialGroupNameNormalization.NormalizeComparison(different));
    }

    [Fact]
    public void Group_constructor_and_update_keep_actor_attribution_and_rotate_etag()
    {
        var userId = Guid.NewGuid();
        var group = new CommercialGroup("  Retail\tNorth ", " Accounts ", DateTime.UtcNow, userId, null);
        var originalToken = group.ConcurrencyToken;

        Assert.Equal("Retail North", group.Name);
        Assert.Equal("RETAIL NORTH", group.NormalizedName);
        Assert.Equal(userId, group.CreatedByUserId);
        Assert.Null(group.CreatedByIntegrationId);

        group.ApplyUpdate("Wholesale", null, DateTime.UtcNow.AddMinutes(1), userId, null);

        Assert.Equal("Wholesale", group.Name);
        Assert.Null(group.Description);
        Assert.NotEqual(originalToken, group.ConcurrencyToken);
        Assert.Equal(userId, group.UpdatedByUserId);
        Assert.Null(group.UpdatedByIntegrationId);
    }
}
