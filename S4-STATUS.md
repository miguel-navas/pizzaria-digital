# Sprint S4 — Entrega, KDS e admin — Status

Projeto: Pizzaria Digital · Jira PIZ, sprint id 5, **continua futura** (S0 ativa 05–11 dez 2026; S1–S3 futuras).
Data deste relatório: 2026-12-05.
Repositório: `~/workspace/pizzaria-digital/` (git).

> **Escopo: exatamente US-505/601/602/603/1001/1002/1003 (40 pts).** Implementada em dois
> agentes paralelos (backend + frontend) e integrada/verificada pelo coordenador.
> Nada foi alterado no Jira.

## Status por história

| História | Pontos | Status | Evidência |
|---|---|---|---|
| US-505 / PIZ-38 — Cancelamento com estorno automático (Pix/cartão) conforme o status | 5 | ✅ Pronta e verificada | `POST /api/orders/{id}/cancel`; regra por status; Pix pago → `refunded` com estorno aprovado (fake); Pix não pago → `cancelled` sem estorno; cliente não cancela `preparing` (403). |
| US-601 / PIZ-39 — Zonas de entrega por loja: CEP/raio, taxa e bloqueio fora da área | 5 | ✅ Pronta e verificada | `DeliveryZone` + seed = regras da S3; `GET /api/stores/{id}/delivery-zones` (público) + CRUD admin; preview/checkout usam as zonas; fora da área bloqueia. |
| US-602 / PIZ-40 — Acionamento do parceiro de entrega quando o pedido fica "Pronto" (D5) | 8 | ✅ Pronta e verificada (fake/dev) | `IDeliveryPartnerClient` + `FakeDeliveryPartnerClient` (`EntregaFake`, rastreio `FAKE-…`); acionamento automático e idempotente ao ficar `ready`; `GET /api/orders/{id}/delivery`. |
| US-603 / PIZ-41 — Retirada no balcão: código de 4 dígitos/QR, aviso "pronto para retirar" e confirmação pelo atendente | 3 | ✅ Pronta e verificada | `PickupCode` de 4 dígitos gerado na criação (só dono e KDS veem); front exibe código grande + QR e banner "Pronto para retirar"; código errado 400, certo → `picked_up`. |
| US-1001 / PIZ-52 — KDS da cozinha por loja: fila por tempo, aceitar/recusar, avançar status e imprimir comanda | 8 | ✅ Pronta e verificada | Fila por loja ordenada por tempo com `elapsedMinutes`; aceitar/recusar (motivo obrigatório)/avançar; ticket com dados da comanda (sem impressora real). |
| US-1002 / PIZ-53 — Admin de cardápio, preços e promoções por loja, com papéis por loja e da rede (D6) | 8 | ✅ Pronta e verificada | CRUD de item de cardápio, produto e promoção por loja; papéis `customer`/`store_admin`/`network_admin` cumpridos (loja só mexe na própria). |
| US-1003 / PIZ-54 — Pausar item em 1 clique no admin/KDS refletindo na hora no app do cliente | 3 | ✅ Pronta e verificada | `POST .../toggle-availability`; pausa some do menu público na hora e reativar devolve; cliente recebe 403 no toggle. |

## O que foi construído

### Backend — BFF .NET 10 (`src/server/`)
- Entidades novas: `DeliveryZone` (loja, km mín/máx, taxa, ativa), `Dispatch` (pedido único,
  parceiro, rastreio, status), `Refund` (pedido, meio, valor integral, status, ids do provedor),
  `Promotion` (loja, nome, `percent` 0–100 | `fixed` > 0, validade, ativa); `Order` ganhou
  `PickupCode`, `CancellationReason`, `CancelledAt` e status `cancelled`/`refunded`/`picked_up`.
- `Checkout/OrderOperationsService.cs`: cancelamento, KDS, retirada e acionamento do parceiro;
  outbox na mesma transação (`OrderCancelled`, `OrderPreparing`, `OrderReady`,
  `DeliveryDispatched`, `OrderOutForDelivery`, `OrderPickedUp`).
