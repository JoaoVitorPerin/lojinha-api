using System.ComponentModel.DataAnnotations;
using Lojinha.Api.Models;

namespace Lojinha.Api.Controllers;

public sealed class CreateReviewRequest : IValidatableObject
{
    [Required(ErrorMessage = "Informe o produto.")]
    public Guid? ProdutoId { get; init; }

    [Range(1, 5, ErrorMessage = "Escolha uma nota de 1 a 5.")]
    public int Nota { get; init; }

    [Required(ErrorMessage = "Informe um título para sua avaliação.")]
    [StringLength(100, ErrorMessage = "O título deve ter até 100 caracteres.")]
    public string Titulo { get; init; } = string.Empty;

    [StringLength(1000, ErrorMessage = "O comentário deve ter até 1000 caracteres.")]
    public string? Comentario { get; init; }

    /// <summary>Se verdadeiro, nem o primeiro nome do cliente é guardado na avaliação.</summary>
    public bool Anonimo { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Titulo.Any(char.IsControl)
            || Comentario?.Any(character => char.IsControl(character) && character is not ('\n' or '\r' or '\t')) == true)
        {
            yield return new ValidationResult("O texto contém caracteres inválidos.", [nameof(Titulo)]);
        }
    }
}

public sealed class ReviewVisibilityRequest
{
    [Required(ErrorMessage = "Informe se a avaliação fica oculta.")]
    public bool? Oculta { get; init; }
}

public sealed class ReviewPageFilter
{
    /// <summary>Id da última avaliação já exibida, para trazer as anteriores a ela.</summary>
    public Guid? Antes { get; init; }

    [Range(1, 50)]
    public int Tamanho { get; init; } = 10;
}

/// <param name="Autor">Nulo quando o cliente preferiu não se identificar.</param>
public sealed record ReviewResponse(
    Guid Id,
    string? Autor,
    int Nota,
    DateTimeOffset Data,
    string Titulo,
    string? Comentario)
{
    public static ReviewResponse From(ProductReview review) => new(
        review.Id, review.AuthorName, review.Rating, review.CreatedAt, review.Title, review.Comment);
}

/// <param name="Media">Média de todas as avaliações visíveis, com uma casa; nula se não houver nenhuma.</param>
public sealed record ProductReviewsResponse(
    IReadOnlyList<ReviewResponse> Itens,
    bool TemMais,
    int Total,
    double? Media);

/// <param name="Avaliados">Quantos produtos o cliente já avaliou nesta loja.</param>
public sealed record PendingReviewsResponse(IReadOnlyList<PendingReviewResponse> Pendentes, int Avaliados);

/// <param name="PedidoNumero">Pedido entregue mais recente com o produto.</param>
public sealed record PendingReviewResponse(
    Guid ProdutoId,
    string Nome,
    string? ImagemUrl,
    int PedidoNumero,
    DateTimeOffset CompradoEm);

public sealed record AdminReviewPageResponse(IReadOnlyList<AdminReviewResponse> Itens, bool TemMais);

public sealed record AdminReviewResponse(
    Guid ProdutoId,
    string ProdutoNome,
    bool Oculta,
    ReviewResponse Avaliacao);
