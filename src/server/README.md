# Pizzaria Digital — BFF (.NET 10) — Sprint S0 + S1 + S2 + S3

Solução: `Pizzaria.slnx` · Projetos: `src/Pizzaria.Bff` (ASP.NET Core Minimal API)
e `tests/Pizzaria.Bff.Tests` (xUnit + WebApplicationFactory).
Escopo S0: US-003/PIZ-16 (auth JWT + refresh com rotação + loja na sessão),
US-004/PIZ-17 (outbox transacional), US-006/PIZ-19 (logs, health, correlation id).
Escopo S1 (primeira parte — SÓ loja e catálogo): US-201/PIZ-24 (seleção de loja),
US-202/PIZ-25 (home da loja), US-203/PIZ-26 (cardápio por categoria + busca),
US-204/PIZ-27 (disponibilidade/"86").
Escopo S1 (segunda parte — conta): US-101/PIZ-21 (cadastro/login/perfil),
US-102/PIZ-22 (senha: troca + recuperação), US-103/PIZ-23 (endereços).
Login Google adiado (sem credenciais OAuth) — ver "Decisões".
Escopo S2: US-301–US-304/PIZ-28–PIZ-31 (montador e carrinho) + US-401/PIZ-32.
Escopo S3: US-402/PIZ-33 (checkout), US-501/PIZ-34 (Pix via Mercado Pago),
US-502/PIZ-35 (cartão online tokenizado e VR/VA), US-503/PIZ-36 (webhook
assinado e idempotente), US-504/PIZ-37 (pagamento na entrega/retirada).
Sem Mercado Pago real (sem credenciais — o BFF usa o fake em dev), sem
entrega terceirizada — S3 usa o fake; a validação real é trabalho futuro.

## ✅ STATUS — S3 CHECKOUT/PAGAMENTO IMPLEMENTADO EM 05/12/2026

US-402/501/502/503/504 implementadas no BFF (`Checkout/` +
`Api/Endpoints/CheckoutEndpoints.cs`): preview com bloqueios (86, divergência
de preço, fora da área, pedido mínimo, endereço sem coordenadas), criação de
pedido com snapshot e carrinho consumido, Pix e cartão via Mercado Pago
(fake em dev), webhook HMAC-SHA256 idempotente como única fonte de
confirmação, pagamento na entrega/retirada (dinheiro com troco, cartão na
maquininha). Detalhes e resultados de verificação em `../S3-BACKEND.md`.
**Pendente: os testes xUnit nunca rodaram nesta VM** (o testhost do .NET não
conecta nem com timeout de 300s, 7 tentativas — 140 testes no total agora);
rodar `dotnet test` no CI ou numa máquina com mais recursos. A validação
nesta VM foi por smoke test (`dotnet run` + `smoke_s3.py`, 55 PASS, 0 FAIL)
— ver `S3-BACKEND.md`.

## ✅ STATUS — S1 CONTA IMPLEMENTADA EM 05/12/2026

US-101/102/103 implementadas no BFF (`Account/` + `Api/Endpoints/AccountEndpoints.cs`):
cadastro com auto-login, login por e-mail OU celular, perfil, troca e recuperação
de senha, CRUD de endereços com padrão, persistência da loja preferida
(`PreferredStoreId`). Detalhes e resultados de verificação em
`../S1-ACCOUNT-BACKEND.md`. **Pendente: os testes xUnit nunca rodaram nesta VM**
(o testhost do .NET não conecta nem com timeout de 300s, 4 tentativas);
rodar `dotnet test` no CI ou numa máquina com mais recursos. A validação nesta
VM foi por smoke test (`dotnet run` + curl) — ver `S1-ACCOUNT-BACKEND.md`.

## ✅ STATUS — RESTORE DESBLOQUEADO EM 05/12/2026

O bloqueio abaixo foi resolvido na manhã de 05/12/2026: Miguel aprovou a retentativa,
`dotnet restore` passou em 1m18s, `dotnet build` com 0 erros/0 avisos, e o smoke test
do BFF passou (login JWT, rotação de refresh, sessão de loja, outbox, health/ready,
correlation id) — ver `../S0-STATUS.md`. **Pendente: os testes xUnit nunca rodaram
nesta VM** (o testhost do .NET não conecta nem com timeout de 300s, 3 tentativas);
rodar `dotnet test` no CI ou numa máquina com mais recursos.

Histórico do bloqueio (resolvido): em 05/12/2026, `dotnet add package Microsoft.EntityFrameworkCore`
(e InMemory/Npgsql) falhou 3× com timeout de 100s no `api.nuget.org/v3/index.json`,
enquanto `curl -sI` retornava `HTTP/1.1 200 OK` — provável proxy/lentidão.

