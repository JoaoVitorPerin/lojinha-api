using System.Text.Json;
using Lojinha.Api.Controllers;
using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Lojinha.Api.Services;

/// <summary>
/// Cria e atualiza pedidos. Os bloqueios seguem sempre a mesma ordem — cliente ou pedido, produtos,
/// cupom, tamanhos e contador — para que gravações simultâneas esperem umas pelas outras sem travar.
/// </summary>
public sealed class OrderService(AuthDbContext db, ProductImageStorage storage)
{
    private const int MaxOrdersPerHour = 10;
    private const int MaxStock = 9999;

    private static readonly OrderResult Outdated = OrderResult.Fail(
        StatusCodes.Status409Conflict,
        "Algum item mudou de preço ou não tem mais a quantidade pedida. Confira o pedido atualizado e finalize novamente.");

    public async Task<OrderResult> CreateAsync(
        Guid tenantId,
        Guid userId,
        CreateOrderRequest request,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Um pedido por vez para cada cliente: o segundo clique encontra o pedido do primeiro.
        await db.Database.ExecuteSqlAsync(
            $"""select 1 from public."AspNetUsers" where "Id" = {userId} for no key update""",
            cancellationToken);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(
            candidate => candidate.Id == userId && candidate.TenantId == tenantId,
            cancellationToken);
        if (user is null)
        {
            return OrderResult.Fail(StatusCodes.Status401Unauthorized, "Entre novamente para continuar.");
        }

        var existing = await db.Orders.AsNoTracking().Include(order => order.Items).SingleOrDefaultAsync(
            order => order.UserId == userId && order.RequestKey == request.Chave,
            cancellationToken);
        if (existing is not null)
        {
            return OrderResult.Ok(StatusCodes.Status200OK, await ToResponseAsync(existing, cancellationToken));
        }

        // Cada pedido reserva estoque; o limite impede que uma conta esvazie a loja sem comprar.
        var oneHourAgo = DateTimeOffset.UtcNow.AddHours(-1);
        if (await db.Orders.CountAsync(
                order => order.UserId == userId && order.CreatedAt > oneHourAgo,
                cancellationToken) >= MaxOrdersPerHour)
        {
            return OrderResult.Fail(
                StatusCodes.Status429TooManyRequests,
                "Você fez muitos pedidos em pouco tempo. Aguarde um pouco ou fale com a loja.");
        }

        var address = await db.TenantAddresses.AsNoTracking().SingleOrDefaultAsync(
            candidate => candidate.Id == request.EnderecoId
                && candidate.UserId == userId
                && candidate.TenantId == tenantId,
            cancellationToken);
        if (address is null)
        {
            return OrderResult.Fail(
                StatusCodes.Status400BadRequest,
                "O endereço escolhido não está mais disponível. Selecione outro.");
        }

        var productIds = request.Itens.Select(item => item.ProdutoId!.Value).Distinct().ToArray();
        await LockProductsAsync(productIds, cancellationToken);
        var products = await db.Products
            .AsNoTracking()
            .Where(product => productIds.Contains(product.Id)
                && product.TenantId == tenantId
                && product.IsActive)
            .ToDictionaryAsync(product => product.Id, cancellationToken);

        var now = DateTimeOffset.UtcNow;
        var order = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            UserId = userId,
            RequestKey = request.Chave!.Value,
            CustomerName = user.FullName,
            CustomerPhone = user.PhoneNumber ?? string.Empty,
            Address = JsonSerializer.Serialize(OrderAddress.From(address), JsonSerializerOptions.Web),
            CreatedAt = now,
            UpdatedAt = now
        };
        foreach (var item in request.Itens)
        {
            if (!products.TryGetValue(item.ProdutoId!.Value, out var product)
                || product.IsClothing != item.Tamanho is not null)
            {
                return Outdated;
            }

            order.Items.Add(new OrderItem
            {
                OrderId = order.Id,
                Position = (short)order.Items.Count,
                ProductId = product.Id,
                ProductName = product.Name,
                SizeName = item.Tamanho,
                UnitPriceCents = product.DiscountPriceCents ?? product.PriceCents,
                Quantity = item.Quantidade,
                TookStock = product.IsClothing || product.Stock is not null
            });
        }

        order.TotalCents = order.Items.Sum(item => (long)item.UnitPriceCents * item.Quantity);
        if (!string.IsNullOrWhiteSpace(request.Cupom)
            && await ApplyCouponAsync(order, request.Cupom, cancellationToken) is { } couponError)
        {
            return couponError;
        }

        // O total enviado serve só para saber se o cliente viu os preços e o desconto atuais.
        if (order.TotalCents - order.DiscountCents != request.TotalCentavos)
        {
            return Outdated;
        }

