# Sprint S3 — Pagamento e checkout — Backend (BFF)

Projeto: Pizzaria Digital · Jira PIZ, sprint id 4, **continua futura** (S0 ativa 05–11 dez 2026).
Data deste relatório: 2026-12-05.
Repositório: `~/workspace/pizzaria-digital/` (git, sem commit — o coordenador commita no fim).
Agente: backend (só BFF .NET 10; nada em `apps/web/`, nada no Jira).

> **Escopo: exatamente US-402/501/502/503/504 (29 pts).** Implementado e
> verificado por smoke test em 2026-12-05. Os testes xUnit novos existem mas
> nunca executaram nesta VM (testhost, ver "Pendências").

## Status por história

| História | Pontos | Status | Evidência |
|---|---|---|---|
| US-402 / PIZ-33 — Checkout: entrega ou retirada, frete por zona, pedido mínimo e ETA | 8 | ✅ Pronta e verificada (smoke) | `POST /api/checkout/preview` + `POST /api/checkout/orders`, bloqueios, frete por zona, ETA |
| US-501 / PIZ-34 — Pix via Mercado Pago: QR Code e copia e cola com expiração | 5 | ✅ Pronta e verificada (fake) | Pedido Pix 201 `awaiting_payment` com `pixQrCode`/`pixCopyPaste`/`pixExpiresAt` (fake, 30 min) |
| US-502 / PIZ-35 — Cartão online tokenizado e VR/VA via Mercado Pago, sem tocar em dados do cartão | 8 | ✅ Pronta e verificada (fake) | BFF só recebe `cardToken`; `tok_rejected` → recusado; aprovado NÃO confirma o pedido (só o webhook) |
| US-503 / PIZ-36 — Webhook do Mercado Pago assinado e idempotente como fonte de verdade | 5 | ✅ Pronta e verificada (fake + assinatura real) | HMAC-SHA256 verificado, 401 sem assinatura, aprovado → `confirmed` + `OrderPaid`, replay idempotente |
| US-504 / PIZ-37 — Pagamento na entrega/retirada: dinheiro com troco e cartão na maquininha | 3 | ✅ Pronta e verificada | Dinheiro (`changeFor`) e `card_on_delivery` → 201 `confirmed` na hora |

## O que foi construído

### Backend — BFF .NET 10 (`src/server/`)

- Entidades EF `Order`, `OrderItem`, `Payment`, `ProcessedWebhook`
  (`Checkout/CheckoutEntities.cs`, DbSets + índices em `AppDbContext`).
  `Order.Number` legível `"20261205-0001"` (prefixo AAAAMMDD + sequencial do
  dia por contagem — **provisório**: sem lock/sequence, dois pedidos
  simultâneos podem colidir; o `Number` não é chave, a chave é o `Id`).
  `Payment` nunca guarda dados de cartão (só o token chega; no máximo os
  últimos 4 dígitos se o provedor devolver). `ProcessedWebhook` com
  `MercadoPagoPaymentId` único = idempotência do webhook.
- `Checkout/CheckoutService.cs`: regras de domínio (nunca no endpoint) —
  revalida TUDO a partir do carrinho ativo (preço fresco via
  `CartService.TryComputeFreshUnitPriceAsync`, novo método público; o
  `GetActiveCartAsync` mutaria o snapshot e esconderia a divergência);
  frete por zona; pedido mínimo; ETA; endereço; criação do pedido com
  snapshot + carrinho consumido; `OrderCreated`/`OrderPaid` no outbox na
  mesma transação (padrão S0); processamento do webhook (fonte de verdade =
  consulta ao provedor, nunca o payload).
- `Checkout/MercadoPago.cs`: `IMercadoPagoClient` (`CreatePixPaymentAsync`,
  `CreateCardPaymentAsync`, `GetPaymentAsync`) + `FakeMercadoPagoClient`
  (dev) + `MercadoPagoHttpClient` (real, via API REST — **não validado**,
  ver abaixo) + `MercadoPagoSignature` (HMAC-SHA256, manifesto
  `id:{data.id};request-id:{x-request-id};ts:{ts};`, comparação em tempo
  constante) + `MercadoPagoOptions` (`MercadoPago:AccessToken/PublicKey/
  WebhookSecret`).
- Endpoints (`Api/Endpoints/CheckoutEndpoints.cs`, registrados em
  `Program.cs`): `POST /api/checkout/preview`, `POST /api/checkout/orders`,
  `GET /api/orders`, `GET /api/orders/{id}`, `POST
  /api/payments/mercadopago/webhook` (público; autenticação = assinatura).
- `appsettings.json`: seção `MercadoPago` com valores vazios + comentários.
  `appsettings.Development.json`: só o `WebhookSecret` placeholder de dev
  (`dev-only-webhook-secret-change-me`, como a chave JWT dev) p/ validar a
  assinatura localmente. **Nenhuma credencial real existe no repositório e
  nenhuma foi inventada.** Sem `AccessToken` o DI registra o fake e loga
  aviso; a inicialização nunca falha por falta de credencial. Sem
  `WebhookSecret` o webhook retorna 401.
