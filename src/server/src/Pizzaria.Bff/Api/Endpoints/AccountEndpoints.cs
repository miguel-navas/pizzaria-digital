using System.Security.Claims;
using Microsoft.AspNetCore.Hosting;
using Pizzaria.Bff.Account;

namespace Pizzaria.Bff.Api.Endpoints;

/// <summary>
/// Conta do cliente (S1 — US-101 cadastro/login/perfil, US-102 senha,
/// US-103 endereços). Rotas sob /api/account, todas com JWT exceto register e
/// password-reset. O login continua em POST /auth/login (estendido p/ usuário
/// real — ver AuthService); o front usa o MESMO contrato de tokens.
/// Troca de e-mail NÃO incluída (exigiria re-verificação) — fora de escopo.
/// Google login NÃO implementado (sem credenciais OAuth); AuthProvider/ExternalId
/// em AppUser são só o ponto de extensão.
/// </summary>
public static class AccountEndpoints
{
    /// <summary>
    /// Cadastro (S6, US-104 — LGPD): Consent é obrigatório (true). Sem
    /// consentimento, o cadastro é recusado com 400 consent_required.
    /// </summary>
    public record RegisterRequest(string Name, string Email, string? Phone, string Password, bool Consent = false);
    public record UpdateProfileRequest(string? Name, string? Phone, string? Cpf = null);
    public record ChangePasswordRequest(string CurrentPassword, string NewPassword);
    public record ResetRequest(string Email);
    public record ResetConfirmRequest(string Email, string Token, string NewPassword);
    public record CreateAddressRequest(
        string? Label, string? Street, string? Number, string? Complement, string? Neighborhood,
        string? City, string? State, string? ZipCode, double? Latitude, double? Longitude, bool? IsDefault);
    public record UpdateAddressRequest(
        string? Label, string? Street, string? Number, string? Complement, string? Neighborhood,
        string? City, string? State, string? ZipCode, double? Latitude, double? Longitude, bool? IsDefault);