## Verificação (rodar após o restore ser aprovado)

```bash
export DOTNET_ROOT=~/.dotnet PATH=$PATH:~/.dotnet DOTNET_CLI_TELEMETRY_OPTOUT=1 TMPDIR=~/tmp-dotnet
cd src/server
dotnet build    # esperado: 0 erros
dotnet test     # esperado: 71 testes (17 S0 + 18 loja/catálogo + 36 conta)
```

Smoke test (dev, InMemory — `ASPNETCORE_ENVIRONMENT=Development`):

```bash
dotnet run --project src/Pizzaria.Bff          # http://localhost:5276
curl -s http://localhost:5276/health
curl -s http://localhost:5276/info
curl -s -X POST http://localhost:5276/auth/login \
  -H 'Content-Type: application/json' \
  -d '{"email":"admin@pizzaria.local","password":"Admin@123"}'
# refresh: POST /auth/refresh com o refreshToken; o 2º uso do MESMO refresh deve dar 401
# (e revogar a família — o refresh novo também passa a dar 401)
curl -s -H "Authorization: Bearer <ACCESS>" http://localhost:5276/session/store
curl -s -X POST -H "Authorization: Bearer <ACCESS>" -H 'Content-Type: application/json' \
  -d '{"storeId":"centro"}' http://localhost:5276/session/store
curl -s -i http://localhost:5276/health -H 'X-Correlation-Id: teste-123'  # header ecoado
```

## Endpoints

| Método | Rota | Auth | Descrição |
|---|---|---|---|
| GET | `/` , `/info` | não | nome/versão (0.1.0-s0), ambiente, provider do banco |
| GET | `/health` | não | liveness |
| GET | `/health/ready` | não | readiness — `DbContext.CanConnectAsync()` (503 se o banco cair) |
| POST | `/auth/login` | não | demo user; retorna access JWT (15 min) + refresh opaco |
| POST | `/auth/refresh` | não | rotação; reuso revoga a família inteira |
| POST | `/auth/logout` | sim | revoga o refresh informado |
| GET | `/me` | sim | prova de JWT válido |
| GET | `/stores` | não | 2 lojas demo: Centro (Aberta), Jardins (Fechada) |
| POST | `/session/store` | sim | `{storeId}` — 404 p/ loja inexistente |
| GET | `/session/store` | sim | loja atual (`storeId: null` antes de escolher) |
| POST | `/outbox/demo` | sim | grava evento no outbox (202); login/logout já geram `UserLoggedIn`/`UserLoggedOut` |
| GET | `/api/stores?lat=&lng=` | não | lojas da rede, ordenadas por distância (haversine, km, 1 casa) com lat/lng ou por nome sem; `distanceKm: null` sem lat/lng |
| GET | `/api/stores/{id}` | não | detalhe da loja ou 404 `store_not_found` |
| GET | `/api/stores/{id}/home` | não | loja + `promotions: []` + `categories: ["salgada","doce","vegetariana"]` + `stamps: {current: 0, goal: 10}` + `lastOrder: null` |
| GET | `/api/stores/{id}/menu?category=&q=` | não | SÓ itens disponíveis; categoria inválida → 400, loja inexistente → 404; `q` casa nome/descrição/ingredientes (case-insensitive, sem acentos) |
| POST | `/api/stores/{id}/menu/{itemId}/availability` | sim | `{available: bool}` — pausa ("86") / reativa item; 404 loja/item |
| POST | `/api/account/register` | não | cadastro + auto-login; 201 `{user, accessToken, refreshToken, accessExpiresAt}`; e-mail duplicado → 409 `email_already_registered` |
| GET | `/api/account/me` | sim | perfil `{id, name, email, phone, createdAt}` |
| PUT | `/api/account/me` | sim | atualiza nome/telefone (e-mail NÃO muda — fora de escopo) |
| POST | `/api/account/password-change` | sim | `{currentPassword, newPassword}`; senha atual errada → 400 `invalid_current_password` |
| POST | `/api/account/password-reset/request` | não | sempre 200 (sem enumeração); em Development inclui `devResetToken` |
| POST | `/api/account/password-reset/confirm` | não | `{email, token, newPassword}`; inválido/expirado/usado → 400; revoga todos os refresh tokens |
| GET | `/api/account/addresses` | sim | lista (padrão primeiro, depois mais recentes) |
| POST | `/api/account/addresses` | sim | 201; rua/cidade/CEP obrigatórios; 1º vira padrão; `isDefault=true` move o padrão |
| PUT | `/api/account/addresses/{id}` | sim | 200; endereço de outro usuário → 404 (não vaza existência) |
| DELETE | `/api/account/addresses/{id}` | sim | 204; se era o padrão, promove o mais antigo restante |
| POST | `/api/account/addresses/{id}/default` | sim | 200; marca o endereço como padrão |
| POST | `/api/checkout/preview` | sim | preview do checkout: 200 mesmo bloqueado (`blocked[]` + `canCheckout:false`); bloqueios: `item_unavailable` (86), `price_changed`, `out_of_delivery_area`, `below_min_order`, `address_required`, `address_without_coordinates`, `empty_cart` |
| POST | `/api/checkout/orders` | sim | cria o pedido: 201; bloqueado → 400 `checkout_blocked` (mesmos códigos); carrinho vazio → 400 `empty_cart`; cartão sem token → 400 `missing_card_token` |
| GET | `/api/orders` | sim | meus pedidos (resumo, mais recentes primeiro) |
| GET | `/api/orders/{id}` | sim | pedido completo + itens + pagamento; outro usuário → 404 |
| POST | `/api/payments/mercadopago/webhook` | não | webhook MP: assinatura HMAC-SHA256 (`x-signature`, segredo `MercadoPago:WebhookSecret`); inválida → 401; payload inválido → 400; idempotente por payment id; aprovado → pedido `confirmed` + `OrderPaid` |