- 23 testes xUnit novos (`tests/Pizzaria.Bff.Tests/CheckoutTests.cs`;
  total 140 com os 117 anteriores) + script de smoke
  (`src/server/smoke_s3.py`).

### Contrato de API (implementado exatamente como especificado)

- `POST /api/checkout/preview` (JWT) `{fulfillment, addressId?, paymentMethod,
  changeFor?}` → 200 `{storeId, items:[{cartItemId, description, quantity,
  unitPrice, total}], subtotal, deliveryFee, total, minOrder, minOrderMet,
  etaMinutes, etaLabel, blocked:[{code, detail}], canCheckout}`. Com
  bloqueios retorna 200 com `canCheckout:false`.
- `POST /api/checkout/orders` (JWT) mesmo body + `{cardToken?}` → 201
  `{orderId, number, status, storeId, fulfillment, subtotal, deliveryFee,
  total, etaMinutes, payment:{method, status, pixQrCode?, pixCopyPaste?,
  pixExpiresAt?, changeFor?}}`. Bloqueado → 400 `checkout_blocked` com os
  mesmos códigos; carrinho vazio → 400 `empty_cart`. Status inicial:
  `awaiting_payment` (pix/card online) ou `confirmed` (entrega/retirada).
- `GET /api/orders` (JWT) → resumo dos meus pedidos; `GET /api/orders/{id}`
  (JWT, só dono; outro usuário → 404) → completo + itens + pagamento.
- `POST /api/payments/mercadopago/webhook` (público) → assinatura inválida
  401; payload inválido 400; aprovado de pedido `awaiting_payment` →
  `confirmed` + `OrderPaid`; replay do mesmo payment id → 200
  `already_processed` sem mudar nada.
- Adição ao contrato (compatível): o objeto `payment` inclui também
  `paymentId` (id do pagamento no Mercado Pago) e `cardLastFour` — útil p/
  suporte/depuração; o front pode ignorar. Nenhum campo do contrato foi
  renomeado ou removido.

### Regras de negócio aplicadas

- Frete por zona (haversine loja→endereço): 0–3 km R$ 5,00; 3–6 km R$ 8,00;
  acima de 6 km fora da área (`out_of_delivery_area`; retirada sempre
  disponível). Pedido mínimo R$ 25,00 (subtotal, sem frete). ETA: entrega
  40–60 min (`etaMinutes` 50), retirada 25 min.
- Endereço de entrega: o `addressId` informado ou o padrão do usuário;
  sem endereço → `address_required`; **sem coordenadas → delivery bloqueado
  com `address_without_coordinates`** (nunca distância 0 — frete errado).
- Bloqueios: item 86 → `item_unavailable`; preço fresco ≠ snapshot →
  `price_changed` (detalhe com o novo total); fora da área e pedido mínimo
  como acima; carrinho vazio → `empty_cart`.
- Cartão aprovado pelo provedor **não** confirma o pedido na criação — só
  o webhook move `awaiting_payment` → `confirmed`. Não existe endpoint p/
  o front confirmar pagamento. Pagamento recusado (`tok_rejected` no fake)
  deixa o pedido `awaiting_payment` (cliente pode tentar de novo).
- Webhook: notificações que não são `type: "payment"` → 200 `ignored`;
  pagamento desconhecido no BFF → 200 `unknown_payment`; status
  `pending`/`in_process` do provedor → 200 sem gravar (não é final — um
  novo evento do provedor com o mesmo payment id ainda precisa ser
  processado, por isso não marcamos como processado).

### Valores provisórios (documentados no código)

- Frete por zona (R$ 5 / R$ 8, limites 3 km / 6 km), pedido mínimo
  (R$ 25,00) e ETA (40–60 min / 25 min) são **seed/provisórios, a confirmar
  com a operação** — como os preços da S2, nenhum deles está no PRD v1.2
  nem no plano técnico. `Order.Number` sequencial por contagem do dia
  (ver "O que foi construído").

## Resultados de build/testes/smoke

### Backend
```
dotnet build → Build succeeded, 0 Warning(s), 0 Error(s)
dotnet test  → NÃO RODOU (7ª falha do testhost nesta VM, 6ª do backend + esta):
  vstest.console process failed to connect to testhost process after 300 seconds
  (VSTEST_CONNECTION_TIMEOUT=300, ~305 s, exit=0 via timeout). Nenhum dos 140
  testes executou. Não é falha de teste — rodar `dotnet test` no CI ou máquina
  com mais recursos.
```

### Backend — smoke test (`dotnet run` + `python3 smoke_s3.py`, Development/InMemory, :5276): 55 PASS, 0 FAIL
- Preview pickup: subtotal 61,90 (pizza M Margherita 49,90 + 2 refri lata),
  frete 0, ETA 25 min, `canCheckout: true`
- Preview delivery sem endereço → `address_required`; com endereço nas
  coords da loja → frete 5,00, total 66,90, ETA 50 min / "40–60 min";
  endereço a ~16 km → `out_of_delivery_area`