        foreach (var item in order.Items.Where(item => item.TookStock))
        {
            var taken = item.SizeName is null
                ? await db.Products
                    .Where(product => product.Id == item.ProductId && product.Stock >= item.Quantity)
                    .ExecuteUpdateAsync(
                        updates => updates.SetProperty(
                            product => product.Stock,
                            product => product.Stock - item.Quantity),
                        cancellationToken)
                : await db.ProductSizes
                    .Where(size => size.ProductId == item.ProductId
                        && size.Name == item.SizeName
                        && size.Stock >= item.Quantity)
                    .ExecuteUpdateAsync(
                        updates => updates.SetProperty(size => size.Stock, size => size.Stock - item.Quantity),
                        cancellationToken);
            if (taken != 1)
            {
                return Outdated;
            }
        }

        order.Number = (await db.Database.SqlQuery<int>(
            $"""
            insert into public."OrderCounters" ("TenantId", "LastNumber") values ({tenantId}, 1)
            on conflict ("TenantId") do update set "LastNumber" = "OrderCounters"."LastNumber" + 1
            returning "LastNumber" as "Value"
            """).ToListAsync(cancellationToken)).Single();
        db.Orders.Add(order);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return OrderResult.Ok(StatusCodes.Status201Created, await ToResponseAsync(order, cancellationToken));
    }

    /// <summary>Muda a situação do pedido; ao cancelar, devolve o estoque reservado por ele.</summary>
    public async Task<OrderResult> ChangeStatusAsync(
        Guid tenantId,
        Guid orderId,
        string status,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"""select 1 from public."Orders" where "Id" = {orderId} and "TenantId" = {tenantId} for update""",
            cancellationToken);
        var order = await db.Orders.Include(candidate => candidate.Items).SingleOrDefaultAsync(
            candidate => candidate.Id == orderId && candidate.TenantId == tenantId,
            cancellationToken);
        if (order is null)
        {
            return OrderResult.Fail(StatusCodes.Status404NotFound, "Pedido não encontrado nesta loja.");
        }

        if (order.Status != status)
        {
            if (!OrderStatus.CanChange(order.Status, status))
            {
                return OrderResult.Fail(
                    StatusCodes.Status409Conflict,
                    "A situação do pedido mudou e esta ação não é mais possível. Atualize a lista.");
            }

            order.Status = status;
            order.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            if (status == OrderStatus.Canceled)
            {
                await ReturnStockAsync(order.Items, cancellationToken);
                await db.Coupons
                    .Where(coupon => coupon.Id == order.CouponId && coupon.Uses > 0)
                    .ExecuteUpdateAsync(
                        updates => updates.SetProperty(coupon => coupon.Uses, coupon => coupon.Uses - 1),
                        cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }

        return OrderResult.Ok(
            StatusCodes.Status200OK,
            await ToResponseAsync(order, cancellationToken, withCustomer: true));
    }

    /// <summary>Página de pedidos, do mais novo ao mais antigo, já restrita à loja ou ao cliente.</summary>
    public async Task<OrderPageResponse> ListAsync(
        IQueryable<Order> scope,
        OrderFilter filter,
        bool withCustomer,
        CancellationToken cancellationToken)
    {
        var orders = scope.AsNoTracking();
        if (filter.Status is { } status)
        {
            orders = orders.Where(order => order.Status == status);
        }

        if (filter.Desde is { } since)
        {
            var sinceUtc = since.ToUniversalTime();
            orders = orders.Where(order => order.CreatedAt >= sinceUtc);
        }

        if (filter.Antes is { } before)
        {
            orders = orders.Where(order => order.Number < before);
        }

        var text = filter.Q?.Trim().TrimStart('#').ToLowerInvariant();
        if (!string.IsNullOrEmpty(text))
        {
            var number = int.TryParse(text, out var parsed) ? parsed : 0;
            orders = orders.Where(order => order.Number == number
                || order.Items.Any(item => item.ProductName.ToLower().Contains(text))
                || (withCustomer && order.CustomerName.ToLower().Contains(text)));
        }

        // Um a mais só para saber se existe próxima página, sem contar todos os pedidos.
        var page = await orders
            .Include(order => order.Items)
            .OrderByDescending(order => order.Number)
            .Take(filter.Tamanho + 1)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
        var hasMore = page.Count > filter.Tamanho;
        return new OrderPageResponse(
            await ToResponsesAsync(page.Take(filter.Tamanho).ToList(), withCustomer, cancellationToken),
            hasMore);
    }

    public async Task<OrderResponse> ToResponseAsync(
        Order order,
        CancellationToken cancellationToken,
        bool withCustomer = false)
    {
        return (await ToResponsesAsync([order], withCustomer, cancellationToken))[0];
    }

    private async Task<IReadOnlyList<OrderResponse>> ToResponsesAsync(
        IReadOnlyList<Order> orders,
        bool withCustomer,
        CancellationToken cancellationToken)
    {
        // A foto é a atual do produto: a da época da compra pode já ter sido apagada do Storage.
        var products = await db.LoadPreviewsAsync(
            storage,
            orders.SelectMany(order => order.Items).Select(item => item.ProductId).OfType<Guid>().Distinct().ToList(),
            cancellationToken);

        return orders.Select(order => new OrderResponse(
            order.Id,
            order.Number,
            order.Status,
            order.CreatedAt,
            order.Items.OrderBy(item => item.Position).Select(item => new OrderItemResponse(
                item.ProductId,
                item.ProductName,
                item.SizeName,
                item.UnitPriceCents,
                item.Quantity,
                item.ProductId is { } productId ? products.GetValueOrDefault(productId)?.ImageUrl : null)).ToList(),
            JsonSerializer.Deserialize<OrderAddress>(order.Address, JsonSerializerOptions.Web)!,
            order.TotalCents,
            order.DiscountCents,
            order.TotalCents - order.DiscountCents,
            order.CouponCode is null ? null : new OrderCouponResponse(order.CouponCode, order.CouponDescription),
            withCustomer ? new OrderCustomerResponse(order.CustomerName, order.CustomerPhone) : null)).ToList();
    }

    /// <summary>
    /// Conta o uso antes de ler as regras: com a linha bloqueada, nem outro pedido passa do limite
    /// nem o lojista muda o desconto no meio. Se o pedido falhar, a transação desfaz a contagem.
    /// </summary>
    private async Task<OrderResult?> ApplyCouponAsync(
        Order order,
        string typedCode,
        CancellationToken cancellationToken)
    {
        var code = Coupon.NormalizeCode(typedCode);
        var coupons = db.Coupons.Where(coupon => coupon.TenantId == order.TenantId && coupon.Code == code);
        var used = await coupons.Where(Coupon.IsUsable()).ExecuteUpdateAsync(
            updates => updates.SetProperty(coupon => coupon.Uses, coupon => coupon.Uses + 1),
            cancellationToken);
        if (used != 1)
        {
            return OrderResult.Fail(
                StatusCodes.Status409Conflict,
                "Este cupom não pode mais ser usado. Confira o total e finalize novamente.");
        }

        var coupon = await coupons.AsNoTracking().SingleAsync(cancellationToken);
        if (order.TotalCents < coupon.MinimumCents)
        {
            return OrderResult.Fail(
                StatusCodes.Status409Conflict,
                "A compra não atinge o valor mínimo do cupom. Confira o total e finalize novamente.");
        }

        order.CouponId = coupon.Id;
        order.CouponCode = coupon.Code;
        order.CouponDescription = coupon.Description;
        order.DiscountCents = coupon.DiscountFor(order.TotalCents);
        return null;
    }

    private async Task ReturnStockAsync(
        IReadOnlyList<OrderItem> items,
        CancellationToken cancellationToken)
    {
        await LockProductsAsync(
            items.Select(item => item.ProductId).OfType<Guid>().Distinct().ToArray(),
            cancellationToken);
        foreach (var item in items.Where(item => item.TookStock))
        {
            // Se o lojista já removeu o tamanho ou o controle de estoque, não há para onde devolver.
            if (item.SizeName is null)
            {
                await db.Products
                    .Where(product => product.Id == item.ProductId && product.Stock != null)
                    .ExecuteUpdateAsync(
                        updates => updates.SetProperty(
                            product => product.Stock,
                            product => Math.Min(product.Stock!.Value + item.Quantity, MaxStock)),
                        cancellationToken);
                continue;
            }

            await db.ProductSizes
                .Where(size => size.ProductId == item.ProductId && size.Name == item.SizeName)
                .ExecuteUpdateAsync(
                    updates => updates.SetProperty(
                        size => size.Stock,
                        size => Math.Min(size.Stock + item.Quantity, MaxStock)),
                    cancellationToken);
        }
    }

    /// <summary>
    /// Bloqueia os produtos, sempre na mesma ordem, até o fim da transação: nem o lojista nem outro
    /// pedido altera preço ou estoque deles enquanto isso.
    /// </summary>
    private Task<int> LockProductsAsync(Guid[] productIds, CancellationToken cancellationToken)
    {
        return db.Database.ExecuteSqlAsync(
            $"""select 1 from public."Products" where "Id" = any({productIds}) order by "Id" for no key update""",
            cancellationToken);
    }
}

public sealed record OrderResult(int StatusCode, OrderResponse? Order, string? Error)
{
    public static OrderResult Ok(int statusCode, OrderResponse order) => new(statusCode, order, null);

    public static OrderResult Fail(int statusCode, string error) => new(statusCode, null, error);
}
