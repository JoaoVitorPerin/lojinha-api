using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Lojinha.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Lojinha.Api.Controllers;

[ApiController]
[Route("api/tenants/{tenantSlug}/auth")]
public sealed class AuthController(TenantAuthService authService) : ControllerBase
{
    [HttpPost("register")]
    [EnableRateLimiting("auth")]
    [ProducesResponseType<AuthSessionResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Register(
        string tenantSlug,
        RegisterRequest request,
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
            var result = await authService.RegisterAsync(tenant, request, cancellationToken);
            return StatusCode(StatusCodes.Status201Created, result);
        }
        catch (AccountAlreadyExistsException)
        {
            return Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Já existe uma conta com este e-mail ou CPF nesta loja.");
        }
        catch (InvalidAccountException exception)
        {
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Não foi possível concluir o cadastro.",
                detail: string.Join(" ", exception.Errors));
        }
    }

    [HttpPost("login")]
    [EnableRateLimiting("auth")]
    [ProducesResponseType<AuthSessionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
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
            return Ok(await authService.LoginAsync(tenant, request, cancellationToken));
        }
        catch (InvalidCredentialsException)
        {
            return Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Não foi possível autenticar com essas credenciais.");
        }
        catch (AccountLockedException)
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
            return Ok(await authService.RefreshAsync(tenant, request.RefreshToken, cancellationToken));
        }
        catch (InvalidRefreshTokenException)
        {
            return Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Sessão inválida ou expirada.");
        }
    }

    [HttpPost("logout")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Logout(string tenantSlug, CancellationToken cancellationToken)
    {
        var subject = User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.FindFirstValue("sub");
        var tokenTenantSlug = User.FindFirstValue("tenant_slug");

        if (!Guid.TryParse(subject, out var userId)
            || !string.Equals(tokenTenantSlug, tenantSlug, StringComparison.Ordinal))
        {
            return Unauthorized();
        }

        await authService.LogoutAsync(userId, tenantSlug, cancellationToken);
        return NoContent();
    }

    private static bool IsValidTenantSlug(string tenantSlug)
    {
        return Regex.IsMatch(tenantSlug, "^[a-z0-9-]{1,40}$", RegexOptions.CultureInvariant);
    }
}

public sealed class RegisterRequest : IValidatableObject
{
    [Required]
    [StringLength(100)]
    public string Name { get; init; } = string.Empty;

    [Required]
    [StringLength(254)]
    [EmailAddress]
    public string Email { get; init; } = string.Empty;

    [Required]
    [StringLength(20)]
    public string Phone { get; init; } = string.Empty;

    [StringLength(14)]
    public string? Cpf { get; init; }

    [Required]
    [StringLength(128, MinimumLength = 8)]
    public string Password { get; init; } = string.Empty;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!string.IsNullOrWhiteSpace(Phone))
        {
            var digits = Regex.Replace(Phone, @"\D", string.Empty);
            if (digits.Length is < 10 or > 13)
            {
                yield return new ValidationResult(
                    "O telefone deve conter entre 10 e 13 dígitos.",
                    [nameof(Phone)]);
            }
        }

        if (!string.IsNullOrWhiteSpace(Cpf) && !CpfValidator.IsValid(Cpf))
        {
            yield return new ValidationResult("Informe um CPF válido.", [nameof(Cpf)]);
        }
    }
}

public sealed class LoginRequest
{
    [Required]
    [StringLength(254)]
    [EmailAddress]
    public string Email { get; init; } = string.Empty;

    [Required]
    [StringLength(128)]
    public string Password { get; init; } = string.Empty;
}

public sealed class RefreshRequest
{
    [Required]
    [StringLength(128)]
    public string RefreshToken { get; init; } = string.Empty;
}

public sealed record AuthSessionResponse(
    string AccessToken,
    string RefreshToken,
    int ExpiresIn,
    string TokenType,
    AuthUserResponse User,
    bool EmailConfirmationRequired = false);

public sealed record AuthUserResponse(
    string Id,
    string Email,
    string Name,
    string Phone,
    string? Cpf,
    bool ReceberOfertas = false,
    string? CodigoIndicacao = null);

internal static class CpfValidator
{
    public static bool IsValid(string cpf)
    {
        var digits = Regex.Replace(cpf, @"\D", string.Empty);
        if (digits.Length == 14)
        {
            return IsValidCnpj(digits);
        }

        if (digits.Length != 11 || digits.All(digit => digit == digits[0]))
        {
            return false;
        }

        for (var position = 9; position <= 10; position++)
        {
            var sum = 0;
            for (var index = 0; index < position; index++)
            {
                sum += (digits[index] - '0') * (position + 1 - index);
            }

            var remainder = sum % 11;
            var verifierDigit = remainder < 2 ? 0 : 11 - remainder;
            if (digits[position] - '0' != verifierDigit)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidCnpj(string digits)
    {
        if (digits.All(digit => digit == digits[0]))
        {
            return false;
        }

        var firstWeights = new[] { 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2 };
        var secondWeights = new[] { 6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2 };
        if (CalculateCnpjDigit(digits, firstWeights) != digits[12] - '0')
        {
            return false;
        }

        return CalculateCnpjDigit(digits, secondWeights) == digits[13] - '0';
    }

    private static int CalculateCnpjDigit(string digits, int[] weights)
    {
        var sum = 0;
        for (var index = 0; index < weights.Length; index++)
        {
            sum += (digits[index] - '0') * weights[index];
        }

        var remainder = sum % 11;
        return remainder < 2 ? 0 : 11 - remainder;
    }
}
