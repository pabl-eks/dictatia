using Dictatia.Api.Shared.Infrastructure;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.AIProcessing.Domain;
using Dictatia.Api.Contacts.Domain;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Commitments.Domain;
using Dictatia.Api.Recordings.Domain;
using Dictatia.Api.DemoData.Domain;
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
    public DbSet<Integration> Integrations => Set<Integration>();
    public DbSet<IntegrationCredential> IntegrationCredentials => Set<IntegrationCredential>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<CustomerAddress> CustomerAddresses => Set<CustomerAddress>();
    public DbSet<CustomerCreationOperation> CustomerCreationOperations => Set<CustomerCreationOperation>();
    public DbSet<CommercialGroup> CommercialGroups => Set<CommercialGroup>();
    public DbSet<CommercialGroupCreationOperation> CommercialGroupCreationOperations => Set<CommercialGroupCreationOperation>();
    public DbSet<CustomerDeletionAudit> CustomerDeletionAudits => Set<CustomerDeletionAudit>();
    public DbSet<Contact> Contacts => Set<Contact>();
    public DbSet<Activity> Activities => Set<Activity>();
    public DbSet<ActivityContact> ActivityContacts => Set<ActivityContact>();
    public DbSet<Commitment> Commitments => Set<Commitment>();
    public DbSet<PrivateNote> PrivateNotes => Set<PrivateNote>();
    public DbSet<PrivateNoteAudioClip> PrivateNoteAudioClips => Set<PrivateNoteAudioClip>();
    public DbSet<AiJob> AiJobs => Set<AiJob>();
    public DbSet<AiProposal> AiProposals => Set<AiProposal>();
    public DbSet<DemoDataSeedRecord> DemoDataSeedRecords => Set<DemoDataSeedRecord>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema("dictatia");

        builder.Entity<ApplicationUser>(entity =>
        {
            entity.ToTable("Users", table => table.HasCheckConstraint(
                "CK_Users_PreferredLanguage",
                "\"PreferredLanguage\" IS NULL OR \"PreferredLanguage\" IN ('en', 'es-ES')"));
            entity.Property(user => user.DisplayName).HasMaxLength(120).IsRequired();
            entity.Property(user => user.CreatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(user => user.PreferredLanguage).HasMaxLength(5);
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
            entity.ToTable("Invitations", table => table.HasCheckConstraint(
                "CK_Invitations_PreferredLanguage",
                "\"PreferredLanguage\" IS NULL OR \"PreferredLanguage\" IN ('en', 'es-ES')"));
            entity.HasKey(invitation => invitation.Id);
            entity.Property(invitation => invitation.EmailAddress).HasMaxLength(320).IsRequired();
            entity.Property(invitation => invitation.NormalizedEmail).HasMaxLength(320).IsRequired();
            entity.Property(invitation => invitation.PreferredLanguage).HasMaxLength(5);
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

        builder.Entity<Integration>(entity =>
        {
            entity.ToTable("Integrations");
            entity.HasKey(integration => integration.Id);
            entity.Property(integration => integration.Identifier).HasMaxLength(100).IsRequired();
            entity.Property(integration => integration.Name).HasMaxLength(120).IsRequired();
            entity.Property(integration => integration.CreatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(integration => integration.DeactivatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(integration => integration.CreationIdempotencyKey).HasMaxLength(128).IsRequired();
            entity.Property(integration => integration.CreationRequestFingerprint).HasMaxLength(128).IsRequired();
            entity.Property(integration => integration.ConcurrencyToken).IsConcurrencyToken();
            entity.HasIndex(integration => integration.Identifier)
                .HasDatabaseName("UX_Integrations_Identifier")
                .IsUnique();
            entity.HasIndex(integration => new { integration.CreatedByUserId, integration.CreationIdempotencyKey })
                .HasDatabaseName("UX_Integrations_CreationIdempotency")
                .IsUnique();
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(integration => integration.CreatedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(integration => integration.DeactivatedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<IntegrationCredential>(entity =>
        {
            entity.ToTable("IntegrationCredentials");
            entity.HasKey(credential => credential.Id);
            entity.Property(credential => credential.Name).HasMaxLength(120).IsRequired();
            entity.Property(credential => credential.KeyId).HasMaxLength(64).IsRequired();
            entity.Property(credential => credential.SecretHash).HasColumnType("bytea").HasMaxLength(32).IsRequired();
            entity.Property(credential => credential.Permissions).HasColumnType("text[]").IsRequired();
            entity.Property(credential => credential.CreatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(credential => credential.ExpiresAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(credential => credential.RevokedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(credential => credential.CreationIdempotencyKey).HasMaxLength(128).IsRequired();
            entity.Property(credential => credential.CreationRequestFingerprint).HasMaxLength(128).IsRequired();
            entity.Property(credential => credential.CreationOperation).HasMaxLength(64).IsRequired();
            entity.Property(credential => credential.ConcurrencyToken).IsConcurrencyToken();
            entity.HasIndex(credential => credential.KeyId)
                .HasDatabaseName("UX_IntegrationCredentials_KeyId")
                .IsUnique();
            entity.HasIndex(credential => new
            {
                credential.IntegrationId,
                credential.CreatedByUserId,
                credential.CreationOperation,
                credential.CreationIdempotencyKey
            })
                .HasDatabaseName("UX_IntegrationCredentials_CreationIdempotency")
                .IsUnique();
            entity.HasOne<Integration>()
                .WithMany()
                .HasForeignKey(credential => credential.IntegrationId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(credential => credential.CreatedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(credential => credential.RevokedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<Customer>(entity =>
        {
            entity.ToTable("Customers", table =>
            {
                table.HasCheckConstraint("CK_Customers_CreatedActor", "((\"CreatedByUserId\" IS NOT NULL AND \"CreatedByIntegrationId\" IS NULL) OR (\"CreatedByUserId\" IS NULL AND \"CreatedByIntegrationId\" IS NOT NULL))");
                table.HasCheckConstraint("CK_Customers_UpdatedActor", "((\"UpdatedByUserId\" IS NOT NULL AND \"UpdatedByIntegrationId\" IS NULL) OR (\"UpdatedByUserId\" IS NULL AND \"UpdatedByIntegrationId\" IS NOT NULL))");
                table.HasCheckConstraint("CK_Customers_CreationOrigin", "\"CreationOrigin\" IN ('STANDARD', 'HUMAN_CONFIRMED_AI_PROPOSAL')");
            });
            entity.HasKey(customer => customer.Id);
            entity.Property(customer => customer.LegalName).HasMaxLength(100).IsRequired();
            entity.Property(customer => customer.TradeName).HasMaxLength(100);
            entity.Property(customer => customer.TaxIdentifier).HasMaxLength(20);
            entity.Property(customer => customer.TaxCountryCode).HasMaxLength(2).IsRequired();
            entity.Property(customer => customer.NormalizedLegalName).HasMaxLength(100).IsRequired();
            entity.Property(customer => customer.SearchLegalName).HasMaxLength(100).IsRequired();
            entity.Property(customer => customer.SearchTradeName).HasMaxLength(100);
            entity.Property(customer => customer.NormalizedTaxIdentifier).HasMaxLength(20);
            entity.Property(customer => customer.Email).HasMaxLength(254);
            entity.Property(customer => customer.Phone).HasMaxLength(32);
            entity.Property(customer => customer.Website).HasMaxLength(255);
            entity.Property(customer => customer.Notes).HasMaxLength(4000);
            entity.Property(customer => customer.CommercialGroupId);
            entity.Property(customer => customer.CreationOrigin).HasConversion<string>().HasMaxLength(40)
                .HasDefaultValue(CustomerCreationOrigin.STANDARD).IsRequired();
            entity.Property(customer => customer.CreatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(customer => customer.UpdatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(customer => customer.ConcurrencyToken).IsConcurrencyToken();
            entity.HasIndex(customer => new { customer.TaxCountryCode, customer.NormalizedLegalName, customer.NormalizedTaxIdentifier })
                .HasDatabaseName("UX_Customers_FiscalIdentity")
                .HasFilter("\"NormalizedTaxIdentifier\" IS NOT NULL")
                .IsUnique();
            entity.HasIndex(customer => customer.SearchLegalName).HasDatabaseName("IX_Customers_SearchLegalName");
            entity.HasIndex(customer => customer.SearchTradeName).HasDatabaseName("IX_Customers_SearchTradeName");
            entity.HasIndex(customer => new { customer.IsActive, customer.UpdatedAtUtc, customer.Id }).HasDatabaseName("IX_Customers_ListOrder");
            entity.HasIndex(customer => customer.CommercialGroupId).HasDatabaseName("IX_Customers_CommercialGroupId");
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(customer => customer.CreatedByUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(customer => customer.UpdatedByUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<Integration>().WithMany().HasForeignKey(customer => customer.CreatedByIntegrationId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<Integration>().WithMany().HasForeignKey(customer => customer.UpdatedByIntegrationId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<CommercialGroup>().WithMany().HasForeignKey(customer => customer.CommercialGroupId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<CustomerAddress>(entity =>
        {
            entity.ToTable("CustomerAddresses", table =>
            {
                table.HasCheckConstraint("CK_CustomerAddresses_CreatedActor", "((\"CreatedByUserId\" IS NOT NULL AND \"CreatedByIntegrationId\" IS NULL) OR (\"CreatedByUserId\" IS NULL AND \"CreatedByIntegrationId\" IS NOT NULL))");
                table.HasCheckConstraint("CK_CustomerAddresses_UpdatedActor", "((\"UpdatedByUserId\" IS NOT NULL AND \"UpdatedByIntegrationId\" IS NULL) OR (\"UpdatedByUserId\" IS NULL AND \"UpdatedByIntegrationId\" IS NOT NULL))");
                table.HasCheckConstraint("CK_CustomerAddresses_CoordinatesPair", "((\"Latitude\" IS NULL AND \"Longitude\" IS NULL) OR (\"Latitude\" IS NOT NULL AND \"Longitude\" IS NOT NULL AND \"Latitude\" BETWEEN -90 AND 90 AND \"Longitude\" BETWEEN -180 AND 180))");
            });
            entity.HasKey(address => address.Id);
            entity.Property(address => address.Label).HasMaxLength(80);
            entity.Property(address => address.AddressLine1).HasMaxLength(200);
            entity.Property(address => address.AddressLine2).HasMaxLength(200);
            entity.Property(address => address.AddressLine3).HasMaxLength(200);
            entity.Property(address => address.PostalCode).HasMaxLength(32);
            entity.Property(address => address.Locality).HasMaxLength(120);
            entity.Property(address => address.Province).HasMaxLength(120);
            entity.Property(address => address.CountryCode).HasMaxLength(2).IsRequired();
            entity.Property(address => address.Latitude).HasColumnType("numeric(9,6)");
            entity.Property(address => address.Longitude).HasColumnType("numeric(9,6)");
            entity.Property(address => address.CreatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(address => address.UpdatedAtUtc).HasColumnType("timestamp with time zone");
            entity.HasIndex(address => address.CustomerId).HasDatabaseName("IX_CustomerAddresses_CustomerId");
            entity.HasIndex(address => address.CustomerId).HasDatabaseName("UX_CustomerAddresses_Primary")
                .HasFilter("\"IsPrimary\" = TRUE").IsUnique();
            entity.HasIndex(address => new { address.Latitude, address.Longitude })
                .HasDatabaseName("IX_CustomerAddresses_Coordinates")
                .HasFilter("\"Latitude\" IS NOT NULL AND \"Longitude\" IS NOT NULL");
            entity.HasOne<Customer>().WithMany(customer => customer.Addresses).HasForeignKey(address => address.CustomerId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(address => address.CreatedByUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(address => address.UpdatedByUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<Integration>().WithMany().HasForeignKey(address => address.CreatedByIntegrationId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<Integration>().WithMany().HasForeignKey(address => address.UpdatedByIntegrationId).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<CustomerCreationOperation>(entity =>
        {
            entity.ToTable("CustomerCreationOperations");
            entity.HasKey(operation => operation.Id);
            entity.Property(operation => operation.ActorKind).HasMaxLength(16).IsRequired();
            entity.Property(operation => operation.Operation).HasMaxLength(64).IsRequired();
            entity.Property(operation => operation.IdempotencyKey).HasMaxLength(128).IsRequired();
            entity.Property(operation => operation.RequestFingerprint).HasMaxLength(128).IsRequired();
            entity.Property(operation => operation.TargetCustomerId);
            entity.Property(operation => operation.AddressId);
            entity.Property(operation => operation.CreatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(operation => operation.ExpiresAtUtc).HasColumnType("timestamp with time zone");
            entity.HasIndex(operation => new { operation.ActorKind, operation.ActorId, operation.Operation, operation.TargetCustomerId, operation.IdempotencyKey })
                .HasDatabaseName("UX_CustomerCreationOperations_Scope").IsUnique();
            entity.HasIndex(operation => operation.ExpiresAtUtc)
                .HasDatabaseName("IX_CustomerCreationOperations_ExpiresAtUtc");
        });

        builder.Entity<CommercialGroup>(entity =>
        {
            entity.ToTable("CommercialGroups", table =>
            {
                table.HasCheckConstraint("CK_CommercialGroups_CreatedActor", "((\"CreatedByUserId\" IS NOT NULL AND \"CreatedByIntegrationId\" IS NULL) OR (\"CreatedByUserId\" IS NULL AND \"CreatedByIntegrationId\" IS NOT NULL))");
                table.HasCheckConstraint("CK_CommercialGroups_UpdatedActor", "((\"UpdatedByUserId\" IS NOT NULL AND \"UpdatedByIntegrationId\" IS NULL) OR (\"UpdatedByUserId\" IS NULL AND \"UpdatedByIntegrationId\" IS NOT NULL))");
            });
            entity.HasKey(group => group.Id);
            entity.Property(group => group.Name).HasMaxLength(100).IsRequired();
            entity.Property(group => group.NormalizedName).HasMaxLength(100).IsRequired();
            entity.Property(group => group.Description).HasMaxLength(500);
            entity.Property(group => group.CreatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(group => group.UpdatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(group => group.ConcurrencyToken).IsConcurrencyToken();
            entity.HasIndex(group => group.NormalizedName)
                .HasDatabaseName("UX_CommercialGroups_NormalizedName")
                .IsUnique();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(group => group.CreatedByUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(group => group.UpdatedByUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<Integration>().WithMany().HasForeignKey(group => group.CreatedByIntegrationId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<Integration>().WithMany().HasForeignKey(group => group.UpdatedByIntegrationId).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<CommercialGroupCreationOperation>(entity =>
        {
            entity.ToTable("CommercialGroupCreationOperations");
            entity.HasKey(operation => operation.Id);
            entity.Property(operation => operation.ActorKind).HasMaxLength(16).IsRequired();
            entity.Property(operation => operation.Operation).HasMaxLength(64).IsRequired();
            entity.Property(operation => operation.IdempotencyKey).HasMaxLength(128).IsRequired();
            entity.Property(operation => operation.RequestFingerprint).HasMaxLength(128).IsRequired();
            entity.Property(operation => operation.CreatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(operation => operation.ExpiresAtUtc).HasColumnType("timestamp with time zone");
            entity.HasIndex(operation => new { operation.ActorKind, operation.ActorId, operation.Operation, operation.IdempotencyKey })
                .HasDatabaseName("UX_CommercialGroupCreationOperations_Scope").IsUnique();
            entity.HasIndex(operation => operation.ExpiresAtUtc)
                .HasDatabaseName("IX_CommercialGroupCreationOperations_ExpiresAtUtc");
        });

        builder.Entity<Contact>(entity =>
        {
            entity.ToTable("Contacts", table =>
            {
                table.HasCheckConstraint("CK_Contacts_CreatedActor", "((\"CreatedByUserId\" IS NOT NULL AND \"CreatedByIntegrationId\" IS NULL) OR (\"CreatedByUserId\" IS NULL AND \"CreatedByIntegrationId\" IS NOT NULL))");
                table.HasCheckConstraint("CK_Contacts_UpdatedActor", "((\"UpdatedByUserId\" IS NOT NULL AND \"UpdatedByIntegrationId\" IS NULL) OR (\"UpdatedByUserId\" IS NULL AND \"UpdatedByIntegrationId\" IS NOT NULL))");
            });
            entity.HasKey(contact => contact.Id);
            entity.Property(contact => contact.Name).HasMaxLength(150).IsRequired();
            entity.Property(contact => contact.Role).HasMaxLength(100);
            entity.Property(contact => contact.Email).HasMaxLength(254);
            entity.Property(contact => contact.Phone).HasMaxLength(40);
            entity.Property(contact => contact.CreatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(contact => contact.UpdatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(contact => contact.ConcurrencyToken).IsConcurrencyToken();
            entity.HasAlternateKey(contact => new { contact.Id, contact.CustomerId })
                .HasName("AK_Contacts_Id_CustomerId");
            entity.HasIndex(contact => new { contact.CustomerId, contact.Name, contact.Id })
                .HasDatabaseName("IX_Contacts_CustomerNameId");
            entity.HasIndex(contact => contact.CustomerId).HasDatabaseName("IX_Contacts_CustomerId");
            entity.HasOne<Customer>().WithMany().HasForeignKey(contact => contact.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(contact => contact.CreatedByUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(contact => contact.UpdatedByUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<Integration>().WithMany().HasForeignKey(contact => contact.CreatedByIntegrationId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<Integration>().WithMany().HasForeignKey(contact => contact.UpdatedByIntegrationId).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<Activity>(entity =>
        {
            entity.ToTable("Activities", table =>
            {
                table.HasCheckConstraint("CK_Activities_CreatedActor", "((\"CreatedByUserId\" IS NOT NULL AND \"CreatedByIntegrationId\" IS NULL) OR (\"CreatedByUserId\" IS NULL AND \"CreatedByIntegrationId\" IS NOT NULL))");
                table.HasCheckConstraint("CK_Activities_UpdatedActor", "((\"UpdatedByUserId\" IS NOT NULL AND \"UpdatedByIntegrationId\" IS NULL) OR (\"UpdatedByUserId\" IS NULL AND \"UpdatedByIntegrationId\" IS NOT NULL))");
                table.HasCheckConstraint("CK_Activities_Type", "\"Type\" IN ('VISIT', 'CALL', 'EMAIL', 'MEETING', 'MESSAGE')");
                table.HasCheckConstraint("CK_Activities_Status", "\"Status\" IN ('PLANNED', 'COMPLETED', 'CANCELLED')");
                table.HasCheckConstraint("CK_Activities_CreationOrigin", "\"CreationOrigin\" IN ('STANDARD', 'HUMAN_CONFIRMED_AI_PROPOSAL')");
                table.HasCheckConstraint("CK_Activities_EndsAtAfterStart", "\"EndsAtUtc\" IS NULL OR \"EndsAtUtc\" >= \"StartsAtUtc\"");
                table.HasCheckConstraint("CK_Activities_CoordinatesPair", "((\"Latitude\" IS NULL AND \"Longitude\" IS NULL) OR (\"Latitude\" IS NOT NULL AND \"Longitude\" IS NOT NULL AND \"Latitude\" BETWEEN -90 AND 90 AND \"Longitude\" BETWEEN -180 AND 180))");
            });
            entity.HasKey(activity => activity.Id);
            entity.Property(activity => activity.Title).HasMaxLength(200).IsRequired();
            entity.Property(activity => activity.Type).HasConversion<string>().HasMaxLength(16).IsRequired();
            entity.Property(activity => activity.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            entity.Property(activity => activity.CreationOrigin).HasConversion<string>().HasMaxLength(40)
                .HasDefaultValue(ActivityCreationOrigin.STANDARD).IsRequired();
            entity.Property(activity => activity.StartsAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(activity => activity.EndsAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(activity => activity.Notes).HasMaxLength(20_000);
            entity.Property(activity => activity.Summary).HasMaxLength(2_000);
            entity.Property(activity => activity.Location).HasMaxLength(500);
            entity.Property(activity => activity.Latitude).HasColumnType("numeric(9,6)");
            entity.Property(activity => activity.Longitude).HasColumnType("numeric(9,6)");
            entity.Property(activity => activity.CreatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(activity => activity.UpdatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(activity => activity.ConcurrencyToken).IsConcurrencyToken();
            entity.HasAlternateKey(activity => new { activity.Id, activity.CustomerId })
                .HasName("AK_Activities_Id_CustomerId");
            entity.HasIndex(activity => activity.Status).HasDatabaseName("IX_Activities_Status");
            entity.HasIndex(activity => activity.StartsAtUtc).HasDatabaseName("IX_Activities_StartsAtUtc");
            entity.HasIndex(activity => new { activity.CustomerId, activity.StartsAtUtc, activity.Id })
                .HasDatabaseName("IX_Activities_CustomerTimeline");
            entity.HasIndex(activity => new { activity.StartsAtUtc, activity.Latitude, activity.Longitude })
                .HasDatabaseName("IX_Activities_VisitCoordinates")
                .HasFilter("\"Type\" = 'VISIT' AND \"Latitude\" IS NOT NULL AND \"Longitude\" IS NOT NULL");
            entity.HasOne<Customer>().WithMany().HasForeignKey(activity => activity.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(activity => activity.ResponsibleUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(activity => activity.CreatedByUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(activity => activity.UpdatedByUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<Integration>().WithMany().HasForeignKey(activity => activity.CreatedByIntegrationId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<Integration>().WithMany().HasForeignKey(activity => activity.UpdatedByIntegrationId).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<ActivityContact>(entity =>
        {
            entity.ToTable("ActivityContacts");
            entity.HasKey(link => new { link.ActivityId, link.ContactId });
            entity.Property(link => link.CustomerId).IsRequired();
            entity.HasIndex(link => link.ContactId).HasDatabaseName("IX_ActivityContacts_ContactId");
            entity.HasOne<Activity>().WithMany(activity => activity.Contacts)
                .HasForeignKey(link => new { link.ActivityId, link.CustomerId })
                .HasPrincipalKey(activity => new { activity.Id, activity.CustomerId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Contact>().WithMany()
                .HasForeignKey(link => new { link.ContactId, link.CustomerId })
                .HasPrincipalKey(contact => new { contact.Id, contact.CustomerId })
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Commitment>(entity =>
        {
            entity.ToTable("Commitments", table =>
            {
                table.HasCheckConstraint("CK_Commitments_CreatedActor", "((\"CreatedByUserId\" IS NOT NULL AND \"CreatedByIntegrationId\" IS NULL) OR (\"CreatedByUserId\" IS NULL AND \"CreatedByIntegrationId\" IS NOT NULL))");
                table.HasCheckConstraint("CK_Commitments_UpdatedActor", "((\"UpdatedByUserId\" IS NOT NULL AND \"UpdatedByIntegrationId\" IS NULL) OR (\"UpdatedByUserId\" IS NULL AND \"UpdatedByIntegrationId\" IS NOT NULL))");
                table.HasCheckConstraint("CK_Commitments_Category", "\"Category\" IN ('TASK', 'FOLLOW_UP', 'DELIVERABLE', 'OTHER')");
                table.HasCheckConstraint("CK_Commitments_Status", "\"Status\" IN ('OPEN', 'COMPLETED', 'CANCELLED')");
                table.HasCheckConstraint("CK_Commitments_CreationOrigin", "\"CreationOrigin\" IN ('STANDARD', 'HUMAN_CONFIRMED_AI_PROPOSAL')");
                table.HasCheckConstraint("CK_Commitments_ActivityRequiresCustomer", "\"ActivityId\" IS NULL OR \"CustomerId\" IS NOT NULL");
            });
            entity.HasKey(commitment => commitment.Id);
            entity.Property(commitment => commitment.Description).HasMaxLength(2_000).IsRequired();
            entity.Property(commitment => commitment.Category).HasConversion<string>().HasMaxLength(16).IsRequired();
            entity.Property(commitment => commitment.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            entity.Property(commitment => commitment.CreationOrigin).HasConversion<string>().HasMaxLength(40)
                .HasDefaultValue(CommitmentCreationOrigin.STANDARD).IsRequired();
            entity.Property(commitment => commitment.DueDate).HasColumnType("date");
            entity.Property(commitment => commitment.CreatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(commitment => commitment.UpdatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(commitment => commitment.ConcurrencyToken).IsConcurrencyToken();
            entity.HasIndex(commitment => commitment.Status).HasDatabaseName("IX_Commitments_Status");
            entity.HasIndex(commitment => commitment.Category).HasDatabaseName("IX_Commitments_Category");
            entity.HasIndex(commitment => commitment.AssignedUserId).HasDatabaseName("IX_Commitments_AssignedUserId");
            entity.HasIndex(commitment => commitment.DueDate).HasDatabaseName("IX_Commitments_DueDate");
            entity.HasIndex(commitment => new { commitment.CustomerId, commitment.DueDate, commitment.Id }).HasDatabaseName("IX_Commitments_CustomerDueDateId");
            entity.HasIndex(commitment => new { commitment.ActivityId, commitment.DueDate, commitment.Id }).HasDatabaseName("IX_Commitments_ActivityDueDateId");
            entity.HasOne<Customer>().WithMany().HasForeignKey(commitment => commitment.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Activity>().WithMany()
                .HasForeignKey(commitment => new { commitment.ActivityId, commitment.CustomerId })
                .HasPrincipalKey(activity => new { activity.Id, activity.CustomerId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(commitment => commitment.AssignedUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(commitment => commitment.CreatedByUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(commitment => commitment.UpdatedByUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<Integration>().WithMany().HasForeignKey(commitment => commitment.CreatedByIntegrationId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<Integration>().WithMany().HasForeignKey(commitment => commitment.UpdatedByIntegrationId).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<PrivateNote>(entity =>
        {
            entity.ToTable("PrivateNotes");
            entity.HasKey(note => note.Id);
            entity.Property(note => note.OwnerUserId).IsRequired();
            entity.Property(note => note.CustomerId);
            entity.Property(note => note.Text).HasMaxLength(20_000);
            entity.Property(note => note.CreatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(note => note.UpdatedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(note => note.ConcurrencyToken).IsConcurrencyToken();
            entity.HasIndex(note => new { note.OwnerUserId, note.CreatedAtUtc, note.Id })
                .HasDatabaseName("IX_PrivateNotes_OwnerCreatedId");
            entity.HasIndex(note => note.CustomerId).HasDatabaseName("IX_PrivateNotes_CustomerId");
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(note => note.OwnerUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Customer>().WithMany().HasForeignKey(note => note.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<PrivateNoteAudioClip>(entity =>
        {
            entity.ToTable("PrivateNoteAudioClips", table =>
            {
                table.HasCheckConstraint("CK_PrivateNoteAudioClips_ByteLength_Positive", "\"ByteLength\" > 0");
                table.HasCheckConstraint("CK_PrivateNoteAudioClips_Duration_NonNegative", "\"DurationSeconds\" >= 0");
            });
            entity.HasKey(clip => clip.Id);
            entity.Property(clip => clip.OriginalFileName).HasMaxLength(255).IsRequired();
            entity.Property(clip => clip.ContentType).HasMaxLength(100).IsRequired();
            entity.Property(clip => clip.ByteLength).IsRequired();
            entity.Property(clip => clip.DurationSeconds).IsRequired();
            entity.Property(clip => clip.StorageKey).HasMaxLength(200).IsRequired();
            entity.Property(clip => clip.CreatedAtUtc).HasColumnType("timestamp with time zone").IsRequired();
            entity.Property(clip => clip.RecordedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(clip => clip.ImportedFileModifiedAtUtc).HasColumnType("timestamp with time zone");
            entity.HasIndex(clip => clip.StorageKey).IsUnique().HasDatabaseName("UX_PrivateNoteAudioClips_StorageKey");
            entity.HasIndex(clip => new { clip.PrivateNoteId, clip.CreatedAtUtc, clip.Id })
                .HasDatabaseName("IX_PrivateNoteAudioClips_NoteCreatedId");
            entity.HasOne<PrivateNote>()
                .WithMany(note => note.AudioClips)
                .HasForeignKey(clip => clip.PrivateNoteId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<AiJob>(entity =>
        {
            entity.ToTable("AIJobs", table =>
            {
                table.HasCheckConstraint("CK_AIJobs_Status", "\"Status\" IN ('PENDING', 'PROCESSING', 'COMPLETED', 'FAILED')");
                table.HasCheckConstraint("CK_AIJobs_SourceClipIds_Count", "cardinality(\"SourceClipIds\") BETWEEN 1 AND 12");
                table.HasCheckConstraint("CK_AIJobs_IdempotencyMetadata", "((\"CreationIdempotencyKey\" IS NULL AND \"CreationRequestFingerprint\" IS NULL AND \"CreationIdempotencyExpiresAtUtc\" IS NULL) OR (\"CreationIdempotencyKey\" IS NOT NULL AND \"CreationRequestFingerprint\" IS NOT NULL AND \"CreationIdempotencyExpiresAtUtc\" IS NOT NULL))");
                table.HasCheckConstraint("CK_AIJobs_LeaseState", "((\"Status\" = 'PROCESSING' AND \"LeaseOwnerId\" IS NOT NULL AND \"LeaseExpiresAtUtc\" IS NOT NULL) OR (\"Status\" <> 'PROCESSING' AND \"LeaseOwnerId\" IS NULL AND \"LeaseExpiresAtUtc\" IS NULL))");
                table.HasCheckConstraint("CK_AIJobs_LeaseGeneration", "\"LeaseGeneration\" >= 0");
                table.HasCheckConstraint("CK_AIJobs_AttemptCounters", "\"ExecutionNumber\" >= 1 AND \"AutomaticAttemptsInExecution\" BETWEEN 0 AND 3 AND \"TotalAutomaticAttempts\" >= \"AutomaticAttemptsInExecution\"");
                table.HasCheckConstraint("CK_AIJobs_FailureCode", "\"LastFailureCode\" IS NULL OR \"LastFailureCode\" IN ('provider_failure', 'provider_timeout', 'worker_interrupted', 'source_unavailable', 'source_incompatible', 'owner_inactive', 'partial_result_invalid', 'provider_output_invalid', 'result_too_large', 'provider_rate_limited', 'provider_authentication_failed', 'provider_request_rejected', 'provider_audio_limit_exceeded', 'ai_job_source_duration_exceeded')");
                table.HasCheckConstraint("CK_AIJobs_NextAttemptState", "\"NextAttemptAtUtc\" IS NULL OR \"Status\" = 'PENDING'");
                table.HasCheckConstraint("CK_AIJobs_FailureRecoverability", "\"LastFailureCode\" IS NOT NULL OR \"LastFailureRecoverable\" = FALSE");
            });
            entity.HasKey(job => job.Id);
            entity.Property(job => job.OwnerUserId).IsRequired();
            entity.Property(job => job.PrivateNoteId).IsRequired();
            entity.Property(job => job.SourceClipIds).HasColumnType("uuid[]").IsRequired();
            entity.Property(job => job.SourceFingerprint).HasMaxLength(64).IsRequired();
            entity.Property(job => job.Status).HasMaxLength(16).IsRequired();
            entity.Property(job => job.ExecutionNumber).HasDefaultValue(1L);
            entity.Property(job => job.AutomaticAttemptsInExecution).HasDefaultValue(0);
            entity.Property(job => job.TotalAutomaticAttempts).HasDefaultValue(0L);
            entity.Property(job => job.NextAttemptAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(job => job.LastFailureCode).HasMaxLength(64);
            entity.Property(job => job.LastFailureRecoverable).HasDefaultValue(false);
            entity.Property(job => job.CreationIdempotencyKey).HasMaxLength(128);
            entity.Property(job => job.CreationRequestFingerprint).HasMaxLength(64);
            entity.Property(job => job.CreationIdempotencyExpiresAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(job => job.LeaseOwnerId);
            entity.Property(job => job.LeaseExpiresAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(job => job.LeaseGeneration).HasDefaultValue(0L);
            entity.Property(job => job.ResultJson).HasColumnType("jsonb");
            entity.Property(job => job.CreatedAtUtc).HasColumnType("timestamp with time zone").IsRequired();
            entity.Property(job => job.UpdatedAtUtc).HasColumnType("timestamp with time zone").IsRequired();
            entity.HasIndex(job => new { job.OwnerUserId, job.CreatedAtUtc, job.Id })
                .HasDatabaseName("IX_AIJobs_OwnerCreatedId");
            entity.HasIndex(job => job.PrivateNoteId)
                .HasDatabaseName("IX_AIJobs_PrivateNoteId");
            entity.HasIndex(job => new { job.OwnerUserId, job.CreationIdempotencyKey })
                .HasDatabaseName("UX_AIJobs_OwnerCreationIdempotency")
                .HasFilter("\"CreationIdempotencyKey\" IS NOT NULL")
                .IsUnique();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(job => job.OwnerUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PrivateNote>().WithMany().HasForeignKey(job => job.PrivateNoteId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<AiProposal>(entity =>
        {
            entity.ToTable("AIProposals", table =>
            {
                table.HasCheckConstraint("CK_AIProposals_State", "\"State\" IN ('DRAFT', 'DISCARDED', 'CONFIRMED')");
                table.HasCheckConstraint("CK_AIProposals_SchemaVersions", "\"ProposalSchemaVersion\" IN (1, 2) AND \"ResultSchemaVersion\" IN (1, 2, 3) AND \"ExtractionSchemaVersion\" IN (1, 2, 3)");
                table.HasCheckConstraint("CK_AIProposals_CreationIdempotencyMetadata", "((\"CreationIdempotencyKey\" IS NULL AND \"CreationRequestFingerprint\" IS NULL AND \"CreationIdempotencyExpiresAtUtc\" IS NULL) OR (\"CreationIdempotencyKey\" IS NOT NULL AND \"CreationRequestFingerprint\" IS NOT NULL AND \"CreationIdempotencyExpiresAtUtc\" IS NOT NULL))");
                table.HasCheckConstraint("CK_AIProposals_ConfirmationMetadata", "((\"State\" = 'CONFIRMED' AND \"ConfirmationIdempotencyKey\" IS NOT NULL AND \"ConfirmationRequestFingerprint\" IS NOT NULL AND \"ConfirmationReceiptJson\" IS NOT NULL AND \"ConfirmedAtUtc\" IS NOT NULL AND \"ConfirmedByUserId\" IS NOT NULL) OR (\"State\" <> 'CONFIRMED' AND \"ConfirmationIdempotencyKey\" IS NULL AND \"ConfirmationRequestFingerprint\" IS NULL AND \"ConfirmationReceiptJson\" IS NULL AND \"ConfirmedAtUtc\" IS NULL AND \"ConfirmedByUserId\" IS NULL))");
                table.HasCheckConstraint("CK_AIProposals_DiscardedState", "((\"State\" = 'DISCARDED' AND \"DiscardedAtUtc\" IS NOT NULL) OR (\"State\" <> 'DISCARDED' AND \"DiscardedAtUtc\" IS NULL))");
            });
            entity.HasKey(proposal => proposal.Id);
            entity.Property(proposal => proposal.OwnerUserId).IsRequired();
            entity.Property(proposal => proposal.AiJobId).IsRequired();
            entity.Property(proposal => proposal.ProposalSchemaVersion).HasDefaultValue(AiProposal.CurrentSchemaVersion).IsRequired();
            entity.Property(proposal => proposal.ResultSchemaVersion).IsRequired();
            entity.Property(proposal => proposal.ExtractionSchemaVersion).IsRequired();
            entity.Property(proposal => proposal.SourceItemIdsJson).HasColumnType("jsonb").IsRequired();
            entity.Property(proposal => proposal.DraftJson).HasColumnType("jsonb").IsRequired();
            entity.Property(proposal => proposal.State).HasMaxLength(16).IsRequired();
            entity.Property(proposal => proposal.CreationIdempotencyKey).HasMaxLength(128);
            entity.Property(proposal => proposal.CreationRequestFingerprint).HasMaxLength(64);
            entity.Property(proposal => proposal.CreationIdempotencyExpiresAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(proposal => proposal.ConfirmationIdempotencyKey).HasMaxLength(128);
            entity.Property(proposal => proposal.ConfirmationRequestFingerprint).HasMaxLength(64);
            entity.Property(proposal => proposal.ConfirmationReceiptJson).HasColumnType("jsonb");
            entity.Property(proposal => proposal.DiscardedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(proposal => proposal.ConfirmedAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(proposal => proposal.CreatedAtUtc).HasColumnType("timestamp with time zone").IsRequired();
            entity.Property(proposal => proposal.UpdatedAtUtc).HasColumnType("timestamp with time zone").IsRequired();
            entity.Property(proposal => proposal.ConcurrencyToken).IsConcurrencyToken();
            entity.HasIndex(proposal => proposal.AiJobId).IsUnique().HasDatabaseName("UX_AIProposals_AiJobId");
            entity.HasIndex(proposal => new { proposal.OwnerUserId, proposal.State, proposal.UpdatedAtUtc, proposal.Id })
                .HasDatabaseName("IX_AIProposals_OwnerStateUpdatedId");
            entity.HasIndex(proposal => new { proposal.OwnerUserId, proposal.CreationIdempotencyKey })
                .HasDatabaseName("UX_AIProposals_OwnerCreateIdempotency")
                .HasFilter("\"CreationIdempotencyKey\" IS NOT NULL")
                .IsUnique();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(proposal => proposal.OwnerUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<AiJob>().WithMany().HasForeignKey(proposal => proposal.AiJobId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(proposal => proposal.ConfirmedByUserId).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<DemoDataSeedRecord>(entity =>
        {
            entity.ToTable("DemoDataSeedRecords", table =>
            {
                table.HasCheckConstraint("CK_DemoDataSeedRecords_Version", "\"Version\" IN ('demo-v1', 'demo-v2')");
                table.HasCheckConstraint("CK_DemoDataSeedRecords_Counts",
                    "\"GroupCount\" >= 0 AND \"CustomerCount\" >= 0 AND \"ContactCount\" >= 0 AND \"ActivityCount\" >= 0 AND \"CommitmentCount\" >= 0");
            });
            entity.HasKey(record => record.Version);
            entity.Property(record => record.Version).HasMaxLength(32).IsRequired();
            entity.Property(record => record.IdempotencyKey).HasMaxLength(128).IsRequired();
            entity.Property(record => record.RequestFingerprint).HasMaxLength(128).IsRequired();
            entity.Property(record => record.SeededAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(record => record.GroupCount).IsRequired();
            entity.Property(record => record.CustomerCount).IsRequired();
            entity.Property(record => record.ContactCount).IsRequired();
            entity.Property(record => record.ActivityCount).IsRequired();
            entity.Property(record => record.CommitmentCount).IsRequired();
            entity.Property(record => record.ActivityTypeCountsJson).HasColumnType("jsonb").IsRequired();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(record => record.SeededByUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<CustomerDeletionAudit>(entity =>
        {
            entity.ToTable("CustomerDeletionAudits");
            entity.HasKey(audit => audit.CustomerId);
            entity.Property(audit => audit.LegalName).HasMaxLength(100).IsRequired();
            entity.Property(audit => audit.DeletedAtUtc).HasColumnType("timestamp with time zone");
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(audit => audit.DeletedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });
    }
}