    public record UserDto(
        Guid Id, string Name, string Email, string? Phone, DateTimeOffset CreatedAt,
        string Role, string? StoreId, string? Cpf = null,
        DateTimeOffset? ConsentGivenAt = null, string? ConsentVersion = null);
    public record AddressDto(
        Guid Id, string? Label, string Street, string? Number, string? Complement, string? Neighborhood,
        string City, string? State, string ZipCode, double? Latitude, double? Longitude,
        bool IsDefault, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

    public static UserDto ToDto(AppUser u) => new(
        u.Id, u.Name, u.Email, u.Phone, u.CreatedAt, u.Role, u.StoreId, u.Cpf,
        u.ConsentGivenAt, u.ConsentVersion);

    public static AddressDto ToDto(Address a) => new(
        a.Id, a.Label, a.Street, a.Number, a.Complement, a.Neighborhood, a.City, a.State,
        a.ZipCode, a.Latitude, a.Longitude, a.IsDefault, a.CreatedAt, a.UpdatedAt);

    /// <summary>Id do usuário real a partir da claim. Null p/ identidades sem conta (ex.: demo S0).</summary>
    private static Guid? CurrentUserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static IResult ValidationError(params string[] details) =>
        Results.BadRequest(new { error = "validation_failed", details });

    private static string[]? ValidateName(string? name) =>
        name is not null && name.Trim().Length < 2 ? ["name deve ter ao menos 2 caracteres"] : null;

    private static string[]? ValidatePhone(string? phone) =>
        phone is not null && PasswordHasher.NormalizePhone(phone).Length < 10
            ? ["phone deve ter ao menos 10 dígitos"] : null;

    /// <summary>CPF (S5, US-802): opcional; no máximo 14 caracteres no raw (cabe "123.456.789-09"); senão deve ter 11 dígitos.</summary>
    private static string[]? ValidateCpf(string? cpf)
    {
        if (cpf is null) return null;
        var trimmed = cpf.Trim();
        if (trimmed.Length > 14) return ["cpf deve ter no máximo 14 caracteres"];
        if (trimmed.Length == 0) return null; // vazio limpa o CPF
        var digits = new string(trimmed.Where(char.IsDigit).ToArray());
        return digits.Length != 11 ? ["cpf deve ter 11 dígitos"] : null;
    }

    private static string[]? ValidatePassword(string? password) =>
        password is not null && password.Length < 8 ? ["password deve ter ao menos 8 caracteres"] : null;

    public static void MapAccountEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api/account");

        // US-101 — cadastro com auto-login. E-mail duplicado → 409.
        // LGPD (S6, US-104): sem consentimento → 400 consent_required.
        api.MapPost("/register", async (RegisterRequest req, AccountService svc, CancellationToken ct) =>
        {
            var errors = new List<string>();
            if (ValidateName(req.Name) is { } n) errors.AddRange(n);
            if (string.IsNullOrWhiteSpace(req.Email) || !PasswordHasher.IsValidEmail(req.Email))
                errors.Add("email inválido");
            if (ValidatePassword(req.Password) is { } p) errors.AddRange(p);
            if (ValidatePhone(req.Phone) is { } ph) errors.AddRange(ph);
            if (errors.Count > 0) return ValidationError([.. errors]);
            if (!req.Consent)
                return Results.BadRequest(new
                {
                    error = "consent_required",
                    detail = "É necessário aceitar os termos de uso e a política de privacidade para criar a conta.",
                });

            var result = await svc.RegisterAsync(req.Name, req.Email, req.Phone, req.Password, req.Consent, ct);
            if (result is null)
                return Results.Conflict(new { error = "email_already_registered" });
            var (user, tokens) = result.Value;
            return Results.Created("/api/account/me", new
            {
                user = ToDto(user),
                accessToken = tokens.AccessToken,
                refreshToken = tokens.RefreshToken,
                accessExpiresAt = tokens.AccessExpiresAt,
            });
        });

        // US-101 — perfil.
        api.MapGet("/me", async (ClaimsPrincipal user, AccountService svc, CancellationToken ct) =>
        {
            var id = CurrentUserId(user);
            if (id is null) return Results.NotFound(new { error = "user_not_found" });
            var found = await svc.GetUserAsync(id.Value, ct);
            return found is null
                ? Results.NotFound(new { error = "user_not_found" })
                : Results.Ok(ToDto(found));
        }).RequireAuthorization();

        api.MapPut("/me", async (UpdateProfileRequest req, ClaimsPrincipal user, AccountService svc, CancellationToken ct) =>
        {
            var errors = new List<string>();
            if (ValidateName(req.Name) is { } n) errors.AddRange(n);
            if (ValidatePhone(req.Phone) is { } ph) errors.AddRange(ph);
            if (ValidateCpf(req.Cpf) is { } c) errors.AddRange(c);
            if (errors.Count > 0) return ValidationError([.. errors]);
            var id = CurrentUserId(user);
            if (id is null) return Results.NotFound(new { error = "user_not_found" });
            var updated = await svc.UpdateProfileAsync(id.Value, req.Name, req.Phone, req.Cpf, ct);
            return updated is null
                ? Results.NotFound(new { error = "user_not_found" })
                : Results.Ok(ToDto(updated));
        }).RequireAuthorization();

        // US-102 — troca de senha (autenticado). Senha atual errada → 400.
        api.MapPost("/password-change", async (ChangePasswordRequest req, ClaimsPrincipal user, AccountService svc, CancellationToken ct) =>
        {
            if (ValidatePassword(req.NewPassword) is { } p) return ValidationError(p);
            var id = CurrentUserId(user);
            if (id is null) return Results.NotFound(new { error = "user_not_found" });
            var result = await svc.ChangePasswordAsync(id.Value, req.CurrentPassword, req.NewPassword, ct);
            return result switch
            {
                ChangePasswordResult.Ok => Results.Ok(new { message = "Senha alterada." }),
                ChangePasswordResult.WrongCurrentPassword => Results.BadRequest(new { error = "invalid_current_password" }),
                _ => Results.NotFound(new { error = "user_not_found" }),
            };
        }).RequireAuthorization();

        // US-102 — recuperação de senha. SEMPRE 200 (sem enumeração de usuário).
        // Em Development, inclui devResetToken e loga o token — SÓ dev: não há
        // serviço real de e-mail aqui; NÃO finja envio. Fora de Development o
        // token NUNCA aparece na resposta (o envio real é trabalho futuro).
        api.MapPost("/password-reset/request", async (ResetRequest req, AccountService svc, IWebHostEnvironment env, ILoggerFactory logFactory, CancellationToken ct) =>
        {
            const string message = "Se o e-mail estiver cadastrado, você receberá instruções para redefinir a senha.";
            if (string.IsNullOrWhiteSpace(req.Email) || !PasswordHasher.IsValidEmail(req.Email))
                return Results.Ok(new { message });
            var token = await svc.RequestPasswordResetAsync(req.Email, ct);
            if (token is null) return Results.Ok(new { message });
            if (env.IsDevelopment())
            {
                logFactory.CreateLogger("Pizzaria.Bff.Account.PasswordReset")
                    .LogWarning("DEV ONLY — token de reset para {Email}: {Token} (sem envio real de e-mail)", req.Email, token);
                return Results.Ok(new { message, devResetToken = token });
            }
            return Results.Ok(new { message });
        });

        api.MapPost("/password-reset/confirm", async (ResetConfirmRequest req, AccountService svc, CancellationToken ct) =>
        {
            if (ValidatePassword(req.NewPassword) is { } p) return ValidationError(p);
            if (string.IsNullOrWhiteSpace(req.Token))
                return Results.BadRequest(new { error = "invalid_or_expired_token" });
            var ok = await svc.ConfirmPasswordResetAsync(req.Email, req.Token, req.NewPassword, ct);
            return ok
                ? Results.Ok(new { message = "Senha redefinida. Faça login novamente." })
                : Results.BadRequest(new { error = "invalid_or_expired_token" });
        });

        // US-103 — endereços (todos com JWT, sempre do usuário da claim).
        var addresses = api.MapGroup("/addresses").RequireAuthorization();

        addresses.MapGet("/", async (ClaimsPrincipal user, AccountService svc, CancellationToken ct) =>
        {
            var id = CurrentUserId(user);
            if (id is null) return Results.NotFound(new { error = "user_not_found" });
            var list = await svc.ListAddressesAsync(id.Value, ct);
            return Results.Ok(list.Select(ToDto).ToList());
        });

        addresses.MapPost("/", async (CreateAddressRequest req, ClaimsPrincipal user, AccountService svc, CancellationToken ct) =>
        {
            var errors = new List<string>();
            if (string.IsNullOrWhiteSpace(req.Street)) errors.Add("street é obrigatório");
            if (string.IsNullOrWhiteSpace(req.City)) errors.Add("city é obrigatório");
            if (string.IsNullOrWhiteSpace(req.ZipCode)) errors.Add("zipCode é obrigatório");
            if (errors.Count > 0) return ValidationError([.. errors]);
            var id = CurrentUserId(user);
            if (id is null) return Results.NotFound(new { error = "user_not_found" });
            var address = await svc.CreateAddressAsync(id.Value, ToData(req), ct);
            return Results.Created($"/api/account/addresses/{address.Id}", ToDto(address));
        });

        addresses.MapPut("/{id:guid}", async (Guid id, UpdateAddressRequest req, ClaimsPrincipal user, AccountService svc, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            var updated = await svc.UpdateAddressAsync(userId.Value, id, ToData(req), ct);
            return updated is null
                ? Results.NotFound(new { error = "address_not_found" })
                : Results.Ok(ToDto(updated));
        });

        addresses.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal user, AccountService svc, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            var result = await svc.DeleteAddressAsync(userId.Value, id, ct);
            return result == DeleteAddressResult.Deleted
                ? Results.NoContent()
                : Results.NotFound(new { error = "address_not_found" });
        });

        addresses.MapPost("/{id:guid}/default", async (Guid id, ClaimsPrincipal user, AccountService svc, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            var updated = await svc.SetDefaultAddressAsync(userId.Value, id, ct);
            return updated is null
                ? Results.NotFound(new { error = "address_not_found" })
                : Results.Ok(ToDto(updated));
        });
    }

    private static AddressData ToData(CreateAddressRequest r) => new(
        r.Label, r.Street, r.Number, r.Complement, r.Neighborhood, r.City, r.State,
        r.ZipCode, r.Latitude, r.Longitude, r.IsDefault);

    private static AddressData ToData(UpdateAddressRequest r) => new(
        r.Label, r.Street, r.Number, r.Complement, r.Neighborhood, r.City, r.State,
        r.ZipCode, r.Latitude, r.Longitude, r.IsDefault);
}
