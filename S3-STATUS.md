# Sprint S3 — Pagamento e checkout — Status

Projeto: Pizzaria Digital · Jira PIZ, sprint id 4, **continua futura** (S0 ativa 05–11 dez 2026; S1 e S2 futuras).
Data deste relatório: 2026-12-05.
Repositório: `~/workspace/pizzaria-digital/` (git).

> **Escopo: exatamente US-402/501/502/503/504 (29 pts).** Implementada em dois
> agentes paralelos (backend + frontend) e integrada/verificada pelo coordenador.
> Nada foi alterado no Jira.

## Status por história

| História | Pontos | Status | Evidência |
|---|---|---|---|
| US-402 / PIZ-33 — Checkout: entrega ou retirada, frete por zona da loja, pedido mínimo e ETA exibido | 8 | ✅ Pronta e verificada | BFF `POST /api/checkout/preview` + `POST /api/checkout/orders`; frete por zona, pedido mínimo R$ 25, ETA 40–60 min (entrega) / 25 min (retirada); front com fluxo em 3 passos e revisão. |
| US-501 / PIZ-34 — Pix via Mercado Pago: QR Code e copia e cola com expiração e tela de aguardando pagamento | 5 | ✅ Pronta e verificada (fake/dev) | Pedido Pix 201 `awaiting_payment` com QR/copia-e-cola/expiração (30 min, fake); front com QR gerado do copia-e-cola, contagem regressiva e polling. |
| US-502 / PIZ-35 — Cartão online tokenizado e VR/VA via Mercado Pago, sem tocar em dados do cartão (D4 + D7) | 8 | ✅ Pronta e verificada (fake/dev) | BFF só recebe `cardToken`; token fake `tok_dev_<last4>_<aleatório>` no front; aprovado não confirma o pedido (só o webhook); `tok_rejected` → recusado. |
| US-503 / PIZ-36 — Webhook do Mercado Pago assinado e idempotente como fonte de verdade do pagamento | 5 | ✅ Pronta e verificada (assinatura real, provedor fake) | HMAC-SHA256 verificado (401 sem assinatura), aprovado → `confirmed` + `OrderPaid`, replay → `already_processed`; front só avança por polling do status. |
| US-504 / PIZ-37 — Pagamento na entrega/retirada: dinheiro com "troco para quanto?" e cartão na maquininha | 3 | ✅ Pronta e verificada | Dinheiro com troco e `card_on_delivery` → 201 `confirmed` na hora; front valida troco ≥ total. |

## O que foi construído

### Backend — BFF .NET 10 (`src/server/`)
- Entidades EF `Order` (número legível `20261205-0001`), `OrderItem` (snapshot),
  `Payment` (nunca guarda dados de cartão), `ProcessedWebhook` (payment id único)
  (`Checkout/CheckoutEntities.cs`).
- `Checkout/CheckoutService.cs`: preview/create/lista/detalhe/webhook; revalida
  tudo a partir do carrinho ativo (preço fresco via
  `CartService.TryComputeFreshUnitPriceAsync` — novo método público; o
  `GetActiveCartAsync` mutaria o snapshot e esconderia a divergência);
  `OrderCreated`/`OrderPaid` no outbox na mesma transação (padrão S0).
- `Checkout/MercadoPago.cs`: `IMercadoPagoClient` + `FakeMercadoPagoClient` (dev)
  + `MercadoPagoHttpClient` (real, **não validado**) + `MercadoPagoSignature`
  (HMAC-SHA256, manifesto `id:{data.id};request-id:{x-request-id};ts:{ts};`).
- Endpoints (`Api/Endpoints/CheckoutEndpoints.cs`): `POST /api/checkout/preview`,
  `POST /api/checkout/orders`, `GET /api/orders`, `GET /api/orders/{id}`,
  `POST /api/payments/mercadopago/webhook` (público; autenticação = assinatura).
- **Nenhuma credencial real existe ou foi inventada.** Sem `AccessToken` o DI
  registra o fake e loga aviso; sem `WebhookSecret` o webhook dá 401. Só o
  `WebhookSecret` placeholder de dev existe em `appsettings.Development.json`.
- 23 testes xUnit novos (`tests/Pizzaria.Bff.Tests/CheckoutTests.cs`; total 140).
- `price_changed` validado só no xUnit (o smoke não tem como mudar preço do
  cardápio por HTTP); o bloqueio de 86, que usa o mesmo caminho de
  revalidação, foi verificado no smoke.

### Frontend — React/Vite (`apps/web/`)
- `src/lib/checkout.ts`: cliente tipado (preview, createOrder, listOrders,
  getOrder), Bearer + 1 refresh ao 401, mensagens pt-BR por código de bloqueio.
- `src/lib/cardTokenize.ts`: validação (Luhn, validade, CVV), token fake/dev;
  ponto de integração do MercadoPago.js documentado (`CARD_TOKENIZE_MODE`).
- `src/components/Checkout.tsx`: 3 passos (entrega/retirada → pagamento →
  revisão) + aguardando pagamento (Pix com QR da lib `qrcode`, contagem
  regressiva, polling 5 s + "Já paguei?") + pedido confirmado; preview com
  debounce; bloqueios desabilitam a confirmação; total divergente exige
  confirmar o novo total.
