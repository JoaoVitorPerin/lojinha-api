using Lojinha.Api.Models;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Lojinha.Api.Data;

public sealed class AuthDbContext(DbContextOptions<AuthDbContext> options)
    : IdentityUserContext<TenantUser, Guid>(options)
{
    public DbSet<TenantRecord> Tenants => Set<TenantRecord>();

    public DbSet<PlatformAdmin> PlatformAdmins => Set<PlatformAdmin>();

    public DbSet<RefreshSession> RefreshSessions => Set<RefreshSession>();

    public DbSet<TenantAddress> TenantAddresses => Set<TenantAddress>();

    public DbSet<Product> Products => Set<Product>();

    public DbSet<ProductImage> ProductImages => Set<ProductImage>();

    public DbSet<ProductSize> ProductSizes => Set<ProductSize>();

    public DbSet<Order> Orders => Set<Order>();

    public DbSet<Coupon> Coupons => Set<Coupon>();

    public DbSet<ProductReview> ProductReviews => Set<ProductReview>();

    public DbSet<TenantHome> TenantHomes => Set<TenantHome>();

    public DbSet<Category> Categories => Set<Category>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<TenantRecord>(entity =>
        {
            entity.ToTable("tenants", table => table.ExcludeFromMigrations());
            entity.HasKey(tenant => tenant.Id);
            entity.Property(tenant => tenant.Id).HasColumnName("id");
            entity.Property(tenant => tenant.Slug).HasColumnName("slug");
            entity.Property(tenant => tenant.Name).HasColumnName("name");
            entity.Property(tenant => tenant.WhatsApp).HasColumnName("whatsapp");
            entity.Property(tenant => tenant.LogoUrl).HasColumnName("logo_url");
            entity.Property(tenant => tenant.FaviconUrl).HasColumnName("favicon_url");
            entity.Property(tenant => tenant.PrimaryColor).HasColumnName("primary_color");
            entity.Property(tenant => tenant.BackgroundColor).HasColumnName("background_color");
            entity.Property(tenant => tenant.TextColor).HasColumnName("text_color");
            entity.Property(tenant => tenant.CreatedAt).HasColumnName("created_at");
            entity.Property(tenant => tenant.SuspendedAt).HasColumnName("suspended_at");
        });

        builder.Entity<PlatformAdmin>(entity =>
        {
            entity.ToTable("PlatformAdmins");
            entity.HasKey(admin => admin.Id);
            entity.Property(admin => admin.Email).HasMaxLength(254).IsRequired();
            entity.HasIndex(admin => admin.Email).IsUnique();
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

        builder.Entity<Category>(entity =>
        {
            entity.ToTable("Categories");
            entity.HasKey(category => category.Id);
            entity.Property(category => category.Name).HasMaxLength(40).IsRequired();
            entity.Property(category => category.Slug).HasMaxLength(40).IsRequired();
            entity.HasIndex(category => new { category.TenantId, category.Slug })
                .IsUnique()
                .HasDatabaseName("ux_categories_tenant_slug");
            entity.HasIndex(category => new { category.TenantId, category.MenuPosition })
                .IsUnique()
                .HasFilter("\"MenuPosition\" is not null")
                .HasDatabaseName("ux_categories_tenant_menu_position");
        });

        builder.Entity<Product>(entity =>
        {
            entity.ToTable("Products");
            entity.HasKey(product => product.Id);
            entity.Property(product => product.Name).HasMaxLength(120).IsRequired();
            entity.Property(product => product.Description).HasMaxLength(2000);
            entity.Property(product => product.ImageUrl).HasMaxLength(500);
            entity.HasIndex(product => new { product.TenantId, product.CreatedAt });
            entity.HasOne<Category>()
                .WithMany()
                .HasForeignKey(product => product.CategoryId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<ProductSize>(entity =>
        {
            entity.ToTable("ProductSizes");
            entity.HasKey(size => new { size.ProductId, size.Name });
            entity.Property(size => size.Name).HasMaxLength(20);
            entity.HasOne<Product>()
                .WithMany(product => product.Sizes)
                .HasForeignKey(size => size.ProductId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Order>(entity =>
        {
            entity.ToTable("Orders");
            entity.HasKey(order => order.Id);
            entity.Property(order => order.Id).ValueGeneratedNever();
            entity.Property(order => order.Status).HasMaxLength(20).IsRequired();
            entity.Property(order => order.CustomerName).HasMaxLength(100).IsRequired();
            entity.Property(order => order.CustomerPhone).HasMaxLength(30).IsRequired();
            entity.Property(order => order.Address).HasColumnType("jsonb").IsRequired();
            entity.Property(order => order.CouponCode).HasMaxLength(30);
            entity.Property(order => order.CouponDescription).HasMaxLength(150);
            entity.HasOne<Coupon>()
                .WithMany()
                .HasForeignKey(order => order.CouponId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasIndex(order => new { order.TenantId, order.Number }).IsUnique();
            entity.HasIndex(order => new { order.UserId, order.Number });
            entity.HasIndex(order => new { order.UserId, order.RequestKey }).IsUnique();
            entity.HasMany(order => order.Items)
                .WithOne()
                .HasForeignKey(item => item.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<OrderItem>(entity =>
        {
            entity.ToTable("OrderItems");
            entity.HasKey(item => new { item.OrderId, item.Position });
            entity.Property(item => item.Position).ValueGeneratedNever();
            entity.Property(item => item.ProductName).HasMaxLength(120).IsRequired();
            entity.Property(item => item.SizeName).HasMaxLength(20);
            entity.HasOne<Product>()
                .WithMany()
                .HasForeignKey(item => item.ProductId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<Coupon>(entity =>
        {
            entity.ToTable("Coupons");
            entity.HasKey(coupon => coupon.Id);
            entity.Property(coupon => coupon.Id).ValueGeneratedNever();
            entity.Property(coupon => coupon.Code).HasMaxLength(30).IsRequired();
            entity.Property(coupon => coupon.Description).HasMaxLength(150);
            entity.HasIndex(coupon => new { coupon.TenantId, coupon.Code })
                .IsUnique()
                .HasDatabaseName("UX_Coupons_TenantId_Code");
        });

        builder.Entity<ProductReview>(entity =>
        {
            entity.ToTable("ProductReviews");
            entity.HasKey(review => review.Id);
            entity.Property(review => review.Id).ValueGeneratedNever();
            entity.Property(review => review.Title).HasMaxLength(100).IsRequired();
            entity.Property(review => review.Comment).HasMaxLength(1000);
            entity.Property(review => review.AuthorName).HasMaxLength(50);
            entity.HasIndex(review => new { review.UserId, review.ProductId })
                .IsUnique()
                .HasDatabaseName("UX_ProductReviews_UserId_ProductId");
            entity.HasIndex(review => new { review.TenantId, review.Id });
            entity.HasOne<Product>()
                .WithMany()
                .HasForeignKey(review => review.ProductId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<TenantHome>(entity =>
        {
            entity.ToTable("TenantHomes");
            entity.HasKey(home => home.TenantId);
            entity.Property(home => home.TenantId).ValueGeneratedNever();
            entity.Property(home => home.Content).HasColumnType("jsonb").IsRequired();
        });

        builder.Entity<ProductImage>(entity =>
        {
            entity.ToTable("ProductImages");
            entity.HasKey(image => image.Id);
            // O Id é definido pela aplicação, pois também dá nome ao arquivo.
            entity.Property(image => image.Id).ValueGeneratedNever();
            entity.HasIndex(image => new { image.ProductId, image.Position });
            entity.HasOne<Product>()
                .WithMany(product => product.Images)
                .HasForeignKey(image => image.ProductId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<TenantHome>()
                .WithMany()
                .HasForeignKey(image => image.HomeTenantId)
                .OnDelete(DeleteBehavior.SetNull);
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
