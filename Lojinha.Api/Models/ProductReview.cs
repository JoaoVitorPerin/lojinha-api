namespace Lojinha.Api.Models;

/// <summary>Avaliação de um produto por um cliente que o comprou e recebeu.</summary>
public sealed class ProductReview
{
    /// <summary>UUID v7: a ordem dos Ids é a ordem de criação.</summary>
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public Guid ProductId { get; set; }

    public Guid UserId { get; set; }

    public short Rating { get; set; }

    public string Title { get; set; } = string.Empty;

    public string? Comment { get; set; }

    /// <summary>Primeiro nome na época; nulo quando o cliente preferiu não se identificar.</summary>
    public string? AuthorName { get; set; }

    /// <summary>Retirada da página do produto pelo lojista; também deixa de contar na média.</summary>
    public bool IsHidden { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
