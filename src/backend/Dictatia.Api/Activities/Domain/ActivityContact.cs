namespace Dictatia.Api.Activities.Domain;

/// <summary>
/// Deduplicated association between an Activity and one of its Contacts.
/// CustomerId is persisted as an integrity discriminator. The domain check is
/// a defense-in-depth guard; the database composite foreign keys are the final
/// authority for the association.
/// </summary>
public sealed class ActivityContact
{
    private ActivityContact() { }

    private ActivityContact(Guid activityId, Guid contactId, Guid customerId)
    {
        ActivityId = RequireIdentifier(activityId, nameof(activityId));
        ContactId = RequireIdentifier(contactId, nameof(contactId));
        CustomerId = RequireIdentifier(customerId, nameof(customerId));
    }

    /// <summary>
    /// Creates a link after the application boundary has resolved both
    /// records. The ownership comparison is an early validation guard only;
    /// the persisted CustomerId is checked again by composite database keys.
    /// </summary>
    public static ActivityContact ForCustomer(
        Guid activityId,
        Guid contactId,
        Guid activityCustomerId,
        Guid contactCustomerId)
    {
        if (activityCustomerId == Guid.Empty) throw new ArgumentException("The activity customer is required.", nameof(activityCustomerId));
        if (contactCustomerId == Guid.Empty) throw new ArgumentException("The contact customer is required.", nameof(contactCustomerId));
        if (activityCustomerId != contactCustomerId)
            throw new ArgumentException("The contact must belong to the activity customer.", nameof(contactCustomerId));

        return new ActivityContact(activityId, contactId, activityCustomerId);
    }

    public Guid ActivityId { get; private set; }
    public Guid ContactId { get; private set; }
    public Guid CustomerId { get; private set; }

    private static Guid RequireIdentifier(Guid value, string parameterName) =>
        value == Guid.Empty ? throw new ArgumentException("The identifier is required.", parameterName) : value;
}
