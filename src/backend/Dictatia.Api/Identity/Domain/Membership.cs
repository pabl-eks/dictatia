namespace Dictatia.Api.Identity.Domain;

public sealed class Membership
{
    private Membership()
    {
    }

    public Membership(Guid instanceId, Guid userId, WorkspaceRole role, DateTime nowUtc)
    {
        Id = Guid.NewGuid();
        InstanceId = instanceId;
        UserId = userId;
        Role = role;
        CreatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        IsActive = true;
    }

    public Guid Id { get; private set; }
    public Guid InstanceId { get; private set; }
    public Guid UserId { get; private set; }
    public WorkspaceRole Role { get; private set; }
    public bool IsActive { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? DeactivatedAtUtc { get; private set; }

    public void Deactivate(DateTime nowUtc)
    {
        if (!IsActive)
        {
            return;
        }

        IsActive = false;
        DeactivatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
    }

    public void Activate()
    {
        IsActive = true;
        DeactivatedAtUtc = null;
    }
}
