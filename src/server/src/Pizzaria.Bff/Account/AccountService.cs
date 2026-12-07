using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Auth;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Account;

/// <summary>Dados de entrada de um endereço (create/update). Null = não informado / manter atual.</summary>
public sealed record AddressData(
    string? Label, string? Street, string? Number, string? Complement, string? Neighborhood,
    string? City, string? State, string? ZipCode, double? Latitude, double? Longitude, bool? IsDefault);

public enum ChangePasswordResult { Ok, UserNotFound, WrongCurrentPassword }

public enum DeleteAddressResult { Deleted, NotFound }

/// <summary>
/// Conta do cliente (S1 — US-101 cadastro/login, US-102 senha, US-103 endereços).
/// Regras de negócio e persistência; os endpoints só fazem HTTP/validação de forma.
/// E-mail é a chave de identidade (único, normalizado); login aceita e-mail OU celular.
/// </summary>
public sealed class AccountService(AppDbContext db, TokenService tokens, JwtOptions options, ILogger<AccountService> logger)
{
    // US-101 — cadastro com auto-login. Retorna null se o e-mail já estiver cadastrado.
    // Grava usuário + refresh token + evento UserRegistered no outbox NA MESMA transação (US-004).
    public async Task<(AppUser User, AuthTokens Tokens)?> RegisterAsync(
        string name, string email, string? phone, string password, CancellationToken ct)
    {
        var normalizedEmail = PasswordHasher.NormalizeEmail(email);
        if (await db.AppUsers.AnyAsync(u => u.Email == normalizedEmail, ct))
            return null;

        var normalizedPhone = string.IsNullOrWhiteSpace(phone) ? null : PasswordHasher.NormalizePhone(phone);
        var user = new AppUser
        {
            Name = name.Trim(),
            Email = normalizedEmail,
            Phone = normalizedPhone,
            PasswordHash = PasswordHasher.Hash(password),
            AuthProvider = "email",
        };
        db.AppUsers.Add(user);
        var authTokens = AddRefreshToken(user, Guid.NewGuid());
        db.OutboxMessages.Add(new OutboxMessage
        {
            Type = "UserRegistered",
            Payload = JsonSerializer.Serialize(new { userId = user.Id, email = user.Email, at = DateTimeOffset.UtcNow }),
        });
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Usuário registrado {UserId} {Email}", user.Id, user.Email);
        return (user, authTokens);
    }

    /// <summary>Busca por e-mail (contém '@') ou celular (só dígitos). Null se não existir.</summary>
    public Task<AppUser?> FindByIdentifierAsync(string identifier, CancellationToken ct)
    {
        if (identifier.Contains('@'))
        {
            var email = PasswordHasher.NormalizeEmail(identifier);
            return db.AppUsers.FirstOrDefaultAsync(u => u.Email == email, ct);
        }
        var phone = PasswordHasher.NormalizePhone(identifier);
        return string.IsNullOrEmpty(phone)
            ? Task.FromResult<AppUser?>(null)
            : db.AppUsers.FirstOrDefaultAsync(u => u.Phone == phone, ct);
    }

    /// <summary>Emite access JWT + refresh opaco (nova família) + UserLoggedIn no outbox, mesma transação.</summary>
    public async Task<AuthTokens> IssueTokensAsync(AppUser user, CancellationToken ct)
    {
        var authTokens = AddRefreshToken(user, Guid.NewGuid());
        db.OutboxMessages.Add(new OutboxMessage
        {
            Type = "UserLoggedIn",
            Payload = JsonSerializer.Serialize(new { userId = user.Id, email = user.Email, at = DateTimeOffset.UtcNow }),
        });
        await db.SaveChangesAsync(ct);
        return authTokens;
    }

    private AuthTokens AddRefreshToken(AppUser user, Guid familyId)
    {
        var refresh = TokenService.NewOpaqueToken();
        db.RefreshTokens.Add(new RefreshToken
        {
            TokenHash = TokenService.Hash(refresh),
            UserId = user.Id.ToString(),
            FamilyId = familyId,
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(options.RefreshTokenDays),
        });
        // Papel/loja (S4, US-1002) vão como claims informativas do JWT.
        return new AuthTokens(tokens.CreateAccessToken(user.Id.ToString(), user.Email, user.StoreId, user.Role), refresh,
            DateTimeOffset.UtcNow.AddMinutes(options.AccessTokenMinutes));
    }

