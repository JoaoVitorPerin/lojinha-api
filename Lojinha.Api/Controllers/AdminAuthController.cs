using System.Security.Claims;
using System.Text.RegularExpressions;
using Lojinha.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Lojinha.Api.Controllers;

[ApiController]
[Route("api/tenants/{tenantSlug}/admin/auth")]
public sealed class AdminAuthController(TenantAuthService authService) : ControllerBase
{
    [HttpPost("login")]
    [EnableRateLimiting("auth")]
    [ProducesResponseType<AuthSessionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Login(
        string tenantSlug,
        LoginRequest request,
        CancellationToken cancellationToken)
    {
        if (!IsValidTenantSlug(tenantSlug))
        {
            return NotFound();
        }

        var tenant = await authService.FindTenantAsync(tenantSlug, cancellationToken);
        if (tenant is null)
        {
            return NotFound();
        }

        try
        {
            return Ok(await authService.LoginAsync(
                tenant, request, cancellationToken, isAdmin: true));
        }
        catch (Exception exception)
            when (exception is InvalidCredentialsException or AccountLockedException)
        {
            return Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Não foi possível autenticar com essas credenciais.");
        }
    }

    [HttpPost("refresh")]
    [EnableRateLimiting("auth")]
    [ProducesResponseType<AuthSessionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Refresh(
        string tenantSlug,
        RefreshRequest request,
        CancellationToken cancellationToken)
    {
        if (!IsValidTenantSlug(tenantSlug))
        {
            return NotFound();
        }

        var tenant = await authService.FindTenantAsync(tenantSlug, cancellationToken);
        if (tenant is null)
        {
            return NotFound();
        }

        try
        {
            return Ok(await authService.RefreshAsync(
                tenant, request.RefreshToken, cancellationToken, isAdmin: true));
        }
        catch (InvalidRefreshTokenException)
        {
            return Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Sessão inválida ou expirada.");
        }
    }

    [HttpPost("logout")]
    [Authorize(Policy = TenantAuthService.AdminPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Logout(string tenantSlug, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirstValue("sub"), out var userId)
            || !string.Equals(
                User.FindFirstValue("tenant_slug"),
                tenantSlug,
                StringComparison.Ordinal))
        {
            return Unauthorized();
        }

        await authService.LogoutAsync(userId, tenantSlug, cancellationToken, isAdmin: true);
        return NoContent();
    }

    private static bool IsValidTenantSlug(string tenantSlug)
    {
        return Regex.IsMatch(tenantSlug, "^[a-z0-9-]{1,40}$", RegexOptions.CultureInvariant);
    }
}