- `Delivery/DeliveryZoneService.cs` (frete por zona, validação de sobreposição — tocar no
  limite não conta), `Delivery/DeliveryPartner.cs` (`IDeliveryPartnerClient` + fake),
  `Admin/AdminService.cs` + `Admin/Roles.cs` + `Api/Endpoints/AdminAuth.cs`.
- `MercadoPago.cs`: `IMercadoPagoClient.RefundPaymentAsync` + fake (sempre aprovado,
  `fake-refund-…`) + real (`POST /v1/payments/{id}/refunds`, **não validado**, sem credenciais).
- `CheckoutService.cs`: frete agora vem das `DeliveryZones` ativas da loja (regra fixa 5/8 da
  S3 removida); pedido de retirada ganha `PickupCode` na criação (1000–9999, único entre
  retiradas ativas).
- Papéis: `AppUser.Role` (`customer` padrão | `store_admin` com `StoreId` | `network_admin`) e
  claims `role`/`store_id` no JWT (informativas; fonte de verdade é o banco, lido a cada
  requisição). `GET /api/account/me` devolve `role` e `storeId`. Bootstrap: primeiro
  NetworkAdmin por seed direto no banco; depois, `POST /api/admin/users/{id}/role` (só
  NetworkAdmin). Em Development, o login demo S0 vale como NetworkAdmin.
- Endpoints novos: `POST /api/orders/{id}/cancel`, `GET /api/orders/{id}/delivery`,
  `GET /api/stores/{id}/delivery-zones` + CRUD em `/api/admin/stores/{id}/delivery-zones`,
  KDS em `/api/stores/{id}/kds` (`/queue`, `/orders/{id}`, `/accept`, `/reject`, `/advance`,
  `/confirm-pickup`, `/ticket`), admin em `/api/admin/stores/{id}` (`/menu`, `/products`,
  `/promotions`, `/users/{id}/role`), `POST /api/stores/{id}/menu/{itemId}/toggle-availability`.
  `POST .../menu/{itemId}/availability` agora exige admin (antes: qualquer autenticado — limitação
  da S1, fechada aqui). Detalhe do pedido inclui `pickupCode` só para o dono.
- 23 testes xUnit novos (`tests/Pizzaria.Bff.Tests/Sprint4Tests.cs`; total de `[Fact]` no
  suite: 139).

### Frontend — React/Vite (`apps/web/`)
- `src/lib/s4.ts`: cliente tipado (cancelamento, zonas, entrega, KDS, retirada, admin);
  tipos estendidos em `lib/checkout.ts` (`pickupCode`, `delivery`, `refund`, status novos) e
  `lib/auth.ts` (`User.role`/`storeId`).
- `components/DeliveryZones.tsx` (US-601): faixas/taxas da loja e mensagem de fora da área.
- `components/KitchenView.tsx` (US-1001): fila mais antiga primeiro, tempo decorrido ao vivo
  (poll 30 s), Aceitar / Recusar (com motivo) / Avançar, comanda imprimível (`window.print` +
  CSS `@media print` que só mostra a comanda).
- `components/PickupConfirmView.tsx` (US-603): tela do atendente — retiradas prontas da loja,
  campo de 4 dígitos e confirmação.
- `components/AdminView.tsx` (US-1002/1003): cardápio (criar/editar nome, descrição, preço,
  categoria), promoções (nome, desconto % e validade) e Pausar/Ativar em 1 clique com
  feedback otimista; `store_admin` vê só a própria loja (seletor travado).
- `OrdersView.tsx`: cancelar com confirmação + regra de estorno + resultado; parceiro/rastreio;
  código de 4 dígitos grande + QR (lib `qrcode`) + banner "Pronto para retirar".
  `Checkout.tsx`: zonas no passo de entrega. `App.tsx`: abas Cozinha/Retirada/Administração
  (login), zonas na tela da loja, rodapé "Sprint S4".
- 45 testes Vitest novos (6 arquivos: `s4.test.ts`, `OrdersView.s4.test.tsx`,
  `KitchenView.test.tsx`, `DeliveryZones.test.tsx`, `PickupConfirmView.test.tsx`,
  `AdminView.test.tsx`).

## Regras decididas

