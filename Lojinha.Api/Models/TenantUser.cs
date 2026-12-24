using Microsoft.AspNetCore.Identity;

namespace Lojinha.Api.Models;

public sealed class TenantUser : IdentityUser<Guid>
{
    public Guid TenantId { get; set; }

    public string FullName { get; set; } = string.Empty;

    public string? Cpf { get; set; }

    public bool ReceiveOffers { get; set; }

    public string? ReferralCode { get; set; }

    public bool IsAdmin { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class TenantRecord
{
    public Guid Id { get; set; }

    public string Slug { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string WhatsApp { get; set; } = string.Empty;

    public string? LogoUrl { get; set; }

    public string? FaviconUrl { get; set; }

    public string PrimaryColor { get; set; } = string.Empty;

    public string BackgroundColor { get; set; } = string.Empty;

    public string TextColor { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Preenchido pela conta master ao suspender a loja; nulo enquanto ela está ativa.</summary>
    public DateTimeOffset? SuspendedAt { get; set; }
}

/// <summary>Conta que administra a plataforma. Não pertence a nenhuma loja.</summary>
public sealed class PlatformAdmin
{
    public Guid Id { get; set; }

    public string Email { get; set; } = string.Empty;

    public string PasswordHash { get; set; } = string.Empty;

    public Guid SecurityStamp { get; set; }

    public int AccessFailedCount { get; set; }

    public DateTimeOffset? LockoutEnd { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class RefreshSession
{
    public Guid Id { get; set; }

    public string TokenHash { get; set; } = string.Empty;

    public Guid UserId { get; set; }

    public Guid TenantId { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    public bool IsAdmin { get; set; }

    public TenantUser User { get; set; } = null!;
}

public sealed class Category
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Slug { get; set; } = string.Empty;

    public short? MenuPosition { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class Product
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public Guid? CategoryId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    public int PriceCents { get; set; }

    public int? DiscountPriceCents { get; set; }

    /// <summary>Endereço externo anterior ao Storage; usado só enquanto não houver imagens enviadas.</summary>
    public string? ImageUrl { get; set; }

    public List<ProductImage> Images { get; set; } = [];

    /// <summary>Vestuário é vendido por tamanho, com a quantidade controlada em <see cref="Sizes"/>.</summary>
    public bool IsClothing { get; set; }

    public List<ProductSize> Sizes { get; set; } = [];

    /// <summary>Quantidade disponível; nula no vestuário e nos produtos sem controle de estoque.</summary>
    public int? Stock { get; set; }

    public bool IsActive { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ProductSize
{
    public Guid ProductId { get; set; }

    public string Name { get; set; } = string.Empty;

    public short Position { get; set; }

    public int Stock { get; set; }
}

public sealed class TenantHome
{
    public Guid TenantId { get; set; }

    public string Content { get; set; } = string.Empty;

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Imagem enviada pelo lojista, usada em um produto, em um banner da página inicial ou como logo ou favicon.</summary>
public sealed class ProductImage
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public Guid? ProductId { get; set; }

    public Guid? HomeTenantId { get; set; }

    /// <summary>Preenchido enquanto a imagem é o logo ou o favicon da loja.</summary>
    public Guid? StoreTenantId { get; set; }

    public short Position { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? DiscardedAt { get; set; }

    public string FullPath => $"{TenantId}/{Id}.webp";

    public string ThumbnailPath => $"{TenantId}/{Id}-mini.webp";
}

public sealed class TenantAddress
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public Guid UserId { get; set; }

    public string Label { get; set; } = string.Empty;

    public string PostalCode { get; set; } = string.Empty;

    public string Street { get; set; } = string.Empty;

    public string Number { get; set; } = string.Empty;

    public string Complement { get; set; } = string.Empty;

    public string Reference { get; set; } = string.Empty;

    public string Neighborhood { get; set; } = string.Empty;

    public string City { get; set; } = string.Empty;

    public string State { get; set; } = string.Empty;

    public bool IsPreferred { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