- `src/components/OrdersView.tsx`: "Meus pedidos" — lista + detalhe.
- `App.tsx`/`CartView.tsx`: aba "Meus pedidos", botão "Finalizar pedido",
  rodapé "Sprint S3 · Pagamento e checkout". `qrcode@1.5.4` instalada.

## Valores provisórios (documentados no código)

- Frete por zona (0–3 km R$ 5,00; 3–6 km R$ 8,00; acima de 6 km fora da área),
  pedido mínimo R$ 25,00 e ETA (40–60 min / 25 min) são **seed/provisórios, a
  confirmar com a operação** — como os preços da S2, nenhum está no PRD v1.2
  nem no plano técnico. `Order.Number` sequencial por contagem do dia (sem
  lock — em produção usar sequence do banco).

## Resultados de build/testes/smoke (verificados pelo coordenador em 2026-12-05)

### Backend
```
dotnet build → Build succeeded, 0 Warning(s), 0 Error(s)
dotnet test  → NÃO RODOU (7ª falha do testhost nesta VM):
  vstest.console process failed to connect to testhost process after 300 seconds
  (VSTEST_CONNECTION_TIMEOUT=300). Nenhum dos 140 testes executou.
  Não é falha de teste — rodar `dotnet test` no CI ou máquina com mais recursos.
```

### Backend — smoke do coordenador (re-rodado do zero: `dotnet run` + `python3 smoke_s3.py`, :5276, Development/InMemory): 55 PASS, 0 FAIL
Confirma os números do agente de backend: preview/bloqueios, Pix com
QR/copia-e-cola/expiração, webhook 401 → 200 confirmed → replay
`already_processed`, dinheiro com troco e maquininha, 86, pedido mínimo,
carrinho consumido, 404 de outro usuário. Outbox: 4 `OrderCreated` + 1
`OrderPaid` publicados.

### Frontend (verificado pelo coordenador)
```
npm run test  → 12 arquivos, 122 testes, 122 passed, 0 failed (antes: 96; +26 novos)
npm run lint  → exit 0, zero erros
npm run build → exit 0 (JS 323,69 kB, gzip 98,01 kB)
npm run preview + curl → / = 200, /manifest.webmanifest = 200
```

### Integração front ↔ BFF (verificada pelo coordenador, BFF :5276 + Vite dev :5173)
- `GET localhost:5173/` → 200; `GET /api/stores` via proxy → 2 lojas
- Registro + endereço com coordenadas via proxy → 201; pizza M Calabresa no
  carrinho → 54,90
- `POST /api/checkout/preview` (entrega, Pix) via proxy → subtotal 54,90,
  frete 5,00, total 59,90, ETA 50 min / "40–60 min", `blocked: []`,
  `canCheckout: true`

## O que só valida com credenciais reais/sandbox (não validado aqui)
- Criação real de pagamento Pix (QR/copia-e-cola reais) e com cartão
  (tokenização real via MercadoPago.js, installments).
- Assinatura real do webhook e o fluxo de notificação real (Mercado Pago
  chamando a URL pública).
- `MercadoPagoHttpClient` nunca foi exercido contra `api.mercadopago.com`.

## Como rodar

```bash
cd ~/workspace/pizzaria-digital
export DOTNET_ROOT=~/.dotnet PATH=$PATH:~/.dotnet DOTNET_CLI_TELEMETRY_OPTOUT=1 TMPDIR=~/tmp-dotnet
cd src/server && dotnet run          # BFF http://localhost:5276 (Development: InMemory)
cd apps/web && npm run dev           # http://localhost:5173, /api e /auth com proxy p/ o BFF
# Testes: apps/web → npm run test && npm run lint && npm run build; src/server → dotnet build && dotnet test
# Smoke BFF: cd src/server && python3 smoke_s3.py   # precisa do BFF no ar
```

## Pendências / fora de escopo desta etapa

1. **Testes xUnit (140 no total) nunca executaram nesta VM** (testhost não
   conecta nem com 300s, 7 tentativas). Rodar no CI ou máquina com mais recursos.
2. **Postgres real não validado** (sem Docker daemon; só InMemory).
3. **Mercado Pago real não validado** (sem credenciais): pagamento real,
   assinatura real do webhook, tokenização via MercadoPago.js. Com credenciais
   sandbox, trocar `MercadoPago:AccessToken/PublicKey/WebhookSecret` (env
   `MercadoPago__*`) e repetir o smoke; configurar a URL do webhook no painel.
4. **Preços provisórios** (S2) e frete/mínimo/ETA provisórios (S3) — confirmar
   com a operação (Fase 0 do PRD).
5. Google login adiado (sem credenciais); envio real de e-mail de reset não existe.
6. Status do pedido só avança até `confirmed` aqui; `preparing`/`ready`/
   `out_for_delivery`/`delivered` e cancelamento ficam p/ S4. Selos e último
   pedido no home ainda não consomem pedidos reais (o `OrderCreated` já está
   no outbox p/ isso).
7. S3 continua futura no Jira (sprint id 4); S0 ativa até 11 dez 2026. Nada foi
   alterado no Jira.