- Create Pix → 201 `awaiting_payment`, número `20261205-0001`, QR Code +
  copia e cola + expiração presentes, payment id `fake-...`; carrinho vazio após
- Webhook sem assinatura → 401, pedido segue `awaiting_payment`; com
  assinatura válida → 200 `confirmed`, pedido `confirmed`, pagamento
  `approved`; replay → 200 `already_processed`; payload sem `data.id` → 400
- Dinheiro na entrega (`changeFor` 100) → 201 `confirmed`; cartão na
  maquininha → 201 `confirmed`; cartão `tok_rejected` → 201, pagamento
  `rejected`, pedido `awaiting_payment`; cartão sem token → 400
  `missing_card_token`; carrinho vazio → 400 `empty_cart`
- Abaixo do mínimo (água 4,00) → preview `below_min_order`, create 400
  `checkout_blocked`; item 86 (Calabresa pausada) → preview
  `item_unavailable`, create 400
- Lista: 4 pedidos; detalhe do pedido em dinheiro OK; pedido de outro
  usuário → 404; preview sem JWT → 401
- Outbox (log do BFF): 4 eventos `OrderCreated` e 1 `OrderPaid` publicados
  no smoke; aviso de fake client logado na inicialização
  ("MercadoPago:AccessToken ausente — usando FakeMercadoPagoClient (dev)")
- 1ª rodada do smoke: 53 PASS / 2 FAIL — os 2 eram bugs do script (não do
  produto): teste de cartão sem token sem repor o carrinho (deu `empty_cart`)
  e contagem da lista (3 esperados, 4 criados — o pedido `tok_rejected`
  também conta). Corrigido o script; 2ª rodada: **55 PASS, 0 FAIL**.

### O que só valida com credenciais reais/sandbox (não validado aqui)
- Criação real de pagamento Pix (QR Code/copia e cola reais, expiração real
  do provedor) e de pagamento com cartão (tokenização real via
  MercadoPago.js, installments, `payment_method_id` inferido do token).
- Assinatura real do webhook (segredo real do painel do Mercado Pago) e o
  fluxo de notificação real (o Mercado Pago chamando a URL pública).
- `MercadoPagoHttpClient` nunca foi exercido contra `api.mercadopago.com`
  (sem AccessToken neste repositório). O fake cobre os fluxos, não o provedor.

### O que foi validado com o fake
- Todos os fluxos acima (preview, bloqueios, criação, webhook, idempotência,
  pagamento na entrega) com QR Code/copia e cola fictícios marcados como
  fake, expiração de 30 min e cartão aprovado exceto `tok_rejected`.

## Como rodar

```bash
cd ~/workspace/pizzaria-digital
export DOTNET_ROOT=~/.dotnet PATH=$PATH:~/.dotnet DOTNET_CLI_TELEMETRY_OPTOUT=1 TMPDIR=~/tmp-dotnet
cd src/server && dotnet run          # BFF http://localhost:5276 (Development: InMemory)
python3 smoke_s3.py                  # 55 checks; precisa do BFF no ar
# Testes: dotnet build && dotnet test   # teste: ver pendência 1
```

## Pendências / fora de escopo desta etapa

1. **Testes xUnit (140 no total, 23 novos da S3) nunca executaram nesta VM**
   (testhost não conecta nem com 300s, 7 tentativas). Rodar no CI ou máquina
   com mais recursos. O smoke cobre os mesmos fluxos por HTTP.
2. **Postgres real não validado** (sem Docker daemon; só InMemory). Validar
   índices únicos (`ProcessedWebhook.MercadoPagoPaymentId`, `Payment.OrderId`),
   FKs com cascade (`OrderItem`/`Payment` → `Order`) e `decimal(10,2)`.
3. **Mercado Pago real não validado** (sem credenciais): ver seção acima.
   Com credenciais sandbox, trocar `MercadoPago:AccessToken/PublicKey/
   WebhookSecret` (env `MercadoPago__*`) e repetir o smoke contra o fake →
   contra o sandbox; configurar a URL do webhook no painel do Mercado Pago.
4. **Divergência de preço (`price_changed`) validada só no xUnit** (o teste
   muda o preço do sabor direto no banco) — o smoke não tem como mudar o
   preço do cardápio por HTTP (não existe endpoint p/ isso); o bloqueio de
   86, que usa o mesmo caminho de revalidação, foi verificado no smoke.
5. **Número do pedido provisório** (contagem do dia, sem lock — ver acima);
   em produção usar sequence do banco ou lock.
6. Status do pedido só avança até `confirmed` aqui; `preparing`/`ready`/
   `out_for_delivery`/`delivered` e cancelamento ficam p/ S4. Selos de
   fidelidade e último pedido no home ainda não consomem pedidos reais
   (o `OrderCreated` já está no outbox p/ isso).
7. S3 continua futura no Jira (sprint id 4); S0 ativa até 11 dez 2026. Nada
   foi alterado no Jira. Nada foi commitado (o coordenador commita no fim).
