using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lojinha.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/tenants/{tenantSlug}/me/addresses")]
public sealed class AddressesController(AuthDbContext db) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<IReadOnlyCollection<AddressResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(string tenantSlug, CancellationToken cancellationToken)
    {
        if (!TryGetTenantScope(tenantSlug, out var userId, out var tenantId))
        {
            return NotFound();
        }

        var addresses = await db.TenantAddresses
            .AsNoTracking()
            .Where(address => address.UserId == userId && address.TenantId == tenantId)
            .OrderByDescending(address => address.IsPreferred)
            .ThenBy(address => address.CreatedAt)
            .ToListAsync(cancellationToken);

        return Ok(addresses.Select(ToResponse).ToArray());
    }

    [HttpPost]
    [ProducesResponseType<AddressResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create(
        string tenantSlug,
        AddressRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetTenantScope(tenantSlug, out var userId, out var tenantId))
        {
            return NotFound();
        }

        var hasAddresses = await db.TenantAddresses.AnyAsync(
            address => address.UserId == userId && address.TenantId == tenantId,
            cancellationToken);

        var address = FromRequest(request, userId, tenantId);
        address.Id = Guid.NewGuid();
        address.CreatedAt = DateTimeOffset.UtcNow;
        address.IsPreferred = !hasAddresses;
        db.TenantAddresses.Add(address);
        await db.SaveChangesAsync(cancellationToken);

        var response = ToResponse(address);
        return CreatedAtAction(nameof(List), new { tenantSlug }, response);
    }

    [HttpPut("{addressId:guid}")]
    [ProducesResponseType<AddressResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(
        string tenantSlug,
        Guid addressId,
        AddressRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetTenantScope(tenantSlug, out var userId, out var tenantId))
        {
            return NotFound();
        }

        var address = await FindAddressAsync(addressId, userId, tenantId, cancellationToken);
        if (address is null)
        {
            return NotFound();
        }

        ApplyRequest(address, request);
        await db.SaveChangesAsync(cancellationToken);
        return Ok(ToResponse(address));
    }

    [HttpPut("{addressId:guid}/preferred")]
    [ProducesResponseType<AddressResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetPreferred(
        string tenantSlug,
        Guid addressId,
        CancellationToken cancellationToken)
    {
        if (!TryGetTenantScope(tenantSlug, out var userId, out var tenantId))
        {
            return NotFound();
        }

        var address = await FindAddressAsync(addressId, userId, tenantId, cancellationToken);
        if (address is null)
        {
            return NotFound();
        }
        if (address.IsPreferred)
        {
            return Ok(ToResponse(address));
        }

        await db.TenantAddresses
            .Where(item => item.UserId == userId
                && item.TenantId == tenantId
                && item.IsPreferred)
            .ExecuteUpdateAsync(
                updates => updates.SetProperty(item => item.IsPreferred, false),
                cancellationToken);

        address.IsPreferred = true;
        await db.SaveChangesAsync(cancellationToken);
        return Ok(ToResponse(address));
    }

    [HttpDelete("{addressId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(
        string tenantSlug,
        Guid addressId,
        CancellationToken cancellationToken)
    {
        if (!TryGetTenantScope(tenantSlug, out var userId, out var tenantId))
        {
            return NotFound();
        }

        var address = await FindAddressAsync(addressId, userId, tenantId, cancellationToken);
        if (address is null)
        {
            return NotFound();
        }

        var wasPreferred = address.IsPreferred;
        db.TenantAddresses.Remove(address);
        await db.SaveChangesAsync(cancellationToken);

        if (wasPreferred)
        {
            var nextPreferred = await db.TenantAddresses
                .Where(item => item.UserId == userId && item.TenantId == tenantId)
                .OrderBy(item => item.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);
            if (nextPreferred is not null)
            {
                nextPreferred.IsPreferred = true;
                await db.SaveChangesAsync(cancellationToken);
            }
        }

        return NoContent();
    }

    private bool TryGetTenantScope(string tenantSlug, out Guid userId, out Guid tenantId)
    {
        userId = Guid.Empty;
        tenantId = Guid.Empty;
        var tokenTenantSlug = User.FindFirstValue("tenant_slug");
        return Regex.IsMatch(tenantSlug, "^[a-z0-9-]{1,40}$", RegexOptions.CultureInvariant)
            && string.Equals(tokenTenantSlug, tenantSlug, StringComparison.Ordinal)
            && Guid.TryParse(User.FindFirstValue("sub"), out userId)
            && Guid.TryParse(User.FindFirstValue("tenant_id"), out tenantId);
    }

    private Task<TenantAddress?> FindAddressAsync(
        Guid addressId,
        Guid userId,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        return db.TenantAddresses.SingleOrDefaultAsync(
            address => address.Id == addressId
                && address.UserId == userId
                && address.TenantId == tenantId,
            cancellationToken);
    }

    private static TenantAddress FromRequest(AddressRequest request, Guid userId, Guid tenantId)
    {
        var address = new TenantAddress
        {
            UserId = userId,
            TenantId = tenantId
        };
        ApplyRequest(address, request);
        return address;
    }

    private static void ApplyRequest(TenantAddress address, AddressRequest request)
    {
        address.Label = request.Identificacao.Trim();
        var postalCode = Regex.Replace(request.Cep, @"\D", string.Empty);
        address.PostalCode = postalCode.Length == 8
            ? $"{postalCode[..5]}-{postalCode[5..]}"
            : postalCode;
        address.Street = request.Logradouro.Trim();
        address.Number = request.Numero.Trim();
        address.Complement = request.Complemento?.Trim() ?? string.Empty;
        address.Reference = request.Referencia?.Trim() ?? string.Empty;
        address.Neighborhood = request.Bairro.Trim();
        address.City = request.Cidade.Trim();
        address.State = request.Uf.Trim().ToUpperInvariant();
    }

    private static AddressResponse ToResponse(TenantAddress address)
    {
        return new AddressResponse(
            address.Id,
            address.Label,
            address.PostalCode,
            address.Street,
            address.Number,
            address.Complement,
            address.Reference,
            address.Neighborhood,
            address.City,
            address.State,
            address.IsPreferred);
    }
}

public sealed class AddressRequest : IValidatableObject
{
    [Required]
    [StringLength(50)]
    public string Identificacao { get; init; } = string.Empty;

    [Required]
    [StringLength(9)]
    [RegularExpression(@"^\d{5}-?\d{3}$")]
    public string Cep { get; init; } = string.Empty;

    [Required]
    [StringLength(200)]
    public string Logradouro { get; init; } = string.Empty;

    [Required]
    [StringLength(30)]
    public string Numero { get; init; } = string.Empty;

    [StringLength(100)]
    public string? Complemento { get; init; }

    [StringLength(150)]
    public string? Referencia { get; init; }

    [Required]
    [StringLength(100)]
    public string Bairro { get; init; } = string.Empty;

    [Required]
    [StringLength(100)]
    public string Cidade { get; init; } = string.Empty;

    [Required]
    [RegularExpression(@"^[a-zA-Z]{2}$")]
    public string Uf { get; init; } = string.Empty;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var (value, member) in new[]
        {
            (Identificacao, nameof(Identificacao)),
            (Logradouro, nameof(Logradouro)),
            (Numero, nameof(Numero)),
            (Bairro, nameof(Bairro)),
            (Cidade, nameof(Cidade))
        })
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                yield return new ValidationResult("Este campo é obrigatório.", [member]);
            }
        }
    }
}

public sealed record AddressResponse(
    Guid Id,
    string Identificacao,
    string Cep,
    string Logradouro,
    string Numero,
    string Complemento,
    string Referencia,
    string Bairro,
    string Cidade,
    string Uf,
    bool IsPreferred);

