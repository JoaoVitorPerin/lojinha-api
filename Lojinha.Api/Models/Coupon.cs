using System.Linq.Expressions;

namespace Lojinha.Api.Models;

/// <summary>Cupom de uma loja: porcentagem, valor fixo ou só um benefício descrito, como um brinde.</summary>
public sealed class Coupon
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    /// <summary>Sempre em maiúsculas; o cliente pode digitar de qualquer jeito.</summary>
    public string Code { get; set; } = string.Empty;

    public short? PercentOff { get; set; }

    public int? CentsOff { get; set; }

    public string? Description { get; set; }

    public int? MinimumCents { get; set; }

    /// <summary>Total de pedidos que podem usá-lo, somando todos os clientes; nulo não limita.</summary>
    public int? MaxUses { get; set; }

    public int Uses { get; set; }

    /// <summary>Último dia em que vale, no horário de Brasília.</summary>
    public DateOnly? ValidUntil { get; set; }

    public bool IsActive { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public static string NormalizeCode(string code) => code.Trim().ToUpperInvariant();

    /// <summary>Ativo, dentro da validade e com usos sobrando.</summary>
    public static Expression<Func<Coupon, bool>> IsUsable()
    {
        // O Brasil não tem mais horário de verão, então a diferença para Brasília é fixa.
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3));
        return coupon => coupon.IsActive
            && (coupon.ValidUntil == null || coupon.ValidUntil >= today)
            && (coupon.MaxUses == null || coupon.Uses < coupon.MaxUses);
    }

    /// <summary>Desconto sobre o total dos produtos, sem os centavos quebrados e nunca maior que ele.</summary>
    public long DiscountFor(long totalCents) => PercentOff is { } percent
        ? totalCents * percent / 100
        : Math.Min(CentsOff ?? 0, totalCents);
}
