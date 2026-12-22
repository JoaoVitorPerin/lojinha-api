using Lojinha.Api.Models;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Lojinha.Api.Data;

public sealed class AuthDbContext(DbContextOptions<AuthDbContext> options)
    : IdentityUserContext<TenantUser, Guid>(options)
{
    public DbSet<TenantRecord> Tenants => Set<TenantRecord>();

    public DbSet<RefreshSession> RefreshSessions => Set<RefreshSession>();

    public DbSet<TenantAddress> TenantAddresses => Set<TenantAddress>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<TenantRecord>(entity =>
        {
            entity.ToTable("tenants", table => table.ExcludeFromMigrations());
            entity.HasNoKey();
            entity.Property(tenant => tenant.Id).HasColumnName("id");
            entity.Property(tenant => tenant.Slug).HasColumnName("slug");
            entity.Property(tenant => tenant.Name).HasColumnName("name");
            entity.Property(tenant => tenant.CreatedAt).HasColumnName("created_at");
        });

        builder.Entity<TenantUser>(entity =>
        {
            entity.Property(user => user.FullName).HasMaxLength(100).IsRequired();
            entity.Property(user => user.Cpf).HasMaxLength(14);
            entity.Property(user => user.ReferralCode).HasMaxLength(100);
            entity.Property(user => user.CreatedAt).IsRequired();
            entity.HasAlternateKey(user => new { user.Id, user.TenantId });
            entity.HasIndex(user => new { user.TenantId, user.NormalizedEmail })
                .IsUnique()
                .HasDatabaseName("ux_aspnetusers_tenant_email");
            entity.HasIndex(user => new { user.TenantId, user.Cpf })
                .IsUnique()
                .HasFilter("\"Cpf\" IS NOT NULL")
                .HasDatabaseName("ux_aspnetusers_tenant_cpf");
        });

        builder.Entity<RefreshSession>(entity =>
        {
            entity.ToTable("RefreshTokens");
            entity.HasKey(session => session.Id);
            entity.Property(session => session.TokenHash).HasMaxLength(64).IsRequired();
            entity.HasIndex(session => session.TokenHash).IsUnique();
            entity.HasIndex(session => new { session.UserId, session.TenantId });
            entity.HasOne(session => session.User)
                .WithMany()
                .HasForeignKey(session => session.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<TenantAddress>(entity =>
        {
            entity.ToTable("TenantAddresses");
            entity.HasKey(address => address.Id);
            entity.Property(address => address.Label).HasMaxLength(50).IsRequired();
            entity.Property(address => address.PostalCode).HasMaxLength(9).IsRequired();
            entity.Property(address => address.Street).HasMaxLength(200).IsRequired();
            entity.Property(address => address.Number).HasMaxLength(30).IsRequired();
            entity.Property(address => address.Complement).HasMaxLength(100).IsRequired();
            entity.Property(address => address.Reference).HasMaxLength(150).IsRequired();
            entity.Property(address => address.Neighborhood).HasMaxLength(100).IsRequired();
            entity.Property(address => address.City).HasMaxLength(100).IsRequired();
            entity.Property(address => address.State).HasMaxLength(2).IsRequired();
            entity.Property(address => address.CreatedAt).IsRequired();
            entity.HasIndex(address => new { address.TenantId, address.UserId })
                .IsUnique()
                .HasFilter("\"IsPreferred\" = true")
                .HasDatabaseName("ux_tenantaddresses_preferred");
            entity.HasOne<TenantUser>()
                .WithMany()
                .HasForeignKey(address => new { address.UserId, address.TenantId })
                .HasPrincipalKey(user => new { user.Id, user.TenantId })
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
