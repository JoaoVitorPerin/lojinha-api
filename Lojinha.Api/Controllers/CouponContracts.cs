using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using Lojinha.Api.Models;

namespace Lojinha.Api.Controllers;

public sealed partial class SaveCouponRequest : IValidatableObject
{
    private const int MaxCents = 99_999_999;

    [Required(ErrorMessage = "Informe o código do cupom.")]
    public string Codigo { get; init; } = string.Empty;

    [Range(1, 100, ErrorMessage = "A porcentagem deve ficar entre 1 e 100.")]
    public short? Percentual { get; init; }

    [Range(1, MaxCents, ErrorMessage = "O valor do desconto é inválido.")]
    public int? ValorCentavos { get; init; }

    /// <summary>Obrigatória quando o cupom não dá desconto, pois diz o que o cliente ganha.</summary>
    [StringLength(150, ErrorMessage = "A descrição deve ter até 150 caracteres.")]
    public string? Descricao { get; init; }

    [Range(1, MaxCents, ErrorMessage = "O valor mínimo da compra é inválido.")]
    public int? MinimoCentavos { get; init; }

    [Range(1, 1_000_000, ErrorMessage = "O limite de usos deve ficar entre 1 e 1000000.")]
    public int? LimiteUsos { get; init; }

    public DateOnly? ValidoAte { get; init; }

    public bool Ativo { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!CodePattern().IsMatch(Coupon.NormalizeCode(Codigo)))
        {
            yield return new ValidationResult(
                "O código deve ter de 3 a 30 letras sem acento, números, hífen ou sublinhado.", [nameof(Codigo)]);
        }

        if (Percentual is not null && ValorCentavos is not null)
        {
            yield return new ValidationResult(
                "Escolha porcentagem ou valor fixo, não os dois.", [nameof(Percentual)]);
        }

        if (Percentual is null && ValorCentavos is null && string.IsNullOrWhiteSpace(Descricao))
        {
            yield return new ValidationResult(
                "Descreva o que o cliente ganha com o cupom sem desconto.", [nameof(Descricao)]);
        }

        if (Descricao?.Any(char.IsControl) == true)
        {
            yield return new ValidationResult("A descrição contém caracteres inválidos.", [nameof(Descricao)]);
        }
    }

    [GeneratedRegex(@"\A[A-Z0-9][A-Z0-9_-]{2,29}\z")]
    private static partial Regex CodePattern();
}

/// <summary>O que o carrinho precisa para mostrar o desconto; quem o calcula de verdade é o pedido.</summary>
public sealed record CouponResponse(
    string Codigo,
    int? Percentual,
    int? ValorCentavos,
    string? Descricao,
    int? MinimoCentavos)
{
    public static CouponResponse From(Coupon coupon) => new(
        coupon.Code, coupon.PercentOff, coupon.CentsOff, coupon.Description, coupon.MinimumCents);
}

public sealed record AdminCouponResponse(
    Guid Id,
    CouponResponse Cupom,
    int? LimiteUsos,
    int Usos,
    DateOnly? ValidoAte,
    bool Ativo)
{
    public static AdminCouponResponse From(Coupon coupon) => new(
        coupon.Id,
        CouponResponse.From(coupon),
        coupon.MaxUses,
        coupon.Uses,
        coupon.ValidUntil,
        coupon.IsActive);
}