    // US-102 — troca de senha (autenticado). NÃO revoga outras sessões (só o reset revoga — ver abaixo).
    public async Task<ChangePasswordResult> ChangePasswordAsync(
        Guid userId, string currentPassword, string newPassword, CancellationToken ct)
    {
        var user = await db.AppUsers.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return ChangePasswordResult.UserNotFound;
        if (!PasswordHasher.Verify(currentPassword, user.PasswordHash))
            return ChangePasswordResult.WrongCurrentPassword;
        user.PasswordHash = PasswordHasher.Hash(newPassword);
        user.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return ChangePasswordResult.Ok;
    }

    /// <summary>
    /// US-102 — solicita reset. Retorna o token opaco (ou null se o e-mail não existir — o
    /// endpoint responde 200 nos dois casos, sem enumeração). Tokens pendentes anteriores
    /// do usuário são invalidados (só o mais recente vale). Expiração: 1h. Persiste-se
    /// só o hash SHA-256; o valor legível existe apenas aqui, no retorno.
    /// </summary>
    public async Task<string?> RequestPasswordResetAsync(string email, CancellationToken ct)
    {
        var user = await db.AppUsers.FirstOrDefaultAsync(
            u => u.Email == PasswordHasher.NormalizeEmail(email), ct);
        if (user is null) return null;

        var now = DateTimeOffset.UtcNow;
        var pending = await db.PasswordResetTokens
            .Where(t => t.UserId == user.Id && t.UsedAt == null && t.ExpiresAt > now)
            .ToListAsync(ct);
        foreach (var old in pending) old.UsedAt = now;

        var token = TokenService.NewOpaqueToken();
        db.PasswordResetTokens.Add(new PasswordResetToken
        {
            UserId = user.Id,
            TokenHash = TokenService.Hash(token),
            ExpiresAt = now.AddHours(1),
        });
        await db.SaveChangesAsync(ct);
        return token;
    }

    /// <summary>
    /// US-102 — confirma reset. Token inválido/expirado/já usado → false. Em caso de
    /// sucesso marca UsedAt e REVOGA todos os refresh tokens do usuário (sessões
    /// antigas invalidadas — inclusive em outros dispositivos).
    /// </summary>
    public async Task<bool> ConfirmPasswordResetAsync(string email, string token, string newPassword, CancellationToken ct)
    {
        var user = await db.AppUsers.FirstOrDefaultAsync(
            u => u.Email == PasswordHasher.NormalizeEmail(email), ct);
        if (user is null) return false;

        var now = DateTimeOffset.UtcNow;
        var stored = await db.PasswordResetTokens.FirstOrDefaultAsync(
            t => t.UserId == user.Id && t.TokenHash == TokenService.Hash(token), ct);
        if (stored is null || stored.UsedAt is not null || stored.ExpiresAt <= now) return false;

        stored.UsedAt = now;
        user.PasswordHash = PasswordHasher.Hash(newPassword);
        user.UpdatedAt = now;
        var sessions = await db.RefreshTokens
            .Where(r => r.UserId == user.Id.ToString() && r.RevokedAt == null)
            .ToListAsync(ct);
        foreach (var r in sessions) r.RevokedAt = now;
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Senha redefinida para {UserId}; {Count} refresh tokens revogados", user.Id, sessions.Count);
        return true;
    }

