using Lojinha.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Lojinha.Api.Services;

/// <summary>
/// Lojas suspensas, guardadas em memória para não somar uma consulta a cada requisição.
/// A mudança vale na hora nesta instância da API e em até 15 segundos nas demais.
/// </summary>
public sealed class TenantSuspension(IServiceScopeFactory scopes)
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(15);
    private volatile Snapshot? _snapshot;

    public async Task<bool> IsSuspendedAsync(string tenantSlug, CancellationToken cancellationToken)
    {
        var snapshot = _snapshot;
        if (snapshot is null || Environment.TickCount64 >= snapshot.ExpiresAt)
        {
            snapshot = await RefreshAsync(cancellationToken);
        }

        return snapshot.Slugs.Contains(tenantSlug);
    }

    public async Task<Snapshot> RefreshAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var slugs = await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Tenants
            .Where(tenant => tenant.SuspendedAt != null)
            .Select(tenant => tenant.Slug)
            .ToListAsync(cancellationToken);
        return _snapshot = new Snapshot(
            slugs.ToHashSet(StringComparer.Ordinal),
            Environment.TickCount64 + (long)RefreshInterval.TotalMilliseconds);
    }

    public sealed record Snapshot(IReadOnlySet<string> Slugs, long ExpiresAt);
}

/// <summary>
/// Barra toda rota com <c>{tenantSlug}</c> — vitrine, conta do cliente e painel — quando a loja
/// está suspensa. Por ficar em um só lugar, vale também para as rotas criadas no futuro.
/// </summary>
public sealed class TenantSuspensionMiddleware(RequestDelegate next, TenantSuspension suspension)
{
    public const string Code = "loja_suspensa";

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.GetRouteValue("tenantSlug") is string tenantSlug
            && await suspension.IsSuspendedAsync(tenantSlug, context.RequestAborted))
        {
            await Results.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "Esta loja está temporariamente indisponível.",
                extensions: new Dictionary<string, object?> { ["codigo"] = Code })
                .ExecuteAsync(context);
            return;
        }

        await next(context);
    }
}
