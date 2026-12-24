using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Lojinha.Api.Controllers;
using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace Lojinha.Api.Services;

public sealed class TenantAuthService(
    AuthDbContext db,
    UserManager<TenantUser> userManager,
    SignInManager<TenantUser> signInManager,
    JwtOptions jwtOptions)
{
    public const string AdminPolicy = "TenantAdmin";
    public const string AdminScope = "tenant_admin";

    // Sem caracteres fáceis de confundir ao copiar à mão, como 0/O e 1/l.
    private const string PasswordAlphabet = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const int GeneratedPasswordLength = 16;

    private static readonly TimeSpan AccessTokenLifetime = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan RefreshTokenLifetime = TimeSpan.FromDays(30);

    public Task<TenantRecord?> FindTenantAsync(string slug, CancellationToken cancellationToken)
    {
        return db.Tenants.SingleOrDefaultAsync(tenant => tenant.Slug == slug, cancellationToken);
    }

    public async Task<AuthSessionResponse> RegisterAsync(
        TenantRecord tenant,
        RegisterRequest request,
        CancellationToken cancellationToken)
    {
        var email = request.Email.Trim();
        var normalizedEmail = userManager.NormalizeEmail(email);
        var normalizedCpf = string.IsNullOrWhiteSpace(request.Cpf)
            ? null
            : new string(request.Cpf.Where(char.IsDigit).ToArray());

        var duplicate = await db.Users.AnyAsync(
            user => user.TenantId == tenant.Id
                && (user.NormalizedEmail == normalizedEmail
                    || (normalizedCpf != null && user.Cpf == normalizedCpf)),
            cancellationToken);
        if (duplicate)
        {
            throw new AccountAlreadyExistsException();
        }

        var phone = new string(request.Phone.Where(char.IsDigit).ToArray());
        var user = new TenantUser
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            UserName = CreateScopedUserName(tenant.Id, email),
            Email = email,
            PhoneNumber = phone,
            FullName = request.Name.Trim(),
            Cpf = normalizedCpf,
            CreatedAt = DateTimeOffset.UtcNow
        };

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var result = await userManager.CreateAsync(user, request.Password);
            if (!result.Succeeded)
            {
                if (result.Errors.Any(error => error.Code is "DuplicateEmail" or "DuplicateUserName"))
                {
                    throw new AccountAlreadyExistsException();
                }

                throw new InvalidAccountException(result.Errors.Select(error => error.Description));
            }

            var response = await CreateSessionAsync(user, tenant.Slug, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return response;
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException postgresException
                && postgresException.SqlState == PostgresErrorCodes.UniqueViolation
                && postgresException.ConstraintName is "ux_aspnetusers_tenant_email"
                    or "ux_aspnetusers_tenant_cpf"
                    or "UserNameIndex")
        {
            throw new AccountAlreadyExistsException();
        }
    }

    /// <summary>
    /// Dá acesso ao painel da loja com uma senha gerada, que só existe em claro nesta resposta.
    /// Se o e-mail já tiver conta na loja, ela vira administradora, troca de senha e tem as
    /// sessões encerradas. Só a conta master chama este método.
    /// </summary>
    public async Task<GrantedAdminAccess> GrantAdminAsync(
        TenantRecord tenant,
        string name,
        string email,
        CancellationToken cancellationToken)
    {
        email = email.Trim();
        var password = RandomNumberGenerator.GetString(PasswordAlphabet, GeneratedPasswordLength);
        var userName = CreateScopedUserName(tenant.Id, email);
        var user = await userManager.FindByNameAsync(userName);
        var isNew = user is null;
        IdentityResult result;
        if (user is null)
        {
            user = new TenantUser
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                UserName = userName,
                Email = email,
                PhoneNumber = tenant.WhatsApp,
                FullName = name.Trim(),
                IsAdmin = true,
                CreatedAt = DateTimeOffset.UtcNow
            };
            result = await userManager.CreateAsync(user, password);
        }
        else
        {
            user.IsAdmin = true;
            user.PasswordHash = userManager.PasswordHasher.HashPassword(user, password);
            user.AccessFailedCount = 0;
            user.LockoutEnd = null;
            result = await userManager.UpdateSecurityStampAsync(user);
            await db.RefreshSessions
                .Where(session => session.UserId == user.Id && session.RevokedAt == null)
                .ExecuteUpdateAsync(
                    updates => updates.SetProperty(
                        session => session.RevokedAt, DateTimeOffset.UtcNow),
                    cancellationToken);
        }

        return result.Succeeded
            ? new GrantedAdminAccess(user.Email!, password, isNew)
            : throw new InvalidAccountException(result.Errors.Select(error => error.Description));
    }

    public async Task<AuthSessionResponse> LoginAsync(
        TenantRecord tenant,
        LoginRequest request,
        CancellationToken cancellationToken,
        bool isAdmin = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var userName = CreateScopedUserName(tenant.Id, request.Email.Trim());
        var user = await userManager.FindByNameAsync(userName);
        if (user is null || user.TenantId != tenant.Id)
        {
            throw new InvalidCredentialsException();
        }

        var signInResult = await signInManager.CheckPasswordSignInAsync(
            user,
            request.Password,
            lockoutOnFailure: true);
        if (signInResult.IsLockedOut)
        {
            throw new AccountLockedException();
        }

        if (!signInResult.Succeeded)
        {
            throw new InvalidCredentialsException();
        }

        // Mesma resposta de credencial inválida, para não revelar quem é administrador.
        if (isAdmin && !user.IsAdmin)
        {
            throw new InvalidCredentialsException();
        }

        return await CreateSessionAsync(user, tenant.Slug, cancellationToken, isAdmin);
    }

    public async Task<AuthSessionResponse> RefreshAsync(
        TenantRecord tenant,
        string refreshToken,
        CancellationToken cancellationToken,
        bool isAdmin = false)
    {
        var tokenHash = HashRefreshToken(refreshToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var session = await db.RefreshSessions
            .Include(refreshSession => refreshSession.User)
            .SingleOrDefaultAsync(
                refreshSession => refreshSession.TokenHash == tokenHash
                    && refreshSession.TenantId == tenant.Id
                    && refreshSession.IsAdmin == isAdmin,
                cancellationToken);

        if (session is null
            || session.User.TenantId != tenant.Id
            || (isAdmin && !session.User.IsAdmin))
        {
            throw new InvalidRefreshTokenException();
        }

        var now = DateTimeOffset.UtcNow;
        var revokedCount = await db.RefreshSessions
            .Where(refreshSession => refreshSession.Id == session.Id
                && refreshSession.RevokedAt == null
                && refreshSession.ExpiresAt > now)
            .ExecuteUpdateAsync(
                updates => updates.SetProperty(refreshSession => refreshSession.RevokedAt, now),
                cancellationToken);
        if (revokedCount != 1)
        {
            throw new InvalidRefreshTokenException();
        }

        var response = await CreateSessionAsync(
            session.User, tenant.Slug, cancellationToken, isAdmin);
        await transaction.CommitAsync(cancellationToken);
        return response;
    }

    public async Task LogoutAsync(
        Guid userId,
        string tenantSlug,
        CancellationToken cancellationToken,
        bool isAdmin = false)
    {
        var tenant = await FindTenantAsync(tenantSlug, cancellationToken);
        if (tenant is null)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        await db.RefreshSessions
            .Where(session => session.UserId == userId
                && session.TenantId == tenant.Id
                && session.IsAdmin == isAdmin
                && session.RevokedAt == null)
            .ExecuteUpdateAsync(
                updates => updates.SetProperty(session => session.RevokedAt, now),
                cancellationToken);
    }

    private async Task<AuthSessionResponse> CreateSessionAsync(
        TenantUser user,
        string tenantSlug,
        CancellationToken cancellationToken,
        bool isAdmin = false)
    {
        var now = DateTimeOffset.UtcNow;
        var expiresAt = now.Add(RefreshTokenLifetime);
        var refreshToken = CreateRefreshToken();
        db.RefreshSessions.Add(new RefreshSession
        {
            Id = Guid.NewGuid(),
            TokenHash = HashRefreshToken(refreshToken),
            UserId = user.Id,
            TenantId = user.TenantId,
            CreatedAt = now,
            ExpiresAt = expiresAt,
            IsAdmin = isAdmin
        });
        await db.SaveChangesAsync(cancellationToken);

        return new AuthSessionResponse(
            CreateAccessToken(user, tenantSlug, now, isAdmin),
            refreshToken,
            (int)AccessTokenLifetime.TotalSeconds,
            "Bearer",
            new AuthUserResponse(
                user.Id.ToString(),
                user.Email ?? string.Empty,
                user.FullName,
                user.PhoneNumber ?? string.Empty,
                user.Cpf,
                user.ReceiveOffers,
                user.ReferralCode));
    }

    private string CreateAccessToken(
        TenantUser user,
        string tenantSlug,
        DateTimeOffset now,
        bool isAdmin)
    {
        var claims = new List<Claim>
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(JwtRegisteredClaimNames.Email, user.Email ?? string.Empty),
            new Claim(JwtRegisteredClaimNames.Name, user.FullName),
            new Claim("tenant_id", user.TenantId.ToString()),
            new Claim("tenant_slug", tenantSlug),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };
        if (isAdmin)
        {
            claims.Add(new Claim("scope", AdminScope));
        }

        var token = new JwtSecurityToken(
            issuer: jwtOptions.Issuer,
            audience: jwtOptions.Audience,
            claims: claims,
            notBefore: now.UtcDateTime,
            expires: now.Add(AccessTokenLifetime).UtcDateTime,
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.SigningKey)),
                SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static string CreateScopedUserName(Guid tenantId, string email)
    {
        var normalizedEmail = email.Trim().ToUpperInvariant();
        var emailHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedEmail)));
        return $"{tenantId:N}:{emailHash}";
    }

    private static string CreateRefreshToken()
    {
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(64))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static string HashRefreshToken(string token)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }
}

/// <param name="ContaNova">Falso quando o e-mail já tinha conta na loja.</param>
public sealed record GrantedAdminAccess(string Email, string Senha, bool ContaNova);

public sealed class JwtOptions
{
    public required string Issuer { get; init; }

    public required string Audience { get; init; }

    public required string SigningKey { get; init; }
}

public sealed class AccountAlreadyExistsException : Exception
{
}

public sealed class InvalidCredentialsException : Exception
{
}

public sealed class AccountLockedException : Exception
{
}

public sealed class InvalidRefreshTokenException : Exception
{
}

public sealed class InvalidAccountException(IEnumerable<string> errors) : Exception
{
    public IReadOnlyCollection<string> Errors { get; } = errors.ToArray();
}
