using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Account;
using Pizzaria.Bff.Admin;
using Pizzaria.Bff.Carts;
using Pizzaria.Bff.Catalog;
using Pizzaria.Bff.Checkout;
using Pizzaria.Bff.Delivery;

namespace Pizzaria.Bff.Infrastructure.Data;

/// <summary>Mensagem do outbox transacional (US-004 / PIZ-17).</summary>
public sealed class OutboxMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Type { get; set; }
    public required string Payload { get; set; } // JSON
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? PublishedAt { get; set; }
    public int Attempts { get; set; }
}

/// <summary>Refresh token opaco persistido (US-003 / PIZ-16). Guarda-se apenas o hash SHA-256 do token.</summary>
public sealed class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string TokenHash { get; set; }
    public required string UserId { get; set; }
    public required Guid FamilyId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public string? ReplacedByTokenHash { get; set; }
    public bool IsRevoked => RevokedAt is not null;
    public bool IsExpired => DateTimeOffset.UtcNow >= ExpiresAt;
    public bool IsActive => !IsRevoked && !IsExpired;
}

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Store> Stores => Set<Store>();
    public DbSet<MenuItem> MenuItems => Set<MenuItem>();
    public DbSet<AppUser> AppUsers => Set<AppUser>();
    public DbSet<Address> Addresses => Set<Address>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Cart> Carts => Set<Cart>();
    public DbSet<CartItem> CartItems => Set<CartItem>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<ProcessedWebhook> ProcessedWebhooks => Set<ProcessedWebhook>();
    public DbSet<Refund> Refunds => Set<Refund>();
    public DbSet<Delivery.DeliveryZone> DeliveryZones => Set<Delivery.DeliveryZone>();
    public DbSet<Delivery.Dispatch> Dispatches => Set<Delivery.Dispatch>();
    public DbSet<Admin.Promotion> Promotions => Set<Admin.Promotion>();
    // S5 (US-701–US-704, US-801/US-802, US-901/US-902).
    public DbSet<OrderEvent> OrderEvents => Set<OrderEvent>();
    public DbSet<Delivery.DeliveryEvent> DeliveryEvents => Set<Delivery.DeliveryEvent>();
    public DbSet<Push.PushSubscription> PushSubscriptions => Set<Push.PushSubscription>();
    public DbSet<Push.PushDelivery> PushDeliveries => Set<Push.PushDelivery>();
    public DbSet<Notifications.NotificationLog> NotificationLogs => Set<Notifications.NotificationLog>();
    public DbSet<Coupon> Coupons => Set<Coupon>();
    public DbSet<CouponUse> CouponUses => Set<CouponUse>();
    public DbSet<Loyalty.LoyaltyStamp> LoyaltyStamps => Set<Loyalty.LoyaltyStamp>();
    // S6 (US-903): resgates da pizza grátis.
    public DbSet<Loyalty.LoyaltyRedemption> LoyaltyRedemptions => Set<Loyalty.LoyaltyRedemption>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OutboxMessage>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Type).HasMaxLength(200).IsRequired();
            e.Property(x => x.Payload).IsRequired();
            e.HasIndex(x => x.PublishedAt);
            e.HasIndex(x => x.CreatedAt);
        });
        modelBuilder.Entity<RefreshToken>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.TokenHash).HasMaxLength(128).IsRequired();
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.FamilyId);
            e.Property(x => x.UserId).HasMaxLength(200).IsRequired();
        });
        // Conta do cliente (S1, US-101–US-103 / PIZ-21–PIZ-23).
        modelBuilder.Entity<AppUser>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Email).HasMaxLength(320).IsRequired();
            e.HasIndex(x => x.Email).IsUnique();
            e.Property(x => x.Phone).HasMaxLength(30);
            e.HasIndex(x => x.Phone).IsUnique();
            e.Property(x => x.PasswordHash).HasMaxLength(200).IsRequired();
            e.Property(x => x.AuthProvider).HasMaxLength(50).IsRequired();
            e.Property(x => x.ExternalId).HasMaxLength(200);
            e.Property(x => x.Role).HasMaxLength(30).IsRequired();
            e.Property(x => x.StoreId).HasMaxLength(50);
            e.Property(x => x.PreferredStoreId).HasMaxLength(50);
            // CPF (S5, US-802): só dígitos, opcional.
            e.Property(x => x.Cpf).HasMaxLength(14);
            // Consentimento LGPD (S6, US-104).
            e.Property(x => x.ConsentVersion).HasMaxLength(20);
        });
        modelBuilder.Entity<Address>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.User).WithMany(u => u.Addresses).HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Label).HasMaxLength(100);
            e.Property(x => x.Street).HasMaxLength(300).IsRequired();
            e.Property(x => x.Number).HasMaxLength(20);
            e.Property(x => x.Complement).HasMaxLength(200);
            e.Property(x => x.Neighborhood).HasMaxLength(200);
            e.Property(x => x.City).HasMaxLength(200).IsRequired();
            e.Property(x => x.State).HasMaxLength(50);
            e.Property(x => x.ZipCode).HasMaxLength(20).IsRequired();
            e.HasIndex(x => x.UserId);
        });
        modelBuilder.Entity<PasswordResetToken>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.User).WithMany(u => u.PasswordResetTokens).HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.TokenHash).HasMaxLength(128).IsRequired();
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => x.ExpiresAt);
        });
        // Catálogo: lojas + cardápio (S1, US-201–US-204 / PIZ-24–PIZ-27).
        modelBuilder.Entity<Store>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(50).IsRequired();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Address).HasMaxLength(300).IsRequired();
            e.Property(x => x.Hours).HasMaxLength(100).IsRequired();
            e.HasData(CatalogSeed.Stores);
        });
        modelBuilder.Entity<MenuItem>(e =>
        {
            // Chave composta: os mesmos 3 itens demo existem nas 2 lojas.
            e.HasKey(x => new { x.StoreId, x.Id });
            e.HasOne(x => x.Store).WithMany(s => s.MenuItems).HasForeignKey(x => x.StoreId);
            e.Property(x => x.StoreId).HasMaxLength(50).IsRequired();
            e.Property(x => x.Id).HasMaxLength(50).IsRequired();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Description).HasMaxLength(500).IsRequired();
            e.Property(x => x.Price).HasColumnType("decimal(10,2)");
            e.Property(x => x.Category).HasMaxLength(50).IsRequired();
            e.HasIndex(x => x.Category);
            e.HasIndex(x => x.Available);
            e.HasIndex(x => x.StoreId);
            e.HasData(CatalogSeed.MenuItems);
        });
        // Carrinho (S2, US-301–US-304): produtos avulsos + carrinho/itens.
        modelBuilder.Entity<Product>(e =>
        {
            // Chave composta: os mesmos 9 produtos demo existem nas 2 lojas.
            e.HasKey(x => new { x.StoreId, x.Id });
            e.HasOne(x => x.Store).WithMany().HasForeignKey(x => x.StoreId);
            e.Property(x => x.StoreId).HasMaxLength(50).IsRequired();
            e.Property(x => x.Id).HasMaxLength(50).IsRequired();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Description).HasMaxLength(500).IsRequired();
            e.Property(x => x.Price).HasColumnType("decimal(10,2)");
            e.Property(x => x.Kind).HasMaxLength(50).IsRequired();
            e.HasIndex(x => x.Kind);
            e.HasIndex(x => x.Available);
            e.HasIndex(x => x.StoreId);
            e.HasData(ProductSeed.ProductsFor(CatalogSeed.Stores.Select(s => s.Id).ToArray()));
        });
        modelBuilder.Entity<Cart>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.StoreId).HasMaxLength(50).IsRequired();
            // Um carrinho ativo por usuário+loja.
            e.HasIndex(x => new { x.UserId, x.StoreId }).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => x.UpdatedAt);
        });
        modelBuilder.Entity<CartItem>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Cart).WithMany(c => c.Items).HasForeignKey(x => x.CartId)
                .OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
            e.Property(x => x.UnitPrice).HasColumnType("decimal(10,2)");
            e.Property(x => x.Size).HasMaxLength(2);
            e.Property(x => x.Dough).HasMaxLength(20);
            e.Property(x => x.Crust).HasMaxLength(50);
            e.Property(x => x.CrustName).HasMaxLength(100);
            e.Property(x => x.ProductId).HasMaxLength(50);
            e.Property(x => x.ProductName).HasMaxLength(200);
            e.HasIndex(x => x.CartId);
        });
        // Checkout / pedidos (S3, US-402/US-501–US-504).
        modelBuilder.Entity<Order>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Number).HasMaxLength(20).IsRequired();
            e.HasIndex(x => x.Number);
            e.Property(x => x.StoreId).HasMaxLength(50).IsRequired();
            e.Property(x => x.Fulfillment).HasMaxLength(20).IsRequired();
            e.Property(x => x.Status).HasMaxLength(30).IsRequired();
            e.Property(x => x.Subtotal).HasColumnType("decimal(10,2)");
            e.Property(x => x.DeliveryFee).HasColumnType("decimal(10,2)");
            e.Property(x => x.Total).HasColumnType("decimal(10,2)");
            e.Property(x => x.EtaLabel).HasMaxLength(50).IsRequired();
            e.Property(x => x.PickupCode).HasMaxLength(4);
            e.Property(x => x.CancellationReason).HasMaxLength(500);
            e.Property(x => x.CancelledByUserId).HasMaxLength(200);
            // Descontos (S5, US-801/US-802).
            e.Property(x => x.PromotionDiscount).HasColumnType("decimal(10,2)");
            e.Property(x => x.CouponDiscount).HasColumnType("decimal(10,2)");
            e.Property(x => x.CouponCode).HasMaxLength(50);
            // Resgate de fidelidade (S6, US-903 — D2).
            e.Property(x => x.LoyaltyDiscount).HasColumnType("decimal(10,2)");
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => x.CreatedAt);
        });
        // Linha do tempo do pedido (S5, US-701).
        modelBuilder.Entity<OrderEvent>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Order).WithMany().HasForeignKey(x => x.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Status).HasMaxLength(30).IsRequired();
            e.HasIndex(x => x.OrderId);
            e.HasIndex(x => x.At);
        });
        modelBuilder.Entity<OrderItem>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Order).WithMany(o => o.Items).HasForeignKey(x => x.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Description).HasMaxLength(500).IsRequired();
            e.Property(x => x.UnitPrice).HasColumnType("decimal(10,2)");
            e.HasIndex(x => x.OrderId);
        });
        modelBuilder.Entity<Payment>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Order).WithOne(o => o.Payment).HasForeignKey<Payment>(x => x.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Method).HasMaxLength(30).IsRequired();
            e.Property(x => x.Status).HasMaxLength(30).IsRequired();
            e.Property(x => x.MercadoPagoPaymentId).HasMaxLength(100);
            e.HasIndex(x => x.MercadoPagoPaymentId);
            e.Property(x => x.ChangeFor).HasColumnType("decimal(10,2)");
            e.Property(x => x.CardLastFour).HasMaxLength(4);
            e.HasIndex(x => x.OrderId).IsUnique();
        });
        modelBuilder.Entity<ProcessedWebhook>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.MercadoPagoPaymentId).HasMaxLength(100).IsRequired();
            // Unicidade = idempotência do webhook (US-503).
            e.HasIndex(x => x.MercadoPagoPaymentId).IsUnique();
            e.Property(x => x.Result).HasMaxLength(50).IsRequired();
            e.HasIndex(x => x.ReceivedAt);
        });
        // Estorno (S4, US-505).
        modelBuilder.Entity<Refund>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Order).WithMany().HasForeignKey(x => x.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Method).HasMaxLength(30).IsRequired();
            e.Property(x => x.Status).HasMaxLength(30).IsRequired();
            e.Property(x => x.Amount).HasColumnType("decimal(10,2)");
            e.Property(x => x.MercadoPagoPaymentId).HasMaxLength(100);
            e.Property(x => x.ProviderRefundId).HasMaxLength(100);
            e.HasIndex(x => x.OrderId);
        });
        // Zonas de entrega (S4, US-601) — seed = regras provisórias da S3.
        modelBuilder.Entity<DeliveryZone>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.StoreId).HasMaxLength(50).IsRequired();
            e.Property(x => x.Fee).HasColumnType("decimal(10,2)");
            e.HasIndex(x => x.StoreId);
            e.HasData(DeliveryZoneSeed.Zones);
        });
        // Acionamento do parceiro de entrega (S4, US-602).
        modelBuilder.Entity<Dispatch>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Order).WithMany().HasForeignKey(x => x.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.OrderId).IsUnique();
            e.Property(x => x.Partner).HasMaxLength(100).IsRequired();
            e.Property(x => x.TrackingCode).HasMaxLength(100).IsRequired();
            e.Property(x => x.Status).HasMaxLength(30).IsRequired();
            // Prova de entrega (S5, US-702).
            e.Property(x => x.ProofType).HasMaxLength(20);
            e.Property(x => x.ProofDetail).HasMaxLength(500);
            e.HasIndex(x => x.TrackingCode);
        });
        // Eventos do parceiro de entrega (S5, US-702).
        modelBuilder.Entity<DeliveryEvent>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Dispatch).WithMany().HasForeignKey(x => x.DispatchId)
                .OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Event).HasMaxLength(20).IsRequired();
            e.Property(x => x.ProofType).HasMaxLength(20);
            e.Property(x => x.ProofDetail).HasMaxLength(500);
            e.HasIndex(x => x.OrderId);
            e.HasIndex(x => x.DispatchId);
            e.HasIndex(x => x.At);
        });
        // Promoções por loja (S4, US-1002).
        modelBuilder.Entity<Promotion>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.StoreId).HasMaxLength(50).IsRequired();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.DiscountType).HasMaxLength(20).IsRequired();
            e.Property(x => x.DiscountValue).HasColumnType("decimal(10,2)");
            // Escopo da promoção automática (S5, US-801).
            e.Property(x => x.Weekdays).HasMaxLength(30);
            e.Property(x => x.Size).HasMaxLength(2);
            e.Property(x => x.Category).HasMaxLength(50);
            e.HasIndex(x => x.StoreId);
            e.HasIndex(x => x.Active);
        });
        // Web Push (S5, US-703).
        modelBuilder.Entity<Push.PushSubscription>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.UserId).HasMaxLength(200).IsRequired();
            e.Property(x => x.Endpoint).HasMaxLength(500).IsRequired();
            e.Property(x => x.P256dh).HasMaxLength(200).IsRequired();
            e.Property(x => x.Auth).HasMaxLength(200).IsRequired();
            e.HasIndex(x => new { x.UserId, x.Endpoint }).IsUnique();
            e.HasIndex(x => x.UserId);
        });
        modelBuilder.Entity<Push.PushDelivery>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Status).HasMaxLength(30).IsRequired();
            e.Property(x => x.Title).HasMaxLength(200).IsRequired();
            e.Property(x => x.Body).HasMaxLength(500).IsRequired();
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => x.OrderId);
            e.HasIndex(x => x.SentAt);
        });
        // Notificações transacionais (S5, US-704).
        modelBuilder.Entity<Notifications.NotificationLog>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Channel).HasMaxLength(20).IsRequired();
            e.Property(x => x.Kind).HasMaxLength(30).IsRequired();
            e.Property(x => x.Recipient).HasMaxLength(320).IsRequired();
            e.Property(x => x.Content).HasMaxLength(1000).IsRequired();
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => x.OrderId);
            e.HasIndex(x => x.SentAt);
        });
        // Cupons (S5, US-802).
        modelBuilder.Entity<Coupon>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Code).HasMaxLength(50).IsRequired();
            e.HasIndex(x => x.Code).IsUnique();
            e.Property(x => x.DiscountType).HasMaxLength(20).IsRequired();
            e.Property(x => x.DiscountValue).HasColumnType("decimal(10,2)");
            e.HasIndex(x => x.Active);
            e.HasIndex(x => x.ValidTo);
        });
        modelBuilder.Entity<CouponUse>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Coupon).WithMany().HasForeignKey(x => x.CouponId)
                .OnDelete(DeleteBehavior.Cascade);
            // Um pedido usa cada cupom no máximo 1 vez (idempotência do uso).
            e.HasIndex(x => new { x.CouponId, x.OrderId }).IsUnique();
            e.Property(x => x.Cpf).HasMaxLength(14);
            e.HasIndex(x => x.CouponId);
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => x.UsedAt);
        });
        // Selos de fidelidade (S5, US-901 — D2: 1 selo por pedido, nunca 2).
        modelBuilder.Entity<Loyalty.LoyaltyStamp>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderId).IsUnique();
            e.HasIndex(x => x.UserId);
            e.Property(x => x.Source).HasMaxLength(30).IsRequired();
            e.HasIndex(x => x.EarnedAt);
            // Resgate (S6, US-903): selo consumido tem RedeemedAt + RedemptionId.
            e.HasIndex(x => x.RedemptionId);
        });
        // Resgates da pizza grátis (S6, US-903 — D2).
        modelBuilder.Entity<Loyalty.LoyaltyRedemption>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderId).IsUnique();
            e.HasIndex(x => x.UserId);
            e.Property(x => x.FlavorId).HasMaxLength(50).IsRequired();
            e.Property(x => x.FlavorName).HasMaxLength(200).IsRequired();
            e.Property(x => x.StoreId).HasMaxLength(50).IsRequired();
            e.HasIndex(x => x.RedeemedAt);
        });
    }
}
