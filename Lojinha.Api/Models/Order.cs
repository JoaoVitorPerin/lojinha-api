namespace Lojinha.Api.Models;

/// <summary>Pedido de um cliente. Preços, nomes e endereço são cópias do momento da compra.</summary>
public sealed class Order
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public Guid UserId { get; set; }

    /// <summary>Sequencial dentro da loja; é o número que cliente e lojista usam na conversa.</summary>
    public int Number { get; set; }

    /// <summary>Gerada pelo navegador a cada tentativa de compra, para o reenvio não duplicar o pedido.</summary>
    public Guid RequestKey { get; set; }

    public string Status { get; set; } = OrderStatus.Pending;

    public string CustomerName { get; set; } = string.Empty;

    public string CustomerPhone { get; set; } = string.Empty;

    public string Address { get; set; } = string.Empty;

    /// <summary>Soma dos produtos, sem o desconto do cupom.</summary>
    public long TotalCents { get; set; }

    public long DiscountCents { get; set; }

    public Guid? CouponId { get; set; }

    /// <summary>Preenchido quando o pedido usou um cupom, mesmo que ele não dê desconto.</summary>
    public string? CouponCode { get; set; }

    public string? CouponDescription { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public List<OrderItem> Items { get; set; } = [];
}

public sealed class OrderItem
{
    public Guid OrderId { get; set; }

    public short Position { get; set; }

    public Guid? ProductId { get; set; }

    public string ProductName { get; set; } = string.Empty;

    /// <summary>Preenchido quando o produto era vestuário.</summary>
    public string? SizeName { get; set; }

    /// <summary>Se a compra baixou estoque, que volta para a loja no cancelamento.</summary>
    public bool TookStock { get; set; }

    public int UnitPriceCents { get; set; }

    public int Quantity { get; set; }
}

public static class OrderStatus
{
    public const string Pending = "aguardando-whatsapp";
    public const string Confirmed = "confirmado";
    public const string Delivered = "entregue";
    public const string Canceled = "cancelado";

    /// <summary>Cancelado é definitivo, pois o estoque já voltou para a loja.</summary>
    public static bool CanChange(string from, string to) => (from, to) switch
    {
        (Pending, Confirmed or Delivered or Canceled) => true,
        (Confirmed, Delivered or Canceled) => true,
        // Desfaz uma entrega marcada por engano.
        (Delivered, Confirmed) => true,
        _ => false
    };
}
