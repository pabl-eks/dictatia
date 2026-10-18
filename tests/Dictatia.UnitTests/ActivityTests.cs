using Dictatia.Api.Activities.Domain;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class ActivityTests
{
    private static readonly Guid CustomerId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();

    [Fact]
    public void Activity_can_be_created_with_minimal_data_and_utc_timestamps()
    {
        var start = new DateTime(2026, 10, 17, 9, 30, 0, DateTimeKind.Utc);
        var activity = new Activity(CustomerId, ActivityType.VISIT, ActivityStatus.PLANNED, start, null,
            null, null, null, null, start.AddMinutes(-1), UserId, null);

        Assert.NotEqual(Guid.Empty, activity.Id);
        Assert.Equal(CustomerId, activity.CustomerId);
        Assert.Equal(ActivityType.VISIT, activity.Type);
        Assert.Equal(ActivityStatus.PLANNED, activity.Status);
        Assert.Equal(start, activity.StartsAtUtc);
        Assert.Null(activity.EndsAtUtc);
        Assert.Equal(DateTimeKind.Utc, activity.StartsAtUtc.Kind);
        Assert.Equal(UserId, activity.CreatedByUserId);
        Assert.Equal(UserId, activity.UpdatedByUserId);
    }

    [Fact]
    public void Activity_title_is_required_trimmed_and_bounded()
    {
        var activity = new Activity(CustomerId, "  Customer call  ", ActivityType.CALL, ActivityStatus.PLANNED,
            DateTime.UtcNow, null, null, null, null, null, DateTime.UtcNow, UserId, null);

        Assert.Equal("Customer call", activity.Title);
        Assert.Throws<ArgumentException>(() => new Activity(CustomerId, "   ", ActivityType.CALL, ActivityStatus.PLANNED,
            DateTime.UtcNow, null, null, null, null, null, DateTime.UtcNow, UserId, null));
        Assert.Throws<ArgumentException>(() => new Activity(CustomerId, new string('t', 201), ActivityType.CALL, ActivityStatus.PLANNED,
            DateTime.UtcNow, null, null, null, null, null, DateTime.UtcNow, UserId, null));
    }

    [Fact]
    public void Activity_accepts_past_and_future_dates_and_equal_end()
    {
        var start = DateTime.UtcNow.AddDays(-1);
        var activity = new Activity(CustomerId, ActivityType.CALL, ActivityStatus.COMPLETED, start, start,
            string.Empty, string.Empty, string.Empty, null, DateTime.UtcNow, UserId, null);

        Assert.Equal(start, activity.StartsAtUtc);
        Assert.Equal(start, activity.EndsAtUtc);
        Assert.Equal(string.Empty, activity.Notes);
        Assert.Equal(string.Empty, activity.Summary);
        Assert.Equal(string.Empty, activity.Location);
    }

    [Fact]
    public void End_before_start_is_rejected()
    {
        var start = DateTime.UtcNow;

        Assert.Throws<ArgumentException>(() => new Activity(CustomerId, ActivityType.VISIT, ActivityStatus.PLANNED,
            start, start.AddTicks(-1), null, null, null, null, start, UserId, null));
    }

    [Theory]
    [InlineData(ActivityType.VISIT, ActivityStatus.PLANNED)]
    [InlineData(ActivityType.CALL, ActivityStatus.COMPLETED)]
    [InlineData(ActivityType.EMAIL, ActivityStatus.COMPLETED)]
    [InlineData(ActivityType.MEETING, ActivityStatus.PLANNED)]
    [InlineData(ActivityType.MESSAGE, ActivityStatus.CANCELLED)]
    [InlineData(ActivityType.VISIT, ActivityStatus.CANCELLED)]
    public void All_approved_types_and_states_are_supported(ActivityType type, ActivityStatus status)
    {
        var activity = Create(type, status);

        Assert.Equal(type, activity.Type);
        Assert.Equal(status, activity.Status);
    }

    [Fact]
    public void Unknown_type_or_status_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Create((ActivityType)999, ActivityStatus.PLANNED));
        Assert.Throws<ArgumentOutOfRangeException>(() => Create(ActivityType.VISIT, (ActivityStatus)999));
    }

    [Fact]
    public void State_changes_are_reversible_and_do_not_depend_on_dates()
    {
        var activity = Create(ActivityType.VISIT, ActivityStatus.CANCELLED);
        var originalCustomer = activity.CustomerId;

        activity.ApplyUpdate(ActivityType.CALL, ActivityStatus.COMPLETED, DateTime.UtcNow.AddDays(5), null,
            null, "completed", null, null, DateTime.UtcNow, UserId, null);
        activity.ApplyUpdate(ActivityType.VISIT, ActivityStatus.PLANNED, DateTime.UtcNow.AddDays(-5), null,
            null, null, null, null, DateTime.UtcNow.AddMinutes(1), UserId, null);

        Assert.Equal(ActivityStatus.PLANNED, activity.Status);
        Assert.Equal(ActivityType.VISIT, activity.Type);
        Assert.Equal(originalCustomer, activity.CustomerId);
    }

    [Theory]
    [InlineData(20_001, 2_000, 500)]
    [InlineData(1, 2_001, 500)]
    [InlineData(1, 1, 501)]
    public void Text_bounds_are_enforced(int notesLength, int summaryLength, int locationLength)
    {
        Assert.Throws<ArgumentException>(() => new Activity(CustomerId, ActivityType.VISIT, ActivityStatus.PLANNED,
            DateTime.UtcNow, null, new string('n', notesLength), new string('s', summaryLength),
            new string('l', locationLength), null, DateTime.UtcNow, UserId, null));
    }

    [Fact]
    public void Text_at_the_approved_limits_is_accepted()
    {
        var activity = new Activity(CustomerId, ActivityType.VISIT, ActivityStatus.PLANNED, DateTime.UtcNow, null,
            new string('n', 20_000), new string('s', 2_000), new string('l', 500), null, DateTime.UtcNow, UserId, null);

        Assert.Equal(20_000, activity.Notes!.Length);
        Assert.Equal(2_000, activity.Summary!.Length);
        Assert.Equal(500, activity.Location!.Length);
    }

    [Fact]
    public void Customer_is_required_and_immutable()
    {
        Assert.Throws<ArgumentException>(() => new Activity(Guid.Empty, ActivityType.VISIT, ActivityStatus.PLANNED,
            DateTime.UtcNow, null, null, null, null, null, DateTime.UtcNow, UserId, null));

        var activity = Create(ActivityType.VISIT, ActivityStatus.PLANNED);
        activity.ApplyUpdate(ActivityType.VISIT, ActivityStatus.COMPLETED, activity.StartsAtUtc, null,
            null, null, null, null, DateTime.UtcNow.AddMinutes(1), UserId, null);

        Assert.Equal(CustomerId, activity.CustomerId);
    }

    [Fact]
    public void Actor_attribution_requires_exactly_one_actor_kind()
    {
        Assert.Throws<ArgumentException>(() => new Activity(CustomerId, ActivityType.VISIT, ActivityStatus.PLANNED,
            DateTime.UtcNow, null, null, null, null, null, DateTime.UtcNow, null, null));
        Assert.Throws<ArgumentException>(() => new Activity(CustomerId, ActivityType.VISIT, ActivityStatus.PLANNED,
            DateTime.UtcNow, null, null, null, null, null, DateTime.UtcNow, UserId, Guid.NewGuid()));
    }

    [Fact]
    public void ActivityContact_prevents_empty_ids_and_cross_customer_association()
    {
        Assert.Throws<ArgumentException>(() => ActivityContact.ForCustomer(Guid.Empty, Guid.NewGuid(), CustomerId, CustomerId));
        Assert.Throws<ArgumentException>(() => ActivityContact.ForCustomer(Guid.NewGuid(), Guid.Empty, CustomerId, CustomerId));
        Assert.Throws<ArgumentException>(() => ActivityContact.ForCustomer(Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, CustomerId));
        Assert.Throws<ArgumentException>(() => ActivityContact.ForCustomer(Guid.NewGuid(), Guid.NewGuid(), CustomerId, Guid.Empty));
        Assert.Throws<ArgumentException>(() => ActivityContact.ForCustomer(Guid.NewGuid(), Guid.NewGuid(),
            CustomerId, Guid.NewGuid()));

        var link = ActivityContact.ForCustomer(Guid.NewGuid(), Guid.NewGuid(), CustomerId, CustomerId);
        Assert.NotEqual(Guid.Empty, link.ActivityId);
        Assert.NotEqual(Guid.Empty, link.ContactId);
        Assert.Equal(CustomerId, link.CustomerId);
    }

    private static Activity Create(ActivityType type, ActivityStatus status) =>
        new(CustomerId, type, status, DateTime.UtcNow, null, null, null, null, null, DateTime.UtcNow, UserId, null);
}