- **Catálogo (S1): entidades EF `Store` e `MenuItem`** (`Catalog/CatalogEntities.cs`,
  DbSets + índices + FK `StoreId` em `AppDbContext`, seed via `HasData`). Chave
  composta `(StoreId, Id)`: os mesmos 3 itens demo existem nas 2 lojas. Seed usa
  SÓ os 3 itens de `apps/web/src/data/menu.ts` (Margherita 49,90 vegetariana,
  Calabresa 54,90 salgada, Chocolate com Morango 59,90 doce); lojas `centro`
  (Aberta, -23.5505/-46.6333) e `jardins` (Fechada, -23.5750/-46.6667, endereço
  seed demo — placeholder, não verificado). **Postgres real NÃO validado**
  (sem Docker nesta VM; só InMemory) — ingredientes mapeados como `text[]`.
- **Home honesta (US-202):** `promotions: []` — o motor de promoções é S5/US-801,
  não inventar promoções. `stamps 0/10` e `lastOrder: null` são honestos sem
  conta logada (US-101 adiada); passam a vir do usuário/pedidos com US-101/US-501.
- **"86" provisório (US-204):** `POST .../availability` exige só JWT válido (demo
  S0). Papéis de admin chegam em S4 (US-1002/US-1003); até lá qualquer usuário
  autenticado pode pausar um item — limitação conhecida, documentada no código.
- **S0 intacto:** `GET /stores` (catálogo estático) e `/session/store` não foram
  alterados; a duplicação loja-estática × EF é dívida conhecida, a unificar
  quando a persistência da sessão chegar (S1).
- **Conta (S1, US-101–US-103): entidades EF `AppUser`, `Address` e
  `PasswordResetToken`** (`Account/AccountEntities.cs`, DbSets + índices em
  `AppDbContext`). E-mail único (normalizado p/ minúsculas) e telefone único
  (só dígitos). **Senha: PBKDF2** (`Rfc2898DeriveBytes.Pbkdf2`, SHA-512, 210k
  iterações, salt 32 B, hash 32 B), formato `iterations.saltBase64.hashBase64`
  — nunca texto claro; sem Identity, sem pacote NuGet novo.
- **Login (`POST /auth/login`, estendido):** o campo `email` aceita e-mail OU
  celular (celular normalizado p/ só dígitos). Ordem: 1) usuário real; se
  existe mas a senha está errada → 401 SEM cair no demo; 2) fallback do
  usuário demo **SOMENTE em Development** (código S0 intacto). Fora de
  Development não existe demo. Login real emite `UserLoggedIn` no outbox como
  o demo; cadastro emite `UserRegistered` na mesma transação (US-004).
- **Recuperação de senha (US-102):** token opaco de uso único, expiração 1h,
  persiste-se SÓ o hash SHA-256; confirmar marca `UsedAt` e **revoga todos os
  refresh tokens** do usuário. `POST /password-reset/request` responde sempre
  200 (sem enumeração de usuário). **Em Development** a resposta inclui
  `devResetToken` e o token é logado — **SÓ dev**: não há serviço real de
  e-mail aqui e nenhum envio é fingido. **Fora de Development o token NUNCA
  aparece na resposta** (o envio real é trabalho futuro).
