using System.Security.Claims;
using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Lojinha.Api.Services;

public sealed class TenantAdminAccess(AuthDbContext db)
{
    /// <summary>
    /// Loja e usuário vêm do token. O papel é conferido no banco a cada chamada para que
    /// a remoção do acesso valha imediatamente, sem esperar o token expirar.
    /// </summary>
    public async Task<TenantRecord?> FindTenantAsync(
        ClaimsPrincipal principal,
        string tenantSlug,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(
                principal.FindFirstValue("tenant_slug"),
                tenantSlug,
                StringComparison.Ordinal)
            || !Guid.TryParse(principal.FindFirstValue("sub"), out var userId)
            || !Guid.TryParse(principal.FindFirstValue("tenant_id"), out var tenantId))
        {
            return null;
        }

        var isAdmin = await db.Users.AnyAsync(
            user => user.Id == userId && user.TenantId == tenantId && user.IsAdmin,
            cancellationToken);
        return isAdmin
            ? await db.Tenants.SingleOrDefaultAsync(
                tenant => tenant.Id == tenantId && tenant.Slug == tenantSlug,
                cancellationToken)
            : null;
    }
}