### Cancelamento por status (US-505)
- Cliente dono pode cancelar: `awaiting_payment`, `confirmed`.
- Admin pode cancelar também `preparing` (sem motivo obrigatório) e `ready`/`out_for_delivery`
  — estes dois últimos **somente com justificativa** (`reason` obrigatório → 400
  `cancellation_reason_required` sem ele).
- Cliente NÃO pode cancelar `preparing`/`ready`/`out_for_delivery` (403).
- `delivered` / `picked_up` / `cancelled` / `refunded` nunca cancelam (400
  `order_not_cancellable`). Não-dono e não-admin → 404 (sem vazar existência).
- **Estorno**: se pago online (Payment `approved`, Pix ou cartão), estorna o TOTAL pelo
  Mercado Pago (fake em dev) e o pedido fica `refunded`, com linha em `Refund`. Pagamento na
  entrega/retirada (dinheiro/maquininha, pendente) ou Pix nunca pago → `cancelled` sem estorno.
- Se o provedor recusar/falhar o estorno, **nada muda** (502 `payment_refund_failed`).
- KDS `reject` usa o mesmo caminho (motivo obrigatório; se já pago, estorna).

### Zonas (US-601)
- Seed reaproveita exatamente a S3 (0–3 km R$ 5,00; 3–6 km R$ 8,00; acima fora da área),
  provisório. Checkout/preview usam as zonas da loja; sobreposição validada.

### Parceiro (US-602)
- Acionamento automático quando o pedido de entrega fica `ready` (KDS → advance),
  idempotente por pedido (um `Dispatch` por pedido). Rastreamento detalhado é S5 — aqui só
  acionamento e status (parceiro, rastreio, status).

### Retirada (US-603)
- Código de 4 dígitos, único entre pedidos de retirada ativos, gerado pelo servidor. Só o
  dono (detalhe do pedido) e o atendente/KDS o veem. Confirmação valida o código
  (`ready` → `picked_up`).

### Papéis e promoções (US-1002)
- `customer`: só os próprios dados. `store_admin`: KDS + admin **só da própria loja**
  (outra loja → 403). `network_admin`: todas as lojas + atribuir papéis.
- Promoção mínima (`percent` 0–100 | `fixed` > 0, validade, ativa), sem recorte por
  item/categoria. **O checkout NÃO aplica desconto nesta sprint** — motor de promoções é S5
  (US-801). Criar uma promoção não muda nenhum preço.

### Comanda (US-1001)
- O endpoint de ticket devolve os dados da comanda (número, loja, itens, endereço, código de
  retirada, total, pagamento). **Não existe impressora real** — a impressão/exibição é do front.

## Valores provisórios (documentados no código)

- Frete por zona (0–3 km R$ 5,00; 3–6 km R$ 8,00; acima de 6 km fora da área), pedido
  mínimo R$ 25,00 e ETA (40–60 min / 25 min) continuam **seed/provisórios, a confirmar com
  a operação** — nenhum está no PRD v1.2 nem no plano técnico. A US-601 apenas formalizou
  esses valores como zonas por loja, sem inventar outros.

## Resultados de build/testes/smoke (verificados pelo coordenador em 2026-12-05)

### Backend
```
dotnet build → Build succeeded, 0 Warning(s), 0 Error(s)
dotnet test  → NÃO RODOU (8ª falha do testhost nesta VM):
  vstest.console process failed to connect to testhost process after 300 seconds
  (VSTEST_CONNECTION_TIMEOUT=300). Test Run Aborted; nenhum dos 139 testes executou.
  Não é falha de teste — rodar `dotnet test` no CI ou máquina com mais recursos.
```

### Backend — smoke do coordenador (re-rodado do zero: `dotnet run` + `python3 smoke_s4.py`, :5276, Development/InMemory): 56 PASS, 0 FAIL
Zonas seed (2, R$ 5/8) e CRUD com validação de sobreposição; fora da área bloqueia;
Pix não pago → `cancelled` sem estorno; Pix pago (webhook) → `refunded` com estorno
aprovado de R$ 49,90; cliente não cancela `preparing` (403); admin cancela `preparing`
(com e sem motivo) e `out_for_delivery` (com motivo); KDS reject com/sem motivo; fila,
accept, advance → `ready`, código de 4 dígitos no detalhe, código errado 400, ticket,
código certo → `picked_up`; delivery 404 antes do `ready`, dispatch `FAKE-…` ao ficar
`ready`, `ready` → `out_for_delivery`; admin cria item/promoção, cliente 403,
`store_admin` de centro em jardins 403; toggle pausa some do menu e reativar devolve;
`picked_up` não cancela. Primeira rodada do script teve 8 FAIL — todos por expectativas
erradas do próprio script (envelope `{order, dispatch}` do advance, regra de motivo só
para `ready`+, zona de teste sobreposta, preview com carrinho vazio); corrigido e
re-rodado do zero: 56/56.

