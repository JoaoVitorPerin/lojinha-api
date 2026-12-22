using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Lojinha.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/tenants/{tenantSlug}/me")]
public sealed class ProfileController(
    AuthDbContext db,
    UserManager<TenantUser> userManager) : ControllerBase
{
    [HttpPut]
    [ProducesResponseType<AuthUserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(
        string tenantSlug,
        UpdateProfileRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetTenantScope(tenantSlug, out var userId, out var tenantId))
        {
            return NotFound();
        }

        var user = await db.Users.SingleOrDefaultAsync(
            candidate => candidate.Id == userId && candidate.TenantId == tenantId,
            cancellationToken);
        if (user is null)
        {
            return NotFound();
        }

        var normalizedCpf = string.IsNullOrWhiteSpace(request.CpfCnpj)
            ? null
            : new string(request.CpfCnpj.Where(char.IsDigit).ToArray());
        user.FullName = request.Name.Trim();
        user.PhoneNumber = new string(request.Phone.Where(char.IsDigit).ToArray());
        user.Cpf = normalizedCpf;
        user.ReceiveOffers = request.ReceberOfertas;
        user.ReferralCode = string.IsNullOrWhiteSpace(request.CodigoIndicacao)
            ? null
            : request.CodigoIndicacao.Trim();

        try
        {
            var result = await userManager.UpdateAsync(user);
            if (!result.Succeeded)
            {
                return Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Não foi possível atualizar o perfil.",
                    detail: string.Join(" ", result.Errors.Select(error => error.Description)));
            }
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException postgresException
                && postgresException.SqlState == PostgresErrorCodes.UniqueViolation
                && postgresException.ConstraintName == "ux_aspnetusers_tenant_cpf")
        {
            return Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Este CPF/CNPJ já está cadastrado nesta loja.");
        }

        return Ok(new AuthUserResponse(
            user.Id.ToString(),
            user.Email ?? string.Empty,
            user.FullName,
            user.PhoneNumber ?? string.Empty,
            user.Cpf,
            user.ReceiveOffers,
            user.ReferralCode));
    }

    private bool TryGetTenantScope(string tenantSlug, out Guid userId, out Guid tenantId)
    {
        userId = Guid.Empty;
        tenantId = Guid.Empty;
        return Regex.IsMatch(tenantSlug, "^[a-z0-9-]{1,40}$", RegexOptions.CultureInvariant)
            && string.Equals(
                User.FindFirstValue("tenant_slug"),
                tenantSlug,
                StringComparison.Ordinal)
            && Guid.TryParse(User.FindFirstValue("sub"), out userId)
            && Guid.TryParse(User.FindFirstValue("tenant_id"), out tenantId);
    }
}

public sealed class UpdateProfileRequest : IValidatableObject
{
    [Required]
    [StringLength(100)]
    public string Name { get; init; } = string.Empty;

    [Required]
    [StringLength(20)]
    public string Phone { get; init; } = string.Empty;

    [StringLength(18)]
    public string? CpfCnpj { get; init; }

    public bool ReceberOfertas { get; init; }

    [StringLength(100)]
    public string? CodigoIndicacao { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            yield return new ValidationResult("Informe seu nome.", [nameof(Name)]);
        }

        var phoneDigits = Regex.Replace(Phone, @"\D", string.Empty);
        if (phoneDigits.Length is < 10 or > 13)
        {
            yield return new ValidationResult(
                "O telefone deve conter entre 10 e 13 dígitos.",
                [nameof(Phone)]);
        }

        if (!string.IsNullOrWhiteSpace(CpfCnpj) && !CpfValidator.IsValid(CpfCnpj))
        {
            yield return new ValidationResult(
                "Informe um CPF ou CNPJ válido.",
                [nameof(CpfCnpj)]);
        }
    }
}
