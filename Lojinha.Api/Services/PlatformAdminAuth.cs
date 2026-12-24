using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace Lojinha.Api.Services;

/// <summary>Login das contas master, que administram a plataforma e não pertencem a uma loja.</summary>
public sealed class PlatformAdminAuth(AuthDbContext db, JwtOptions jwtOptions)
{
    public const string Policy = "PlatformAdmin";
    public const string Scope = "platform_admin";
    public const string StampClaim = "stamp";

    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(2);
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(5);
    private const int MaxFailedAttempts = 5;

    private static readonly PasswordHasher<PlatformAdmin> Hasher = new();
    private static readonly string UnknownAccountHash =
        Hasher.HashPassword(new PlatformAdmin(), Guid.NewGuid().ToString());

    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    public static string HashPassword(PlatformAdmin admin, string password) =>
        Hasher.HashPassword(admin, password);

    /// <summary>Devolve o token, ou nulo se as credenciais não servirem ou a conta estiver bloqueada.</summary>
    public async Task<string?> LoginAsync(
        string email,
        string password,
        CancellationToken cancellationToken)
    {
        var normalizedEmail = NormalizeEmail(email);
        var admin = await db.PlatformAdmins
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Email == normalizedEmail, cancellationToken);

        // Confere uma senha mesmo sem conta, para o tempo de resposta não revelar quais existem.
        var passwordMatches = Hasher.VerifyHashedPassword(
            admin ?? new PlatformAdmin(),
            admin?.PasswordHash ?? UnknownAccountHash,
            password) != PasswordVerificationResult.Failed;
        var now = DateTimeOffset.UtcNow;
        if (admin is null || admin.LockoutEnd > now)
        {
            return null;
        }

        var account = db.PlatformAdmins.Where(candidate => candidate.Id == admin.Id);
        if (!passwordMatches)
        {
            await account.ExecuteUpdateAsync(
                updates => updates
                    .SetProperty(
                        candidate => candidate.LockoutEnd,
                        candidate => candidate.AccessFailedCount + 1 >= MaxFailedAttempts
                            ? now + LockoutDuration
                            : null)
                    .SetProperty(
                        candidate => candidate.AccessFailedCount,
                        candidate => candidate.AccessFailedCount + 1 >= MaxFailedAttempts
                            ? 0
                            : candidate.AccessFailedCount + 1),
                cancellationToken);
            return null;
        }

        await account.ExecuteUpdateAsync(
            updates => updates
                .SetProperty(candidate => candidate.AccessFailedCount, 0)
                .SetProperty(candidate => candidate.LockoutEnd, (DateTimeOffset?)null),
            cancellationToken);
        return CreateToken(admin, now);
    }

    /// <summary>Encerra todas as sessões da conta.</summary>
    public Task LogoutAsync(ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        var id = Guid.Parse(principal.FindFirstValue("sub")!);
        return db.PlatformAdmins
            .Where(admin => admin.Id == id)
            .ExecuteUpdateAsync(
                updates => updates.SetProperty(admin => admin.SecurityStamp, Guid.NewGuid()),
                cancellationToken);
    }

    private string CreateToken(PlatformAdmin admin, DateTimeOffset now)
    {
        // Sem "tenant_id" nem "tenant_slug": este token não serve nas rotas das lojas.
        var token = new JwtSecurityToken(
            issuer: jwtOptions.Issuer,
            audience: jwtOptions.Audience,
            claims:
            [
                new Claim(JwtRegisteredClaimNames.Sub, admin.Id.ToString()),
                new Claim("scope", Scope),
                new Claim(StampClaim, admin.SecurityStamp.ToString()),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
            ],
            notBefore: now.UtcDateTime,
            expires: now.Add(TokenLifetime).UtcDateTime,
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.SigningKey)),
                SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}

public sealed class PlatformAdminRequirement : IAuthorizationRequirement;

/// <summary>
/// Confere a conta no banco a cada chamada, para que excluí-la, trocar a senha ou sair
/// valham imediatamente, sem esperar o token expirar.
/// </summary>
public sealed class PlatformAdminHandler(AuthDbContext db)
    : AuthorizationHandler<PlatformAdminRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        PlatformAdminRequirement requirement)
    {
        if (context.User.HasClaim("scope", PlatformAdminAuth.Scope)
            && Guid.TryParse(context.User.FindFirstValue("sub"), out var id)
            && Guid.TryParse(context.User.FindFirstValue(PlatformAdminAuth.StampClaim), out var stamp)
            && await db.PlatformAdmins.AnyAsync(
                admin => admin.Id == id && admin.SecurityStamp == stamp))
        {
            context.Succeed(requirement);
        }
    }
}
