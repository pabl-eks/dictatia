using Dictatia.Api.Recordings.Domain;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class PrivateNoteTests
{
    [Fact]
    public void Text_is_trimmed_and_owner_is_server_supplied()
    {
        var owner = Guid.NewGuid();
        var customer = Guid.NewGuid();
        var note = new PrivateNote(owner, "  Keep this private  ", customer, DateTime.UtcNow);

        Assert.Equal(owner, note.OwnerUserId);
        Assert.Equal(customer, note.CustomerId);
        Assert.Equal("Keep this private", note.Text);
    }

    [Fact]
    public void Updating_text_keeps_customer_association_when_it_is_not_changed()
    {
        var customer = Guid.NewGuid();
        var note = new PrivateNote(Guid.NewGuid(), "Original", customer, DateTime.UtcNow);

        note.UpdateText(" Updated ", DateTime.UtcNow.AddMinutes(1));

        Assert.Equal(customer, note.CustomerId);
        Assert.Equal("Updated", note.Text);
    }

    [Fact]
    public void Updating_customer_association_preserves_text_and_changes_concurrency_state()
    {
        var originalCustomer = Guid.NewGuid();
        var replacementCustomer = Guid.NewGuid();
        var created = DateTime.UtcNow;
        var note = new PrivateNote(Guid.NewGuid(), "Original", originalCustomer, created);
        var originalToken = note.ConcurrencyToken;

        note.Update("Original", replacementCustomer, created.AddMinutes(1));

        Assert.Equal("Original", note.Text);
        Assert.Equal(replacementCustomer, note.CustomerId);
        Assert.NotEqual(originalToken, note.ConcurrencyToken);
        Assert.True(note.UpdatedAtUtc > note.CreatedAtUtc);
    }
}