- **Endereços (US-103):** sempre do usuário da claim; outro usuário → 404
  (não vaza existência). Primeiro endereço vira padrão automaticamente;
  `isDefault=true` move o padrão; ao excluir o padrão, o mais antigo restante
  é promovido. `isDefault=false` no endereço padrão é ignorado (invariante:
  sempre há um padrão quando há endereços).
- **Loja preferida persistida (US-101 + sessão):** `POST /session/store`
  continua atualizando a sessão em memória (S0, vale p/ demo e como fallback)
  e AGORA persiste `AppUser.PreferredStoreId` p/ usuários reais; `GET
  /session/store` **prefere o valor persistido** quando houver (sobrevive a
  restart e a múltiplas instâncias; em divergência o persistido vence).
  A dívida "loja estática × EF" segue: o catálogo S0 (`GET /stores`) ainda não
  foi unificado com o EF (`GET /api/stores`).
- **Google login ADIADO (US-101):** não implementado — sem credenciais OAuth.
  `AppUser.AuthProvider` (default `"email"`) e `ExternalId` são só o ponto de
  extensão p/ o futuro fluxo Google. **Troca de e-mail fora de escopo** nesta
  etapa (exigiria re-verificação); `PUT /api/account/me` ignora o campo email.
- **Testes (S1 loja/catálogo):** 18 testes novos em `tests/Pizzaria.Bff.Tests/StoreCatalogTests.cs`
  (14 leitura + 4 disponibilidade), total 35 com os 17 da S0. **Verificação
  pendente — ver "Pendências" (testhost não conecta nesta VM).**
- **Testes (S1 conta):** 36 testes novos em
  `tests/Pizzaria.Bff.Tests/AccountTests.cs` (8 registro + 7 login real + 4
  perfil + 7 senha + 8 endereços + 2 persistência da loja), total 71 com os
  35 anteriores. **Verificação pendente — ver "Pendências" (testhost não
  conecta nesta VM).**
- **Checkout e pagamento (S3, US-402/US-501–US-504): entidades EF `Order`,
  `OrderItem`, `Payment` e `ProcessedWebhook`** (`Checkout/CheckoutEntities.cs`,
  DbSets + índices em `AppDbContext`). Pedido guarda snapshot dos itens e o
  carrinho é consumido na criação; `Payment` nunca guarda dados de cartão
  (só token via MercadoPago.js, no máximo os últimos 4 dígitos se o provedor
  devolver); `ProcessedWebhook.MercadoPagoPaymentId` único = idempotência.
- **Frete por zona (S3, seed/provisório):** haversine loja→endereço, 0–3 km
  R$ 5,00; 3–6 km R$ 8,00; acima de 6 km fora da área (retirada sempre
  disponível). Pedido mínimo R$ 25,00 (subtotal, sem frete). ETA: entrega
  40–60 min (etaMinutes 50), retirada 25 min. Endereço sem coordenadas NÃO
  usa distância 0 — delivery é bloqueado (`address_without_coordinates`).
  Valores a confirmar com a operação, como os preços da S2.
- **Mercado Pago (S3, US-501–US-503): SEM CREDENCIAIS neste repositório —
  nenhuma foi inventada.** `IMercadoPagoClient` + `FakeMercadoPagoClient`
  (dev: payment id `fake-...`, QR Code e copia-e-cola fictícios, expiração
  30 min, cartão aprovado exceto token `tok_rejected`) + `MercadoPagoHttpClient`
  (real, via API REST, NÃO VALIDADO — só valida com AccessToken sandbox/
  produção). Sem `MercadoPago:AccessToken` o DI registra o fake e loga aviso;
  a inicialização nunca falha por falta de credencial. Sem
  `MercadoPago:WebhookSecret` o webhook retorna 401 (assinatura não verificável).
  Config em `appsettings.json` (vazio + comentários) e
  `appsettings.Development.json` (só o `WebhookSecret` placeholder de dev,
  como a chave JWT dev, p/ validar a assinatura localmente).
- **Webhook (S3, US-503):** HMAC-SHA256 sobre o manifesto
  `id:{data.id};request-id:{x-request-id};ts:{ts};` (header `x-signature`
  `ts=...,v1=...`). A fonte de verdade é a consulta ao provedor
  (`GetPaymentAsync`), nunca o payload. Aprovado de pedido
  `awaiting_payment` → `confirmed` + `OrderPaid` no outbox (mesma transação);
  reprocessar o mesmo payment id → 200 sem mudar nada. Cartão aprovado pelo
  provedor NÃO confirma o pedido na criação — só o webhook confirma.
  Pagamento na entrega/retirada confirma na hora (sem Mercado Pago).
