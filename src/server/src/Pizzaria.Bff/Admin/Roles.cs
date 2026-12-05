namespace Pizzaria.Bff.Admin;

/// <summary>
/// Papéis de usuário (S4, US-1002). Desenho mínimo, documentado:
/// - "customer" (padrão): cliente da pizzaria. Só vê/mexe nos próprios dados
///   (pedidos, endereços, carrinho). Não acessa KDS nem admin.
/// - "store_admin": administrador/atendente de UMA loja (AppUser.StoreId).
///   Acessa o KDS e o admin SÓ da própria loja (cardápio, preços, promoções,
///   zonas, cancelamento com justificativa). Não mexe em outra loja.
/// - "network_admin": administrador da rede. Acessa KDS e admin de TODAS as
///   lojas e pode atribuir papéis (POST /api/admin/users/{id}/role).
///
/// Fonte de verdade: AppUser.Role/StoreId NO BANCO — os endpoints admin/KDS
/// leem o papel do banco a cada requisição (ver AdminAuth), não só da claim
/// do JWT. A claim "role" do token é informativa (o front pode exibir o
/// papel sem outra chamada); trocar o papel no banco vale na hora, sem
/// precisar de novo login. Não há provedor de identidade externo: os papéis
/// vivem em AppUser, sem inventar nada. Google login continua adiado.
///
/// Bootstrap: não existe auto-promoção — o primeiro NetworkAdmin é criado
/// por seed direto no banco (UPDATE AppUser SET Role='network_admin'), e a
/// partir dele os demais papéis são atribuídos pelo endpoint de papéis.
/// Em Development, o login demo S0 ("demo-...") é tratado como NetworkAdmin
/// (é a conta admin demo histórica); fora de Development não existe demo.
/// </summary>
public static class UserRoles
{
    public const string Customer = "customer";
    public const string StoreAdmin = "store_admin";
    public const string NetworkAdmin = "network_admin";

    public static readonly string[] All = [Customer, StoreAdmin, NetworkAdmin];

    public static bool IsValid(string? role) =>
        role is not null && All.Contains(role, StringComparer.Ordinal);

    public static bool IsAdmin(string? role) => role is StoreAdmin or NetworkAdmin;
}
