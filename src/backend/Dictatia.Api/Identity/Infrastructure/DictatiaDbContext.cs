using Dictatia.Api.Identity.Domain;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Identity.Infrastructure;

public sealed class DictatiaDbContext(DbContextOptions<DictatiaDbContext> options)
    : IdentityUserContext<ApplicationUser, Guid>(options)
{
    public DbSet<Instance> Instances => Set<Instance>();
    public DbSet<Membership> Memberships => Set<Membership>();
    public DbSet<Invitation> Invitations => Set<Invitation>();
    public DbSet<OtpChallenge> OtpChallenges => Set<OtpChallenge>();
    public DbSet<PasswordRecoveryChallenge> PasswordRecoveryChallenges => Set<PasswordRecoveryChallenge>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema("dictatia");

        builder.Entity<ApplicationUser>(entity =>
        {
            entity.ToTable("Users");
            entity.Property(user => user.DisplayName).HasMaxLength(120).IsRequired();
            entity.Property(user => user.CreatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(user => user.Email).HasMaxLength(320);
            entity.Property(user => user.NormalizedEmail).HasMaxLength(320);
            entity.Property(user => user.UserName).HasMaxLength(320);
            entity.Property(user => user.NormalizedUserName).HasMaxLength(320);
        });

        builder.Entity<Instance>(entity =>
        {
            entity.ToTable("Instance", table => table.HasCheckConstraint(
                "CK_Instance_SingletonId",
                "\"Id\" = '00000000-0000-0000-0000-000000000001'"));
            entity.HasKey(instance => instance.Id);
            entity.Property(instance => instance.InitializedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(instance => instance.CreatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(instance => instance.OtpHmacKeyCiphertext).HasMaxLength(4096);
        });

        builder.Entity<Membership>(entity =>
        {
            entity.ToTable("Memberships");
            entity.HasKey(membership => membership.Id);
            entity.Property(membership => membership.Role).HasConversion<string>().HasMaxLength(16);
            entity.Property(membership => membership.CreatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(membership => membership.DeactivatedAtUtc).HasColumnType("timestamp with time zone");
            entity.HasIndex(membership => new { membership.InstanceId, membership.UserId }).IsUnique();
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(membership => membership.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Instance>()
                .WithMany()
                .HasForeignKey(membership => membership.InstanceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Invitation>(entity =>
        {
            entity.ToTable("Invitations");
            entity.HasKey(invitation => invitation.Id);
            entity.Property(invitation => invitation.EmailAddress).HasMaxLength(320).IsRequired();
            entity.Property(invitation => invitation.NormalizedEmail).HasMaxLength(320).IsRequired();
            entity.Property(invitation => invitation.CreatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(invitation => invitation.ExpiresAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(invitation => invitation.RevokedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(invitation => invitation.ConsumedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(invitation => invitation.ClosedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(invitation => invitation.InvitationEmailLastAttemptAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(invitation => invitation.InvitationEmailSentAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(invitation => invitation.InvitationEmailDeliveryFailedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(invitation => invitation.InvitationEmailFailureCode).HasMaxLength(64);
            entity.Property(invitation => invitation.InvitationEmailIdempotencyKey).HasMaxLength(128);
            entity.Property(invitation => invitation.IdempotencyKey).HasMaxLength(128).IsRequired();
            entity.Property(invitation => invitation.RequestFingerprint).HasMaxLength(128).IsRequired();
            entity.Property(invitation => invitation.ConcurrencyToken).IsConcurrencyToken();
            entity.HasIndex(invitation => invitation.NormalizedEmail)
                .HasDatabaseName("UX_Invitations_Open_NormalizedEmail")
                .HasFilter("\"RevokedAtUtc\" IS NULL AND \"ConsumedAtUtc\" IS NULL AND \"ClosedAtUtc\" IS NULL")
                .IsUnique();
            entity.HasIndex(invitation => new { invitation.CreatedByUserId, invitation.IdempotencyKey })
                .HasDatabaseName("UX_Invitations_Idempotency")
                .IsUnique();
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(invitation => invitation.CreatedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<OtpChallenge>(entity =>
        {
            entity.ToTable("OtpChallenges");
            entity.HasKey(challenge => challenge.Id);
            entity.Property(challenge => challenge.Digest).HasMaxLength(32).IsRequired();
            entity.Property(challenge => challenge.IssuedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(challenge => challenge.ExpiresAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(challenge => challenge.LastAttemptAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(challenge => challenge.SentAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(challenge => challenge.DeliveryFailedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(challenge => challenge.SupersededAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(challenge => challenge.ConsumedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(challenge => challenge.DeliveryFailureCode).HasMaxLength(64);
            entity.Property(challenge => challenge.ConcurrencyToken).IsConcurrencyToken();
            entity.HasIndex(challenge => challenge.InvitationId)
                .HasDatabaseName("UX_OtpChallenges_ActiveInvitation")
                .HasFilter("\"SupersededAtUtc\" IS NULL AND \"ConsumedAtUtc\" IS NULL")
                .IsUnique();
            entity.HasOne<Invitation>()
                .WithMany()
                .HasForeignKey(challenge => challenge.InvitationId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<PasswordRecoveryChallenge>(entity =>
        {
            entity.ToTable("PasswordRecoveryChallenges");
            entity.HasKey(challenge => challenge.Id);
            entity.Property(challenge => challenge.NormalizedEmail).HasMaxLength(320).IsRequired();
            entity.Property(challenge => challenge.Digest).HasMaxLength(32).IsRequired();
            entity.Property(challenge => challenge.IssuedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(challenge => challenge.ExpiresAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(challenge => challenge.LastAttemptAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(challenge => challenge.SentAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(challenge => challenge.DeliveryFailedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(challenge => challenge.SupersededAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(challenge => challenge.ConsumedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(challenge => challenge.DeliveryFailureCode).HasMaxLength(64);
            entity.Property(challenge => challenge.ConcurrencyToken).IsConcurrencyToken();
            entity.HasIndex(challenge => challenge.NormalizedEmail)
                .HasDatabaseName("UX_PasswordRecoveryChallenges_ActiveNormalizedEmail")
                .HasFilter("\"SupersededAtUtc\" IS NULL AND \"ConsumedAtUtc\" IS NULL")
                .IsUnique();
            entity.HasIndex(challenge => new { challenge.NormalizedEmail, challenge.IssuedAtUtc });
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(challenge => challenge.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
