using System.ComponentModel.DataAnnotations;
using Lojinha.Api.Models;

namespace Lojinha.Api.Controllers;

public sealed class CreateOrderRequest : IValidatableObject
{
    private const int MaxItems = 100;

    /// <summary>Identifica a tentativa de compra; reenviá-la devolve o pedido já criado.</summary>
    [Required(ErrorMessage = "Informe a chave do pedido.")]
    public Guid? Chave { get; init; }

    [Required(ErrorMessage = "Selecione o endereço de entrega.")]
    public Guid? EnderecoId { get; init; }

    [StringLength(30, ErrorMessage = "Cupom inválido.")]
    public string? Cupom { get; init; }

    /// <summary>Total exibido ao cliente, já com o desconto, só para comparação; quem calcula o valor é a API.</summary>
    [Required(ErrorMessage = "Informe o total exibido.")]
    public long? TotalCentavos { get; init; }

    [Required(ErrorMessage = "Informe os itens do pedido.")]
    public IReadOnlyList<CreateOrderItemRequest> Itens { get; init; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Itens is not { Count: > 0 and <= MaxItems } || Itens.Any(item => item is null))
        {
            yield return new ValidationResult($"O pedido deve ter de 1 a {MaxItems} itens.", [nameof(Itens)]);
        }
        else if (Itens.DistinctBy(item => (item.ProdutoId, item.Tamanho)).Count() != Itens.Count)
        {
            yield return new ValidationResult("O mesmo item aparece duas vezes no pedido.", [nameof(Itens)]);
        }
    }
}

public sealed class CreateOrderItemRequest
{
    [Required(ErrorMessage = "Informe o produto.")]
    public Guid? ProdutoId { get; init; }

    [StringLength(20, MinimumLength = 1, ErrorMessage = "Tamanho inválido.")]
    public string? Tamanho { get; init; }

    [Range(1, 99, ErrorMessage = "A quantidade de cada item deve ficar entre 1 e 99.")]
    public int Quantidade { get; init; }
}

public sealed class ChangeOrderStatusRequest
{
    [Required(ErrorMessage = "Informe a nova situação do pedido.")]
    [AllowedValues(
        OrderStatus.Confirmed, OrderStatus.Delivered, OrderStatus.Canceled,
        ErrorMessage = "Situação do pedido inválida.")]
    public string Status { get; init; } = string.Empty;
}

public sealed class OrderFilter
{
    [AllowedValues(
        null, OrderStatus.Pending, OrderStatus.Confirmed, OrderStatus.Delivered, OrderStatus.Canceled,
        ErrorMessage = "Situação do pedido inválida.")]
    public string? Status { get; init; }

    public DateTimeOffset? Desde { get; init; }

    /// <summary>Número do pedido, parte do nome de um produto ou, no painel, do cliente.</summary>
    [StringLength(100, ErrorMessage = "A busca deve ter até 100 caracteres.")]
    public string? Q { get; init; }

    /// <summary>Número do último pedido já exibido, para trazer os anteriores a ele.</summary>
    public int? Antes { get; init; }

    [Range(1, 50)]
    public int Tamanho { get; init; } = 20;
}

public sealed record OrderPageResponse(IReadOnlyList<OrderResponse> Itens, bool TemMais);

/// <param name="UltimoNumero">Número do pedido mais recente; zero se a loja ainda não tem pedidos.</param>
/// <param name="Aguardando">Quantos pedidos ainda esperam uma ação da loja.</param>
public sealed record OrderSummaryResponse(int UltimoNumero, int Aguardando);

/// <param name="TotalCentavos">O que o cliente paga pelos produtos, já com o desconto.</param>
/// <param name="Cupom">Nulo quando nenhum foi usado.</param>
/// <param name="Cliente">Só no painel da loja.</param>
public sealed record OrderResponse(
    Guid Id,
    int Numero,
    string Status,
    DateTimeOffset CriadoEm,
    IReadOnlyList<OrderItemResponse> Itens,
    OrderAddress Endereco,
    long TotalProdutosCentavos,
    long DescontoCentavos,
    long TotalCentavos,
    OrderCouponResponse? Cupom,
    OrderCustomerResponse? Cliente);

public sealed record OrderItemResponse(
    Guid? ProdutoId,
    string Nome,
    string? Tamanho,
    int PrecoCentavos,
    int Quantidade,
    string? ImagemUrl);

public sealed record OrderCouponResponse(string Codigo, string? Descricao);

public sealed record OrderCustomerResponse(string Nome, string Telefone);

public sealed record OrderAddress(
    string Identificacao,
    string Cep,
    string Logradouro,
    string Numero,
    string Complemento,
    string Referencia,
    string Bairro,
    string Cidade,
    string Uf)
{
    public static OrderAddress From(TenantAddress address) => new(
        address.Label,
        address.PostalCode,
        address.Street,
        address.Number,
        address.Complement,
        address.Reference,
        address.Neighborhood,
        address.City,
        address.State);
}