Smokes dos agentes (scripts próprios em /tmp, não commitados): backend 22 PASS;
frontend 18/18 + 14/14 PASS (fluxo completo contra o BFF real).

### Frontend (verificado pelo coordenador)
```
npm run test  → 18 arquivos, 167 testes, 167 passed, 0 failed (antes: 122; +45 novos)
npm run lint  → exit 0, zero erros
npm run build → exit 0 (JS 350,21 kB, gzip 103,39 kB)
npm run preview + curl → / = 200 (verificado na S3; build desta sprint idem)
```

### Integração front ↔ BFF (verificada pelo coordenador, BFF :5276 + Vite dev :5173)
14 PASS, 0 FAIL (`/tmp/proxy_s4.py`): `GET /` → 200; `/api/stores` via proxy → 2 lojas;
zonas via proxy → 5/8; registro + endereço com coordenadas via proxy → 201; pizza M
Margherita no carrinho; preview entrega Pix via proxy → frete 5,00, total 54,90;
pedido retirada → 201 `confirmed` com `pickupCode` de 4 dígitos no detalhe; login demo
via `/auth` → 200; fila KDS via proxy com o pedido; accept → `preparing`; advance →
`ready`; cancel admin → 200.

## O que só valida com credenciais reais/sandbox (não validado aqui)
- Estorno real no Mercado Pago (`MercadoPagoHttpClient.RefundPaymentAsync` nunca exercido
  contra `api.mercadopago.com` — sem credenciais).
- Parceiro de entrega real (só existe o fake `EntregaFake`) e impressora real de comanda.
- `MercadoPagoHttpClient` segue sem validação real (S3).

## Como rodar

```bash
cd ~/workspace/pizzaria-digital
export DOTNET_ROOT=~/.dotnet PATH=$PATH:~/.dotnet DOTNET_CLI_TELEMETRY_OPTOUT=1 TMPDIR=~/tmp-dotnet
cd src/server && dotnet run --project src/Pizzaria.Bff/Pizzaria.Bff.csproj  # BFF http://localhost:5276 (Development: InMemory)
cd apps/web && npm run dev           # http://localhost:5173, /api e /auth com proxy p/ o BFF
# Testes: apps/web → npm run test && npm run lint && npm run build; src/server → dotnet build && dotnet test
# Smoke BFF: cd src/server && python3 smoke_s4.py   # precisa do BFF no ar
# Login demo (Development, NetworkAdmin): admin@pizzaria.local / Admin@123
# Primeiro NetworkAdmin real: seed direto no banco (UPDATE AppUser SET Role='network_admin')
```

## Pendências / fora de escopo desta etapa

1. **Testes xUnit (139 no total, 23 novos S4) nunca executaram nesta VM** (testhost não
   conecta nem com 300s, 8 tentativas). Rodar no CI ou máquina com mais recursos.
2. **Postgres real não validado** (sem Docker daemon; só InMemory).
3. **Mercado Pago real e parceiro real não validados** (sem credenciais).
4. **Preços provisórios** (S2) e frete/mínimo/ETA provisórios (S3/S4) — confirmar com a
   operação (Fase 0 do PRD).
5. Promoções não aplicam desconto no checkout (motor é S5/US-801); rastreamento detalhado
   da entrega e fidelidade são S5/S6.
6. Comportamento pré-existente (não é regressão S4): `GET /api/account/me` com o token do
   login demo devolve 404 `user_not_found` (o demo não é um `AppUser`); o token demo segue
   valendo como NetworkAdmin nos endpoints admin/KDS.
7. S4 continua futura no Jira (sprint id 5); S0 ativa até 11 dez 2026. Nada foi alterado no Jira.