- **Testes (S3):** 23 testes novos em `tests/Pizzaria.Bff.Tests/CheckoutTests.cs`
  (preview, bloqueios, criação pix/cartão/dinheiro/maquininha, webhook
  assinatura/idempotência, isolamento por usuário), total 140 com os 117
  anteriores. **Verificação pendente — ver "Pendências" (testhost não
  conecta nesta VM).** Smoke test: `src/server/smoke_s3.py` (55 PASS).

## Decisões (S1 — loja e catálogo)

- **Refresh token: persistido no banco** (`RefreshTokens`, só o hash SHA-256), não
  em memória — sobrevive a restart e permite revogação por família. Rotação a cada
  uso; reuso de token rotacionado = roubo suspeito → revoga a família inteira.
- **Usuário demo é placeholder**: `admin@pizzaria.local` / senha só em
  `appsettings.Development.json` (`Admin@123`). Identidade real em S1.
- **Loja na sessão: em memória** (`ConcurrentDictionary<userId, storeId>`).
  Persistência em S1 com o cadastro de lojas/usuários.
- **Outbox**: tabela `OutboxMessages` (Id, Type, Payload JSON, CreatedAt,
  PublishedAt, Attempts), escrita na **mesma transação** da operação (login/logout
  e `/outbox/demo`). `OutboxPublisher` (BackgroundService, polling 2 s, lote 20)
  publica via `IEventPublisher` em memória (log + lista observável nos testes);
  falha incrementa `Attempts`, desiste após 5 tentativas. Transporte real (broker)
  é decisão de S1+.
- **Observabilidade**: Serilog JSON compacto no console (`CorrelationId` no escopo
  via `LogContext`); middleware lê/gera `X-Correlation-Id` e o devolve no response.
- **Banco**: `Database:Provider` — `Postgres` (padrão, `ConnectionStrings:Default`
  aponta p/ `Host=db` do docker-compose) ou `InMemory` (dev/testes sem Postgres;
  `appsettings.Development.json` já usa InMemory). **Postgres real NÃO foi validado**
  (sem Docker daemon/Postgres nesta VM; validação pendente com o compose no ar).
- **JWT**: chave via `Jwt:Key` (appsettings ou env `Jwt__Key`); sem chave válida
  (<32 chars) fora de Development a app falha na inicialização de propósito.
  Chave de Development é placeholder e nunca deve ir p/ produção.
- **Testes**: 17 testes de integração via `WebApplicationFactory`, cada factory com
  banco InMemory isolado. Validam: login 401/OK, rotação + reuso (401 e família
  revogada), logout, 401 sem JWT, lojas/sessão, publicação do outbox
  (`UserLoggedIn` e `DemoEvent`, com `PublishedAt` preenchido), health/readiness,
  correlation id (ecoado e gerado). **Não validam Postgres real.**

## Configuração

`appsettings.json` (padrão Postgres `Host=db`) + `appsettings.Development.json`
(InMemory + demo user + chave JWT dev). Env: `ConnectionStrings__Default`,
`Jwt__Key`, `Database__Provider` (`Postgres`|`InMemory`), `ASPNETCORE_ENVIRONMENT`.

## Pendências / bloqueios

1. **Aprovar e retentar `dotnet restore` / `dotnet add`** (NuGet timeout 100 s,
   ver topo). Sem isso não há build, testes nem smoke test. *(Resolvido em
   2026-12-05 — ver S0-STATUS.md; manter até a próxima revisão do README.)*
2. Validar contra **Postgres real** (docker-compose, outro agente) — hoje só
   InMemory foi previsto nos testes.
3. S1: identidade real, persistência da loja na sessão, transporte do outbox.
   *(Identidade real e persistência da loja feitas em 05/12/2026 — US-101/102/103;
   transporte do outbox segue pendente.)*
4. **Testes xUnit S3 (23 novos, total 140) não executados nesta VM** — o testhost
   do .NET não conecta (mesma limitação da S0/S1/S2, 7 tentativas em 2026-12-05:
   `vstest.console process failed to connect to testhost process after 300
   seconds`, VSTEST_CONNECTION_TIMEOUT=300). Rodar `dotnet test` no CI ou numa
   máquina com mais recursos; a validação nesta VM foi feita por smoke test
   (`dotnet run` + `smoke_s3.py`, 55 PASS, 0 FAIL) — ver S3-BACKEND.md.
5. **Mercado Pago real não validado** (sem credenciais): criação real de
   pagamento, assinatura real do webhook e tokenização real via MercadoPago.js
   só validam com credenciais sandbox/produção. O fake cobre os fluxos, não
   o provedor.
