using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Pizzaria.Bff.Account;
using Pizzaria.Bff.Admin;
using Pizzaria.Bff.Api.Endpoints;
using Pizzaria.Bff.Auth;
using Pizzaria.Bff.Carts;
using Pizzaria.Bff.Checkout;
using Pizzaria.Bff.Delivery;
using Pizzaria.Bff.Infrastructure.Data;
using Pizzaria.Bff.Observability;
using Pizzaria.Bff.Outbox;
using Pizzaria.Bff.Stores;
using Serilog;
using Serilog.Formatting.Compact;

var builder = WebApplication.CreateBuilder(args);

// Logs estruturados em JSON com CorrelationId (US-006 / PIZ-19)
Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(builder.Configuration)
    .Enrich.FromLogContext()
    .Enrich.WithProperty("Application", "Pizzaria.Bff")
    .WriteTo.Console(new CompactJsonFormatter())
    .CreateLogger();
builder.Host.UseSerilog();

// JWT (US-003 / PIZ-16). Chave via Jwt:Key (appsettings ou env Jwt__Key); nunca commitar segredo real.
var jwt = builder.Configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
if (string.IsNullOrWhiteSpace(jwt.Key) || jwt.Key.Length < 32)
{
    if (builder.Environment.IsDevelopment())
    {
        jwt.Key = "dev-only-fallback-key-do-not-use-in-prod-0123456789abcdef";
        Log.Warning("Jwt:Key ausente/curta; usando chave fallback SOMENTE para Development");
    }
    else
    {
        throw new InvalidOperationException("Jwt:Key ausente ou curta (<32 caracteres). Defina via variável de ambiente Jwt__Key.");
    }
}
builder.Services.AddSingleton(jwt);
builder.Services.AddSingleton<TokenService>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<CartService>();
builder.Services.AddScoped<CheckoutService>();
// S4: zonas de entrega (US-601), operações de pedido/KDS (US-505/US-602/US-603/US-1001),
// admin de cardápio/promoções/papéis (US-1002/US-1003).
builder.Services.AddScoped<DeliveryZoneService>();
builder.Services.AddScoped<OrderOperationsService>();
builder.Services.AddScoped<AdminService>();
// Parceiro de entrega (S4, US-602 — D5): fake em dev; nenhum parceiro real.
builder.Services.AddSingleton<IDeliveryPartnerClient, FakeDeliveryPartnerClient>();

// Mercado Pago (S3, US-501–US-503): sem AccessToken registrado, usa o fake
// (dev) e loga aviso — a inicialização NUNCA falha por falta de credencial.
// Nenhuma credencial real existe neste repositório.
builder.Services.Configure<MercadoPagoOptions>(builder.Configuration.GetSection("MercadoPago"));
builder.Services.AddHttpClient<MercadoPagoHttpClient>();
builder.Services.AddSingleton<IMercadoPagoClient>(sp =>
{
    var opts = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<MercadoPagoOptions>>().Value;
    if (string.IsNullOrWhiteSpace(opts.AccessToken))
    {
        Log.Warning("MercadoPago:AccessToken ausente — usando FakeMercadoPagoClient (dev). Nenhum pagamento real será criado.");
        return new FakeMercadoPagoClient();
    }
    return sp.GetRequiredService<MercadoPagoHttpClient>();
});
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o => o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = jwt.Issuer,
        ValidAudience = jwt.Audience,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key)),
        ClockSkew = TimeSpan.FromSeconds(5),
    });
builder.Services.AddAuthorization();

// Banco: Postgres (padrão, docker-compose Host=db) ou InMemory (dev/testes sem Postgres).
var provider = builder.Configuration["Database:Provider"] ?? "Postgres";
var connectionString = builder.Configuration.GetConnectionString("Default");
if (string.Equals(provider, "InMemory", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase("pizzaria"));
}
else
{
    builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString));
}
Log.Information("Database provider: {Provider}", provider);

// Loja da sessão em memória (S0; persistência em S1) + outbox
builder.Services.AddSingleton<IStoreSessionService, InMemoryStoreSessionService>();
builder.Services.AddSingleton<IEventPublisher, InMemoryEventPublisher>();
builder.Services.AddHostedService<OutboxPublisher>();

var app = builder.Build();

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging();
app.UseAuthentication();
app.UseAuthorization();
app.MapAll();
app.MapCatalogEndpoints();
app.MapAccountEndpoints();
app.MapCartEndpoints();
app.MapCheckoutEndpoints();
app.MapMercadoPagoWebhook();
app.MapDeliveryZoneEndpoints();
app.MapOrderOperationsEndpoints();
app.MapKdsEndpoints();
app.MapAdminEndpoints();

// Garante o schema em dev/teste (InMemory) e tenta no Postgres; sem Postgres no ar,
// loga aviso e segue (readiness /health/ready reporta o problema).
try
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
}
catch (Exception ex)
{
    Log.Warning(ex, "Não foi possível criar/verificar o schema do banco na inicialização (provider={Provider}). Verifique /health/ready.", provider);
}

app.Run();

// Necessário para WebApplicationFactory nos testes de integração.
public partial class Program;
