using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using Pizzaria.Bff.Account;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Auth;

public sealed class JwtOptions
{
    public string Key { get; set; } = string.Empty;
    public string Issuer { get; set; } = "Pizzaria.Bff";
    public string Audience { get; set; } = "Pizzaria.Client";
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 7;
}

public sealed record AuthTokens(string AccessToken, string RefreshToken, DateTimeOffset AccessExpiresAt);

public sealed class TokenService(JwtOptions options)
{
    /// <summary>
    /// Cria o access JWT. role/storeId (S4, US-1002) vão como claims "role" e
    /// "store_id" — INFORMATIVAS: os endpoints admin/KDS leem o papel do banco
    /// (AdminAuth), não da claim, então um papel trocado no banco vale na hora.
    /// </summary>
    public string CreateAccessToken(string userId, string email, string? storeId = null, string? role = null)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.Key));
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId),
            new(ClaimTypes.Email, email),
        };
        if (storeId is not null) claims.Add(new Claim("store_id", storeId));
        if (role is not null) claims.Add(new Claim(ClaimTypes.Role, role));
        var expires = DateTime.UtcNow.AddMinutes(options.AccessTokenMinutes);
        var token = new JwtSecurityToken(
            issuer: options.Issuer,
            audience: options.Audience,
            claims: claims,
            expires: expires,
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public static string NewOpaqueToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(64))
        .Replace("+", "-").Replace("/", "_").TrimEnd('=');

    public static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
}

/// <summary>
/// Autenticação (US-003 / PIZ-16 + S1 US-101 / PIZ-21). Ordem do login:
/// 1) usuário real (AppUser, por e-mail OU celular); 2) fallback do usuário demo
/// SOMENTE em Development (código S0 intacto — fora de Development não existe demo).
/// Se o usuário real existe mas a senha está errada, retorna 401 SEM cair no demo.
/// Refresh tokens: opacos, persistidos no banco (mesma transação do outbox no login),
/// com rotação: cada uso invalida o anterior e emite um novo da mesma família;
/// reuso de um refresh já rotacionado/revogado revoga TODA a família (roubo detectado).
/// </summary>
public sealed class AuthService(AppDbContext db, TokenService tokens, JwtOptions options, IConfiguration config, ILogger<AuthService> logger, AccountService account, IWebHostEnvironment env)
{
    public async Task<AuthTokens?> LoginAsync(string email, string password, CancellationToken ct)
    {
        // 1. Usuário real (S1, US-101): o campo aceita e-mail OU celular.
        var user = await account.FindByIdentifierAsync(email, ct);
        if (user is not null)
        {
            if (!PasswordHasher.Verify(password, user.PasswordHash))
            {
                logger.LogWarning("Login falhou (senha incorreta) para {Identifier}", email);
                return null;
            }
            var realTokens = await account.IssueTokensAsync(user, ct);
            logger.LogInformation("Login OK para {Email} (usuario {UserId})", user.Email, user.Id);
            return realTokens;
        }

        // 2. Fallback demo SOMENTE em Development (código S0 intacto).
        if (!env.IsDevelopment())
        {
            logger.LogWarning("Login falhou para {Identifier} (usuario inexistente)", email);
            return null;
        }
        var demoEmail = config["DemoUser:Email"];
        var demoPassword = config["DemoUser:Password"];
        if (string.IsNullOrWhiteSpace(demoEmail) || string.IsNullOrWhiteSpace(demoPassword)
            || !string.Equals(email, demoEmail, StringComparison.OrdinalIgnoreCase)
            || !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(password), Encoding.UTF8.GetBytes(demoPassword)))
        {
            logger.LogWarning("Login falhou para {Email}", email);
            return null;
        }

