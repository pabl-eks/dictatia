using Dictatia.Api.Identity.Domain;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Identity.Infrastructure;

public sealed class DictatiaDbContext(DbContextOptions<DictatiaDbContext> options)
    : IdentityUserContext<ApplicationUser, Guid>(options)
{
    public DbSet<Instance> Instances => Set<Instance>();
    public DbSet<Membership> Memberships => Set<Membership>();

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
    }
}
