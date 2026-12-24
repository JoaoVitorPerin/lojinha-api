using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Lojinha.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Lojinha.Api.Controllers;

[ApiController]
[Route("api/tenants/{tenantSlug}")]
public sealed class CategoriesController(
    AuthDbContext db,
    TenantAdminAccess adminAccess) : ControllerBase
{
    [HttpGet("categories")]
    [ProducesResponseType<IReadOnlyList<CategoryResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> List(string tenantSlug, CancellationToken cancellationToken)
    {
        var tenant = await db.Tenants
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Slug == tenantSlug, cancellationToken);
        return tenant is null ? NotFound() : Ok(await ListAsync(tenant.Id, cancellationToken));
    }

    [HttpPost("admin/categories")]
    [Authorize(Policy = TenantAuthService.AdminPolicy)]
    [ProducesResponseType<CategoryResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(
        string tenantSlug,
        SaveCategoryRequest request,
        CancellationToken cancellationToken)
    {
        var tenant = await adminAccess.FindTenantAsync(User, tenantSlug, cancellationToken);
        if (tenant is null)
        {
            return Forbid();
        }

        var category = new Category
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = request.Nome.Trim(),
            Slug = CategorySlug.From(request.Nome),
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.Categories.Add(category);

        return await TrySaveAsync(cancellationToken)
            ? StatusCode(StatusCodes.Status201Created, CategoryResponse.From(category))
            : DuplicateCategory();
    }

    [HttpPut("admin/categories/{categoryId:guid}")]
    [Authorize(Policy = TenantAuthService.AdminPolicy)]
    [ProducesResponseType<CategoryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Rename(
        string tenantSlug,
        Guid categoryId,
        SaveCategoryRequest request,
        CancellationToken cancellationToken)
    {
        var tenant = await adminAccess.FindTenantAsync(User, tenantSlug, cancellationToken);
        if (tenant is null)
        {
            return Forbid();
        }

        var category = await db.Categories.SingleOrDefaultAsync(
            candidate => candidate.Id == categoryId && candidate.TenantId == tenant.Id,
            cancellationToken);
        if (category is null)
        {
            return CategoryNotFound();
        }

        category.Name = request.Nome.Trim();
        category.Slug = CategorySlug.From(request.Nome);
        return await TrySaveAsync(cancellationToken)
            ? Ok(CategoryResponse.From(category))
            : DuplicateCategory();
    }

    /// <summary>Remove a categoria; o banco deixa os produtos dela sem categoria.</summary>
    [HttpDelete("admin/categories/{categoryId:guid}")]
    [Authorize(Policy = TenantAuthService.AdminPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(
        string tenantSlug,
        Guid categoryId,
        CancellationToken cancellationToken)
    {
        var tenant = await adminAccess.FindTenantAsync(User, tenantSlug, cancellationToken);
        if (tenant is null)
        {
            return Forbid();
        }

        var deleted = await db.Categories
            .Where(category => category.Id == categoryId && category.TenantId == tenant.Id)
            .ExecuteDeleteAsync(cancellationToken);
        return deleted == 1 ? NoContent() : CategoryNotFound();
    }

    /// <summary>Substitui as categorias exibidas no menu, na ordem recebida.</summary>
    [HttpPut("admin/categories/menu")]
    [Authorize(Policy = TenantAuthService.AdminPolicy)]
    [ProducesResponseType<IReadOnlyList<CategoryResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateMenu(
        string tenantSlug,
        UpdateCategoryMenuRequest request,
        CancellationToken cancellationToken)
    {
        var tenant = await adminAccess.FindTenantAsync(User, tenantSlug, cancellationToken);
        if (tenant is null)
        {
            return Forbid();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Limpar todas primeiro também serializa alterações simultâneas do menu da loja.
        await db.Categories
            .Where(category => category.TenantId == tenant.Id)
            .ExecuteUpdateAsync(
                updates => updates.SetProperty(category => category.MenuPosition, (short?)null),
                cancellationToken);

        for (var index = 0; index < request.CategoriaIds.Count; index++)
        {
            var categoryId = request.CategoriaIds[index];
            var position = (short?)(index + 1);
            var updated = await db.Categories
                .Where(category => category.Id == categoryId && category.TenantId == tenant.Id)
                .ExecuteUpdateAsync(
                    updates => updates.SetProperty(category => category.MenuPosition, position),
                    cancellationToken);
            if (updated != 1)
            {
                return CategoryNotFound();
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return Ok(await ListAsync(tenant.Id, cancellationToken));
    }

    private async Task<IReadOnlyList<CategoryResponse>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        var categories = await db.Categories
            .AsNoTracking()
            .Where(category => category.TenantId == tenantId)
            .OrderBy(category => category.Slug)
            .ToListAsync(cancellationToken);
        return categories.Select(CategoryResponse.From).ToList();
    }

    private async Task<bool> TrySaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
                ConstraintName: "ux_categories_tenant_slug"
            })
        {
            return false;
        }
    }

    private ObjectResult DuplicateCategory()
    {
        return Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Já existe uma categoria com este nome.");
    }

    private ObjectResult CategoryNotFound()
    {
        return Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "Categoria não encontrada nesta loja.");
    }
}

internal static class CategorySlug
{
    /// <summary>"Pães & Bolos" vira "paes-bolos"; vazio se não houver letras ou números.</summary>
    public static string From(string name)
    {
        var withoutAccents = string.Concat(name
            .Normalize(NormalizationForm.FormD)
            .Where(character =>
                CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark));
        return Regex.Replace(withoutAccents.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
    }
}

public sealed class SaveCategoryRequest : IValidatableObject
{
    [Required(ErrorMessage = "Informe o nome da categoria.")]
    [StringLength(40, ErrorMessage = "O nome da categoria deve ter até 40 caracteres.")]
    public string Nome { get; init; } = string.Empty;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (CategorySlug.From(Nome).Length is 0 or > 40)
        {
            yield return new ValidationResult(
                "O nome da categoria precisa ter letras ou números.",
                [nameof(Nome)]);
        }
    }
}

public sealed class UpdateCategoryMenuRequest : IValidatableObject
{
    private const int MaxMenuCategories = 5;

    [Required(ErrorMessage = "Informe as categorias do menu.")]
    public IReadOnlyList<Guid> CategoriaIds { get; init; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (CategoriaIds.Count > MaxMenuCategories)
        {
            yield return new ValidationResult(
                $"O menu pode exibir até {MaxMenuCategories} categorias.",
                [nameof(CategoriaIds)]);
        }

        if (CategoriaIds.Distinct().Count() != CategoriaIds.Count)
        {
            yield return new ValidationResult(
                "A mesma categoria não pode aparecer duas vezes no menu.",
                [nameof(CategoriaIds)]);
        }
    }
}

public sealed record CategoryResponse(string Id, string Nome, string Slug, int? PosicaoMenu)
{
    public static CategoryResponse From(Category category)
    {
        return new CategoryResponse(
            category.Id.ToString(),
            category.Name,
            category.Slug,
            category.MenuPosition);
    }
}