        var userId = $"demo-{demoEmail}";
        var familyId = Guid.NewGuid();
        var refresh = TokenService.NewOpaqueToken();
        db.RefreshTokens.Add(new RefreshToken
        {
            TokenHash = TokenService.Hash(refresh),
            UserId = userId,
            FamilyId = familyId,
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(options.RefreshTokenDays),
        });
        // Evento na MESMA transação que a criação do refresh token (US-004).
        db.OutboxMessages.Add(new OutboxMessage
        {
            Type = "UserLoggedIn",
            Payload = System.Text.Json.JsonSerializer.Serialize(new { userId, email, at = DateTimeOffset.UtcNow }),
        });
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Login OK para {Email} (familia de refresh {FamilyId})", email, familyId);
        // Demo = NetworkAdmin (S4, US-1002): conta admin demo histórica.
        return new AuthTokens(tokens.CreateAccessToken(userId, email, role: Admin.UserRoles.NetworkAdmin), refresh,
            DateTimeOffset.UtcNow.AddMinutes(options.AccessTokenMinutes));
    }

    public async Task<AuthTokens?> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        var hash = TokenService.Hash(refreshToken);
        var stored = await db.RefreshTokens.SingleOrDefaultAsync(x => x.TokenHash == hash, ct);
        if (stored is null) return null;

        if (stored.IsRevoked)
        {
            // Reuso de token já rotacionado/revogado: revoga a família inteira.
            var family = await db.RefreshTokens.Where(x => x.FamilyId == stored.FamilyId && x.RevokedAt == null).ToListAsync(ct);
            foreach (var t in family) t.RevokedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            logger.LogWarning("Reuso de refresh token detectado; familia {FamilyId} revogada", stored.FamilyId);
            return null;
        }
        if (stored.IsExpired) return null;

        var next = TokenService.NewOpaqueToken();
        stored.RevokedAt = DateTimeOffset.UtcNow;
        stored.ReplacedByTokenHash = TokenService.Hash(next);
        db.RefreshTokens.Add(new RefreshToken
        {
            TokenHash = TokenService.Hash(next),
            UserId = stored.UserId,
            FamilyId = stored.FamilyId,
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(options.RefreshTokenDays),
        });
        await db.SaveChangesAsync(ct);
        var actor = await ResolveActorAsync(stored.UserId, ct);
        return new AuthTokens(tokens.CreateAccessToken(stored.UserId, actor.Email, actor.StoreId, actor.Role), next,
            DateTimeOffset.UtcNow.AddMinutes(options.AccessTokenMinutes));
    }

    /// <summary>Papel/e-mail/loja do dono do refresh: usuário real (Guid → AppUser) ou demo ("demo-{email}" → NetworkAdmin).</summary>
    private async Task<(string Email, string? StoreId, string? Role)> ResolveActorAsync(string userId, CancellationToken ct)
    {
        if (Guid.TryParse(userId, out var guid))
        {
            var user = await db.AppUsers.AsNoTracking().FirstOrDefaultAsync(u => u.Id == guid, ct);
            if (user is not null) return (user.Email, user.StoreId, user.Role);
        }
        return userId.StartsWith("demo-", StringComparison.Ordinal)
            ? (userId["demo-".Length..], null, Admin.UserRoles.NetworkAdmin)
            : (userId, null, null);
    }

    /// <summary>E-mail da claim do access renovado: usuário real (Guid → AppUser.Email) ou demo ("demo-{email}").</summary>
    private async Task<string> ResolveEmailAsync(string userId, CancellationToken ct)
    {
        var (email, _, _) = await ResolveActorAsync(userId, ct);
        return email;
    }

    public async Task<bool> LogoutAsync(string refreshToken, CancellationToken ct)
    {
        var stored = await db.RefreshTokens.SingleOrDefaultAsync(
            x => x.TokenHash == TokenService.Hash(refreshToken), ct);
        if (stored is null || stored.IsRevoked) return false;
        stored.RevokedAt = DateTimeOffset.UtcNow;
        db.OutboxMessages.Add(new OutboxMessage
        {
            Type = "UserLoggedOut",
            Payload = System.Text.Json.JsonSerializer.Serialize(new { userId = stored.UserId, at = DateTimeOffset.UtcNow }),
        });
        await db.SaveChangesAsync(ct);
        return true;
    }
}
