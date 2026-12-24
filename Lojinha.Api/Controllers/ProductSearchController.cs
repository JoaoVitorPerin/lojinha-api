using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.RegularExpressions;
using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Lojinha.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Lojinha.Api.Controllers;

[ApiController]
[Route("api/tenants/{tenantSlug}/products/search")]
public sealed partial class ProductSearchController(
    AuthDbContext db,
    ProductImageStorage storage) : ControllerBase
{
    private const int MinTermLength = 2;
    private const int MaxWords = 8;

    /// <summary>
    /// Produtos ativos que contêm todas as palavras de <paramref name="q"/> no nome ou na
    /// descrição, dos mais relevantes para os menos. Usado pelo menu suspenso e pela página de busca.
    /// </summary>
    [HttpGet]
    [ProducesResponseType<ProductSearchResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Search(
        string tenantSlug,
        [StringLength(100, ErrorMessage = "A busca deve ter até 100 caracteres.")] string? q,
        [Range(1, 1000)] int pagina = 1,
        [Range(1, 48)] int tamanho = 24,
        CancellationToken cancellationToken = default)
    {
        var term = Normalize(q ?? string.Empty);
        var rows = term.Length < MinTermLength
            ? []
            : await FindAsync(tenantSlug, term, pagina, tamanho, cancellationToken);

        // A loja só é conferida à parte quando nada foi encontrado; o caso comum usa uma consulta.
        if (rows.Count == 0
            && !await db.Tenants.AnyAsync(tenant => tenant.Slug == tenantSlug, cancellationToken))
        {
            return NotFound();
        }

        // Repetir a busca ou apagar uma letra logo em seguida não volta ao servidor.
        Response.Headers.CacheControl = "public, max-age=30";
        return Ok(new ProductSearchResponse(
            rows.Select(row => ProductSearchItem.From(row, storage)).ToList(),
            rows.Count > 0 ? rows[0].Total : 0));
    }

    private Task<List<ProductSearchRow>> FindAsync(
        string tenantSlug,
        string term,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var words = term.Split(' ').Distinct().Take(MaxWords).ToArray();
        // Uma condição por palavra, e não "like all (...)", que não usaria o índice.
        // Só os nomes dos parâmetros entram no SQL; o texto digitado vai sempre como valor.
        var inText = string.Join(" and ", words.Select((_, index) => $"\"SearchText\" like @word{index}"));
        var inName = string.Join(" and ", words.Select((_, index) => $"\"SearchName\" like @word{index}"));
        var parameters = words
            .Select((word, index) => new NpgsqlParameter($"word{index}", $"%{word}%"))
            .Append(new NpgsqlParameter("slug", tenantSlug))
            .Append(new NpgsqlParameter("nameStart", $"{term}%"))
            .Append(new NpgsqlParameter("wordStart", $"% {term}%"))
            .Append(new NpgsqlParameter("limit", pageSize))
            .Append(new NpgsqlParameter("offset", (page - 1) * pageSize))
            .ToArray<object>();

#pragma warning disable EF1002 // Interpola apenas as condições montadas acima, sem texto do cliente.
        // As imagens são procuradas só para os produtos da página, depois do limite.
        return db.Database.SqlQueryRaw<ProductSearchRow>(
            $"""
            select match.*, image."Id" as "ImageId"
              from (
                select "Id", "TenantId", "Name", "PriceCents", "DiscountPriceCents", "ImageUrl",
                       "IsClothing", "Stock", "CreatedAt",
                       case when "SearchName" like @nameStart then 0
                            when "SearchName" like @wordStart then 1
                            when {inName} then 2
                            else 3
                       end as "Rank",
                       (count(*) over ())::integer as "Total"
                  from public."Products"
                 where "TenantId" = (select id from public.tenants where slug = @slug)
                   and "IsActive"
                   and {inText}
                 order by "Rank", "CreatedAt" desc, "Id"
                 limit @limit offset @offset
              ) match
              left join lateral (
                select "Id"
                  from public."ProductImages"
                 where "ProductId" = match."Id"
                 order by "Position"
                 limit 1
              ) image on true
             order by match."Rank", match."CreatedAt" desc, match."Id"
            """,
            parameters).ToListAsync(cancellationToken);
#pragma warning restore EF1002
    }

    /// <summary>Mesma regra de <c>public.normalize_search</c> no banco; mude os dois juntos.</summary>
    private static string Normalize(string value)
    {
        var withoutAccents = Accents().Replace(value.Normalize(NormalizationForm.FormKD), string.Empty);
        return NotLetterOrDigit().Replace(withoutAccents.ToLowerInvariant(), " ").Trim();
    }

    [GeneratedRegex(@"[\u0300-\u036f]+")]
    private static partial Regex Accents();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotLetterOrDigit();
}

public sealed record ProductSearchRow(
    Guid Id,
    Guid TenantId,
    string Name,
    int PriceCents,
    int? DiscountPriceCents,
    string? ImageUrl,
    Guid? ImageId,
    bool IsClothing,
    int? Stock,
    int Total);

/// <param name="Total">Quantidade encontrada em todas as páginas.</param>
public sealed record ProductSearchResponse(IReadOnlyList<ProductSearchItem> Itens, int Total);

/// <summary>Só o necessário para exibir o produto em listas; não traz descrição nem galeria.</summary>
public sealed record ProductSearchItem(
    string Id,
    string LojaId,
    string Nome,
    int PrecoCentavos,
    int? PrecoDescontoCentavos,
    string? ImagemUrl,
    bool Ativo,
    bool IsVestuario,
    int? Estoque)
{
    public static ProductSearchItem From(ProductSearchRow row, ProductImageStorage storage)
    {
        var imageUrl = row.ImageId is { } imageId
            ? storage.PublicUrl(new ProductImage { Id = imageId, TenantId = row.TenantId }.ThumbnailPath)
            : row.ImageUrl;
        return new ProductSearchItem(
            row.Id.ToString(),
            row.TenantId.ToString(),
            row.Name,
            row.PriceCents,
            row.DiscountPriceCents,
            imageUrl,
            Ativo: true,
            row.IsClothing,
            row.Stock);
    }
}
