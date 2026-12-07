namespace Pizzaria.Bff.Account;

/// <summary>
/// Cliente da pizzaria (S1, US-101 / PIZ-21 — cadastro/login).
/// AuthProvider/ExternalId são o ponto de extensão do login Google (US-101, adiado:
/// sem credenciais OAuth; nenhum fluxo Google implementado aqui). Por enquanto só
/// existe "email" (cadastro com e-mail/celular + senha). Troca de e-mail NÃO está
/// incluída (exigiria re-verificação) — fora de escopo desta etapa.
/// E-mail é armazenado normalizado (minúsculas, sem espaços); telefone só dígitos.
/// </summary>
public sealed class AppUser
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }
    public required string Email { get; set; }
    public string? Phone { get; set; }
    /// <summary>
    /// CPF do cliente (S5, US-802), só dígitos (11), opcional. Usado pelo
    /// limite de uso de cupom por CPF: sem CPF, o limite é aplicado por
    /// UserId. Guardado normalizado (sem pontos/traço) na edição de perfil.
    /// </summary>
    public string? Cpf { get; set; }
    /// <summary>
    /// Consentimento LGPD (S6, US-104): quando o usuário aceitou os termos
    /// de uso e a política de privacidade, e qual versão do texto
    /// ("v1" — ver <see cref="AccountService.ConsentVersionCurrent"/>).
    /// Null = sem consentimento registrado (contas criadas antes da S6).
    /// </summary>
    public DateTimeOffset? ConsentGivenAt { get; set; }
    /// <summary>Versão do texto de consentimento aceito ("v1").</summary>
    public string? ConsentVersion { get; set; }
    /// <summary>Hash PBKDF2 (SHA-512, 210k iterações) — nunca texto claro. Ver <see cref="PasswordHasher"/>.</summary>
    public required string PasswordHash { get; set; }
    /// <summary>Provedor de autenticação: "email" (único implementado). "google" é extensão futura.</summary>
    public string AuthProvider { get; set; } = "email";
    /// <summary>Id externo do provedor (ex.: sub do Google). Null para contas "email".</summary>
    public string? ExternalId { get; set; }
    /// <summary>
    /// Papel do usuário (S4, US-1002 — ver <see cref="Admin.UserRoles"/>).
    /// "customer" (padrão) | "store_admin" | "network_admin". Cadastro sempre
    /// cria "customer"; a promoção é feita por um NetworkAdmin (ou seed no banco).
    /// </summary>
    public string Role { get; set; } = Admin.UserRoles.Customer;
    /// <summary>Loja do StoreAdmin (AppUser.StoreId). Null p/ customer e network_admin.</summary>
    public string? StoreId { get; set; }
    /// <summary>Loja preferida (id do catálogo, ex.: "centro"). Persistida pelo POST /session/store.</summary>
    public string? PreferredStoreId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public ICollection<Address> Addresses { get; set; } = [];
    public ICollection<PasswordResetToken> PasswordResetTokens { get; set; } = [];
}

/// <summary>
/// Endereço de entrega do cliente (S1, US-103 / PIZ-23).
/// Regras: o primeiro endereço vira padrão automaticamente; isDefault=true move o
/// padrão; ao excluir o padrão, o mais antigo restante é promovido a padrão.
/// </summary>
public sealed class Address
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required Guid UserId { get; set; }
    public string? Label { get; set; }
    public required string Street { get; set; }
    public string? Number { get; set; }
    public string? Complement { get; set; }
    public string? Neighborhood { get; set; }
    public required string City { get; set; }
    public string? State { get; set; }
    public required string ZipCode { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public bool IsDefault { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public AppUser? User { get; set; }
}

/// <summary>
/// Token de recuperação de senha (S1, US-102 / PIZ-22). Opaco, uso único, expira em
/// 1h. Persiste-se SOMENTE o hash SHA-256 do token — o valor legível nunca é gravado.
/// </summary>
public sealed class PasswordResetToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required Guid UserId { get; set; }
    public required string TokenHash { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public AppUser? User { get; set; }
}