    // US-101 — perfil.
    public Task<AppUser?> GetUserAsync(Guid userId, CancellationToken ct) =>
        db.AppUsers.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);

    /// <summary>
    /// Atualiza o perfil. CPF (S5, US-802): opcional; vazio limpa; senão é
    /// normalizado p/ só dígitos e deve ter 11 dígitos (o raw aceito tem no
    /// máximo 14 caracteres, p/ caber o formato "123.456.789-09").
    /// </summary>
    public async Task<AppUser?> UpdateProfileAsync(Guid userId, string? name, string? phone, string? cpf, CancellationToken ct)
    {
        var user = await db.AppUsers.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return null;
        if (name is not null) user.Name = name.Trim();
        if (phone is not null) user.Phone = PasswordHasher.NormalizePhone(phone);
        if (cpf is not null)
        {
            var digits = new string(cpf.Where(char.IsDigit).ToArray());
            user.Cpf = digits.Length == 0 ? null : digits;
        }
        user.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return user;
    }

    // US-103 — endereços. Ordenação: padrão primeiro, depois os mais recentes.
    public Task<List<Address>> ListAddressesAsync(Guid userId, CancellationToken ct) =>
        db.Addresses.AsNoTracking()
            .Where(a => a.UserId == userId)
            .OrderByDescending(a => a.IsDefault)
            .ThenByDescending(a => a.CreatedAt)
            .ToListAsync(ct);

    /// <summary>
    /// Cria endereço. O primeiro endereço do usuário vira padrão automaticamente;
    /// isDefault=true move o padrão (desmarca os outros). isDefault=false no primeiro
    /// endereço é ignorado (invariante: sempre há um padrão quando há endereços).
    /// </summary>
    public async Task<Address> CreateAddressAsync(Guid userId, AddressData data, CancellationToken ct)
    {
        var isFirst = !await db.Addresses.AnyAsync(a => a.UserId == userId, ct);
        var address = new Address
        {
            UserId = userId,
            Label = data.Label?.Trim(),
            Street = data.Street!.Trim(),
            Number = data.Number?.Trim(),
            Complement = data.Complement?.Trim(),
            Neighborhood = data.Neighborhood?.Trim(),
            City = data.City!.Trim(),
            State = data.State?.Trim(),
            ZipCode = data.ZipCode!.Trim(),
            Latitude = data.Latitude,
            Longitude = data.Longitude,
            IsDefault = isFirst || data.IsDefault == true,
        };
        if (address.IsDefault)
            await UnsetOtherDefaultsAsync(userId, null, ct);
        db.Addresses.Add(address);
        await db.SaveChangesAsync(ct);
        return address;
    }

    /// <summary>Atualiza endereço do PRÓPRIO usuário. Null se inexistente ou de outro usuário (404, sem vazar existência).</summary>
    public async Task<Address?> UpdateAddressAsync(Guid userId, Guid addressId, AddressData data, CancellationToken ct)
    {
        var address = await db.Addresses.FirstOrDefaultAsync(a => a.Id == addressId && a.UserId == userId, ct);
        if (address is null) return null;
        if (data.Label is not null) address.Label = data.Label.Trim();
        if (data.Street is not null) address.Street = data.Street.Trim();
        if (data.Number is not null) address.Number = data.Number.Trim();
        if (data.Complement is not null) address.Complement = data.Complement.Trim();
        if (data.Neighborhood is not null) address.Neighborhood = data.Neighborhood.Trim();
        if (data.City is not null) address.City = data.City.Trim();
        if (data.State is not null) address.State = data.State.Trim();
        if (data.ZipCode is not null) address.ZipCode = data.ZipCode.Trim();
        if (data.Latitude is not null) address.Latitude = data.Latitude;
        if (data.Longitude is not null) address.Longitude = data.Longitude;
        // isDefault=true move o padrão; isDefault=false no endereço padrão é ignorado
        // (invariante: sempre há um padrão quando há endereços).
        if (data.IsDefault == true && !address.IsDefault)
        {
            await UnsetOtherDefaultsAsync(userId, address.Id, ct);
            address.IsDefault = true;
        }
        address.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return address;
    }

    /// <summary>Exclui endereço do próprio usuário. Se era o padrão e sobrar outro, promove o mais antigo a padrão.</summary>
    public async Task<DeleteAddressResult> DeleteAddressAsync(Guid userId, Guid addressId, CancellationToken ct)
    {
        var address = await db.Addresses.FirstOrDefaultAsync(a => a.Id == addressId && a.UserId == userId, ct);
        if (address is null) return DeleteAddressResult.NotFound;
        var wasDefault = address.IsDefault;
        db.Addresses.Remove(address);
        await db.SaveChangesAsync(ct);
        if (wasDefault)
        {
            var oldest = await db.Addresses.Where(a => a.UserId == userId)
                .OrderBy(a => a.CreatedAt).FirstOrDefaultAsync(ct);
            if (oldest is not null)
            {
                oldest.IsDefault = true;
                oldest.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct);
            }
        }
        return DeleteAddressResult.Deleted;
    }

    /// <summary>Marca um endereço como padrão. Null se inexistente ou de outro usuário.</summary>
    public async Task<Address?> SetDefaultAddressAsync(Guid userId, Guid addressId, CancellationToken ct)
    {
        var address = await db.Addresses.FirstOrDefaultAsync(a => a.Id == addressId && a.UserId == userId, ct);
        if (address is null) return null;
        if (!address.IsDefault)
        {
            await UnsetOtherDefaultsAsync(userId, address.Id, ct);
            address.IsDefault = true;
            address.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
        }
        return address;
    }

    private async Task UnsetOtherDefaultsAsync(Guid userId, Guid? exceptId, CancellationToken ct)
    {
        var others = await db.Addresses
            .Where(a => a.UserId == userId && a.IsDefault && a.Id != exceptId)
            .ToListAsync(ct);
        foreach (var o in others)
        {
            o.IsDefault = false;
            o.UpdatedAt = DateTimeOffset.UtcNow;
        }
    }
}
