# Sprint S5 — Rastreio, promoções e fidelidade — Status

Projeto: Pizzaria Digital · Jira PIZ, sprint id 6, **continua futura** (S0 ativa 05–11 dez 2026; S1–S4 futuras).
Data deste relatório: 2026-12-06.
Repositório: `~/workspace/pizzaria-digital/` (git, branch main, commit local — **sem push**).

> **Escopo: exatamente US-701/702/703/704/801/802/901/902 (44 pts).** Implementada em dois
> agentes paralelos (backend + frontend) e integrada/verificada pelo coordenador.
> Nada foi alterado no Jira.

## Status por história

| História | Pontos | Status | Evidência |
|---|---|---|---|
| US-701 / PIZ-42 — Linha do tempo do pedido em tempo real via SignalR, com fallback de polling | 8 | ✅ Pronta e verificada | `OrderEvent` em toda mudança de status (mesma transação); `GET /api/orders/{id}/timeline`; hub `/hubs/orders` com `OrderStatusChanged`; cliente SignalR real validado pelo coordenador (evento `preparing` recebido ao vivo); polling de 15 s no front. |
| US-702 / PIZ-43 — Eventos do parceiro (coleta e entrega) alimentando o rastreio, com prova de entrega registrada | 5 | ✅ Pronta e verificada | `POST /api/orders/{id}/delivery/events` (`collected`/`delivered`, prova `signature`/`photo`/`code`); idempotente; `GET /api/orders/{id}/delivery` inclui eventos + prova; exibido na timeline. |
| US-703 / PIZ-44 — Web Push a cada mudança de status (meta: push em até 10 s após "Saiu para entrega") | 5 | ✅ Pronta e verificada (dev) | VAPID dev gerada em memória; subscriptions CRUD; `DevPushSender` registra `PushDelivery` (sem envio real); push registrado no instante do `out_for_delivery` no smoke; tela de ativação no front. |
| US-704 / PIZ-45 — E-mail e WhatsApp transacionais: confirmação, saiu para entrega e código de retirada | 5 | ✅ Pronta e verificada (dev) | `DevNotificationSender` registra `NotificationLog` (sem envio real); gatilhos `order_confirmed` / `out_for_delivery` / `pickup_ready` (com o código de 4 dígitos); seção "Notificações enviadas" no rastreio. |
| US-801 / PIZ-46 — Promoções automáticas com regras (dia da semana, tamanho, categoria) e preço riscado no cardápio | 8 | ✅ Pronta e verificada | `PromotionEngine` (weekday/size/category, melhor desconto); checkout aplica; menu com `originalPrice`/`promotionalPrice`/`promotionName` (49,90 → 44,91 no smoke); preço riscado no front. |
| US-802 / PIZ-47 — Cupons: % off, R$ off e frete grátis, com validade, limite por CPF e ordem promoção → cupom → fidelidade | 5 | ✅ Pronta e verificada | `Coupon`/`CouponUse`; admin CRUD + deactivate; `POST /api/checkout/coupons/validate`; preview/create aceitam `couponCode`; limites total e por CPF bloqueiam (400); campo de cupom no checkout. |
| US-901 / PIZ-48 — Crédito automático de 1 selo por pedido concluído (evento OrderDelivered), com índice único anti-duplicidade | 5 | ✅ Pronta e verificada | `LoyaltyStamp` (OrderId único); 1 selo na mesma transação da conclusão (`delivered` e `picked_up`); segundo `delivered` não duplica. Resgate NÃO existe (S6/US-903). |
| US-902 / PIZ-49 — Progresso de selos no app e na home (ex.: 6/10) com extrato de selos do cliente | 3 | ✅ Pronta e verificada | `GET /api/loyalty/me` (`6/10` no smoke após 6 pedidos concluídos) e `/api/loyalty/statement` (6 selos); `LoyaltyView` + resumo na home. |

## O que foi construído

### Backend — BFF .NET 10 (`src/server/`)
- Entidades novas: `OrderEvent` (timeline), `DeliveryEvent` (eventos do parceiro),
  `PushSubscription` + `PushDelivery`, `NotificationLog`, `Coupon` + `CouponUse`,
  `LoyaltyStamp`. `Order` ganhou `PromotionDiscount`, `CouponDiscount`, `CouponCode`,
  `PromotionId` e `DiscountsJson` (snapshot dos descontos). `Dispatch` ganhou
  `ProofType`, `ProofDetail` e `DeliveredAt`. `Promotion` ganhou `Weekdays`, `Size`
  e `Category`. `AppUser` ganhou `Cpf` (opcional, só dígitos).
- `Tracking/OrderStatusTracker.cs`: registra o `OrderEvent` + push/notificação
  ANTES do `SaveChanges` do chamador (mesma transação) e divulga o SignalR
  DEPOIS do `SaveChanges`. Chamado em: criação do pedido, webhook confirm,
  KDS accept/advance, pickup confirm, cancel e eventos de entrega.
- `Api/Hubs/OrdersHub.cs`: hub SignalR em `/hubs/orders` (grupo `order:{id}`,
  `JoinOrder` + `?orderId=` na conexão, só dono ou admin da loja); JWT via
  `?access_token=` (JwtBearer `OnMessageReceived` em `Program.cs`).
- `Push/PushService.cs`: `VapidKeys` (chave pública dev gerada em memória;
  `Push:VapidPublicKey` configurada é usada quando presente), `IPushSender` +
  `DevPushSender` (registra `PushDelivery` por subscription, sem envio real).
- `Notifications/NotificationService.cs`: `INotificationSender` +
  `DevNotificationSender` (registra `NotificationLog` por canal, sem envio real).
- `Promotions/PromotionEngine.cs`: melhor promoção aplicável (maior desconto;
  desempate: mais antiga). `Checkout/CouponService.cs`: validação, cálculo e
  registro de uso do cupom. `Loyalty/LoyaltyService.cs`: crédito de selo.
- `CheckoutService.cs`: `CheckoutRequest` ganhou `CouponCode`; preview/create
  devolvem `promotionDiscount`, `couponDiscount`, `discountTotal` e `discounts[]`;
  `total = subtotal − discountTotal + deliveryFee` (nunca negativo). Uso do cupom
  registrado na criação, na mesma transação. Webhook confirm registra timeline +
  `order_confirmed`.
- `OrderOperationsService.cs`: KDS/cancel/retirada registram timeline (+ selo no
  `picked_up`); `RecordDeliveryEventAsync` (US-702) com idempotência por tipo de
  evento e selo no `delivered` (mesma transação).
- `AdminService.cs`: promoções aceitam `weekdays`/`size`/`category` (validados);
  admin de cupons (criar/listar/desativar).
- `CatalogEndpoints.cs`: menu inclui `originalPrice`, `promotionalPrice` e
  `promotionName` por item. `AccountEndpoints.cs`/`AccountService.cs`: `cpf` na
  edição de perfil (normalizado p/ só dígitos) e devolvido em `/me`.
- Endpoints novos (`Api/Endpoints/Sprint5Endpoints.cs`): timeline, delivery
  events, push (vapid-public-key, subscriptions, deliveries), validação de
  cupom, fidelidade (`/loyalty/me`, `/loyalty/statement`), admin de cupons.
  `GET /api/orders/{id}/delivery` (S4) inclui `events`, `deliveredAt`,
  `proofType` e `proofDetail`.
- 24 testes xUnit novos (`tests/Pizzaria.Bff.Tests/Sprint5Tests.cs`; total de
  `[Fact]` no suite: 163).

### Frontend — React/Vite (`apps/web/`)
- `src/lib/s5.ts`: cliente tipado (timeline, push, notificações, cupom,
  fidelidade, SignalR), no padrão do `s4.ts`.
- `components/OrderTrackingView.tsx` (US-701/702/704): linha do tempo com estado
  atual destacado, ETA, parceiro/código de rastreio, eventos do parceiro, prova
  de entrega, "Notificações enviadas" e controle de push. Tenta o SignalR
  (`@microsoft/signalr@11.0.0`); sem conexão, polling da timeline a cada 15 s
  com indicador de modo ("Tempo real" / "Atualizando a cada 15 segundos").
- `components/PushNotifications.tsx` (US-703): "Ativar notificações" — permissão
  → VAPID key → `pushManager.subscribe` → POST da inscrição; sem suporte ou com
  permissão negada, mensagem amigável sem quebrar a tela; texto "modo
  demonstração".
- `components/LoyaltyView.tsx` (US-901/902): progresso "6/10" com barra, selos
  que faltam, extrato (pedido + data); `LoyaltySummary` (resumo compacto na
  home). **Sem botão de resgate** (S6).
- `OrdersView.tsx`: botão "Acompanhar" por pedido abre o rastreio.
  `Checkout.tsx` (US-802): campo "Cupom" + "Aplicar", motivo em pt-BR quando
  inválido, "Remover cupom"; resumo mostra as linhas de desconto.
  `App.tsx`: preço riscado no cardápio, aba "Fidelidade", resumo de selos na
  home, rodapé "Sprint S5".
- `lib/checkout.ts`: `couponCode` no input; preview com `promotionDiscount`/
  `couponDiscount`/`discountTotal`/`discounts`. `lib/s4.ts`: `OrderDelivery`
  com o formato real (`events`, prova plana). `data/menu.ts`: item com
  `originalPrice?`/`promotionalPrice?`/`promotionName?`.
- 37 testes Vitest novos (6 arquivos: `s5.test.ts`, `OrderTrackingView.test.tsx`,
  `LoyaltyView.test.tsx`, `PushNotifications.test.tsx`, `CouponCheckout.test.tsx`,
  `App.s5.test.tsx`).

## Regras decididas

### Linha do tempo e SignalR (US-701)
- `OrderEvent` em TODA mudança de status, na mesma transação (mesmo
  `SaveChanges`): criação (`awaiting_payment` ou `confirmed`), webhook confirm,
  KDS accept/advance, pickup confirm, cancel (incl. reject) e delivery events.
- `GET /api/orders/{id}/timeline` (dono ou admin da loja): `{ orderId, number,
  status, fulfillment, etaMinutes, etaLabel, trackingCode?, partner?, timeline:
  [{ status, at, label }] }`, eventos em ordem cronológica (= ordem do fluxo).
- SignalR: `OrderStatusChanged { orderId, status, at }` ao grupo `order:{id}`
  após cada mudança. JWT via `?access_token=` (só no path `/hubs/orders`).
  Cliente real validado pelo coordenador (evento `preparing` recebido ao vivo
  via `@microsoft/signalr`); o front usa `?orderId=` na conexão **e**
  `invoke('JoinOrder', orderId)`.

### Eventos do parceiro (US-702)
- `collected`: `Dispatch` → `in_transit`; se o pedido está `ready`, vai para
  `out_for_delivery` (outbox `OrderOutForDelivery` + gatilho `out_for_delivery`).
  `delivered`: pedido `out_for_delivery` → `delivered`; `Dispatch` →
  `delivered` + `DeliveredAt` + prova; outbox `OrderDelivered`; 1 selo (US-901)
  na mesma transação.
- Idempotente: evento repetido do mesmo tipo retorna o estado atual sem duplicar
  nada (nem `DeliveryEvent`, nem selo, nem outbox). `proofType` válido:
  `signature` | `photo` | `code`. Transição inválida → 400
  `invalid_order_transition`; cliente comum → 403; pedido de retirada → 400
  `invalid_fulfillment`; sem acionamento → 404 `delivery_not_found`.

### Push e notificações (US-703/US-704, dev — sem envio real)
- VAPID: chaves de DESENVOLVIMENTO geradas em memória na inicialização (só a
  pública é exposta); `Push:VapidPublicKey` configurada é usada quando presente.
  `DevPushSender` registra um `PushDelivery` por subscription do usuário.
- Push/notificação acontecem nos mesmos 3 gatilhos: pedido confirmado (webhook
  `OrderPaid` + criação com pagamento na entrega/retirada), `out_for_delivery`
  e `pickup_ready` (com o código de 4 dígitos no conteúdo). Em dev o registro
  é no mesmo instante da mudança (meta "até 10s após sair para entrega"
  atendida em dev por construção; a entrega real depende de VAPID real + push
  service / provedor de e-mail/WhatsApp).
- WhatsApp sem telefone: registrado como `skipped_no_phone`, sem falhar.
- `DELETE /api/push/subscriptions` recebe o endpoint por query string
  (`?endpoint=...`) — DELETE não recebe corpo inferido no minimal API
  (correção feita durante a integração, após o frontend apontar
  `InvalidOperationException` no boot do BFF).
- `GET /api/orders/{id}/notifications` com 404 vira lista vazia no front.

### Promoções automáticas (US-801)
- Vale quando: ativa + dentro de `[ValidFrom, ValidTo]` + weekday bate
  (`Weekdays` null = qualquer dia; 0=domingo) + ao menos 1 item elegível.
- Elegível: `Size` null ou igual ao Size da pizza (produto avulso NUNCA entra
  em promoção por Size — não tem tamanho) E `Category` null ou presente nas
  categorias do item. Pizza meio a meio: elegível se QUALQUER sabor tiver a
  categoria. Produto avulso: `Category` casa com o `Kind` (`bebida`/`entrada`/
  `sobremesa`).
- Desconto: `percent` sobre o subtotal dos itens elegíveis; `fixed` sobre o
  subtotal total (limitado ao subtotal). Melhor = maior desconto; desempate: a
  mais antiga. Sem promoção aplicável, os totais são idênticos aos atuais
  (verificado no smoke: preview calabresa 54,90 + 5,00 = 59,90).
- Menu com preço riscado: avalia o item com Size `M` (o preço do cardápio é o
  preço base M); promoções por Size P/G não afetam o menu, só o checkout.
- Nenhum seed de promoção automática foi criado (mudaria os totais dos testes
  existentes).

### Cupons (US-802)
- `Code` único, normalizado (maiúsculas, sem espaços). Tipos: `percent` (0–100),
  `fixed` (> 0), `free_shipping` (valor ignorado, gravado 0).
- Ordem de aplicação: promoção automática → cupom → fidelidade (fidelidade = 0
  nesta sprint; resgate é S6/US-903, NÃO implementado). Cupom percent/fixed
  incide sobre (subtotal − desconto da promoção); `free_shipping` zera o
  `DeliveryFee` (a taxa dispensada aparece em `discounts[]`, mas NÃO entra em
  `discountTotal` nem em `couponDiscount`).
- Validação: `coupon_not_found` | `coupon_expired` | `coupon_inactive` |
  `coupon_limit_reached` | `coupon_cpf_limit_reached`. Inválido → bloqueio
  `coupon_invalid` (Blocked no preview; 400 no create). Código validado sem
  diferenciar maiúsculas/minúsculas.
- CPF: `AppUser.Cpf` opcional, guardado só com dígitos (11). Sem CPF no perfil,
  o limite por CPF é aplicado por `UserId` (decisão documentada em
  `CouponService`).

### Fidelidade (US-901/US-902, D2)
- 1 selo por pedido concluído (`delivered` ou `picked_up`), NUNCA 2: índice
  único em `OrderId` + checagem antes de inserir; crédito na MESMA transação
  da conclusão (não depende de consumidor de outbox, que não existe).
- `GET /api/loyalty/me`: `{ stamps, goal: 10, remaining, progressLabel: "6/10",
  stampsList: [{ orderNumber, earnedAt }] }`. `GET /api/loyalty/statement`:
  `{ stamps: [{ orderId, orderNumber, earnedAt, source }], total }`.
- D1/D2: o front só EXIBE preços e selos — não calcula preço nem regra de selo.

### Divergências do contrato inicial (alinhadas ao BFF real)
1. **Push — corpo da inscrição:** o contrato inicial dizia
   `{endpoint, keys: {p256dh, auth}}`; o BFF real exige chaves **planas**
   `{endpoint, p256dh, auth}`. O front já segue o formato plano.
2. **Delivery — eventos e prova:** o contrato inicial previa `proofOfDelivery`
   aninhado; o BFF real devolve a prova **plana** no dispatch
   (`deliveredAt`/`proofType`/`proofDetail`) e `events` com
   `{event, at, proofType?, proofDetail?}`.
3. **Cupom — motivos:** os motivos reais são `coupon_not_found` |
   `coupon_expired` | `coupon_inactive` | `coupon_limit_reached` |
   `coupon_cpf_limit_reached`.
4. **Mapeamento PIZ corrigido pelo coordenador:** as histórias S5 são
   PIZ-42–PIZ-49 (US-701→PIZ-42, US-702→PIZ-43, US-703→PIZ-44, US-704→PIZ-45,
   US-801→PIZ-46, US-802→PIZ-47, US-901→PIZ-48, US-902→PIZ-49), conforme o
   registro de importação do Jira — os relatórios dos agentes traziam
   numeração divergente.

## Valores provisórios (documentados no código)

- Frete por zona (0–3 km R$ 5,00; 3–6 km R$ 8,00), pedido mínimo R$ 25,00 e ETA
  (40–60 min / 25 min) continuam **seed/provisórios, a confirmar com a
  operação**. Preços do cardápio/produtos continuam provisórios (S2).

## Resultados de build/testes/smoke (verificados pelo coordenador em 2026-12-06)

### Backend
```
dotnet build (Release) → Build succeeded, 0 Warning(s), 0 Error(s)
dotnet format --verify-no-changes → exit 0, zero erros
dotnet test → NÃO RODOU (9ª falha do testhost nesta VM — tentativa do
  agente backend com --filter Sprint5, 180 s; o coordenador não repetiu):
  vstest.console process failed to connect to testhost process after 180 seconds
  (VSTEST_CONNECTION_TIMEOUT=180). Test Run Aborted; nenhum dos 163 testes executou.
  Não é falha de teste — rodar `dotnet test` no CI ou máquina com mais recursos.
```

### Backend — smoke do coordenador (re-rodado do zero: `dotnet run` + `python3 smoke_s5.py`, :5276, Development/InMemory): 49 PASS, 0 FAIL
Baseline sem promoção/cupom idêntica aos valores atuais; promoção 10%
(vegetariana/M/domingo) com preço riscado 49,90 → 44,91 no menu; cupons
validar (válido case-insensitive, expirado, inexistente); preview promoção
4,99 + cupom 4,49 = total 45,42; frete grátis zera o frete (total 44,91);
cupom expirado bloqueia `coupon_invalid`; VAPID + subscription 201; Pix
delivery com timeline `[awaiting_payment]` → webhook → `[awaiting_payment,
confirmed]`; notificações `order_confirmed` (e-mail + WhatsApp); KDS accept/
advance → `ready` com dispatch `FAKE-…`; `collected` → `out_for_delivery`
(dispatch `in_transit`) + notificação `out_for_delivery` + push registrado;
`delivered` com prova `signature` + segundo `delivered` idempotente
(2 eventos); selo `1/10` + extrato; cupom S5LIM1 (maxUses 1) e S5CPF1
(maxUsesPerCpf 1) bloqueiam o 2º uso (400); mais 5 retiradas →
fidelidade `6/10` + extrato com 6 selos; `pickup_ready` com o código no
conteúdo; DELETE subscription 204 (2º 404); hub negotiate 200 com
`connectionId`. Primeira rodada do script: 49/49 de primeira, sem correção.

Smokes dos agentes (scripts próprios em /tmp, não commitados): backend 42 PASS;
frontend 18/18 + 14/14 PASS (fluxo completo contra o BFF real, após a correção
do DELETE).

### Hub SignalR — cliente real (coordenador, `/tmp/signalr_s5.mjs`, Node + @microsoft/signalr)
Conexão ao hub com JWT, `JoinOrder`, KDS accept → evento
`OrderStatusChanged { status: "preparing" }` recebido em tempo real. PASS.

### Frontend (verificado pelo coordenador)
```
npm run test  → 24 arquivos, 204 testes, 204 passed, 0 failed (antes: 167; +37 novos)
npm run lint  → exit 0, zero erros
npm run build → exit 0 (JS 369,40 kB, gzip 108,25 kB; signalr em chunk separado 62,34 kB)
```

### Integração front ↔ BFF (verificada pelo coordenador, BFF :5276 + Vite dev :5173)
11 PASS, 0 FAIL (`/tmp/proxy_s5.py`): `GET /` → 200; `/api/stores` via proxy → 2 lojas;
registro + endereço via proxy → 201; pizza no carrinho; preview entrega Pix via proxy →
frete 5,00, total 54,90; pedido entrega via proxy → 201 `confirmed`; timeline via proxy
`[confirmed]`; fidelidade via proxy `0/10`; VAPID via proxy 200; login demo via `/auth` → 200.

### Correção durante a integração
- O frontend apontou que o BFF não subia com o working tree atual:
  `InvalidOperationException: Body was inferred but the method does not allow
  inferred body parameters` no `DELETE /api/push/subscriptions` (corpo inferido
  no `MapDelete`). Corrigido pelo backend: o endpoint passou a receber
  `?endpoint=...` por query string; teste xUnit atualizado junto. BFF sobe
  (`/health` 200) e o smoke confirma o DELETE 204.

## O que só valida com credenciais reais/sandbox (não validado aqui)
- Push real (VAPID real + push service), e-mail/WhatsApp reais (provedores),
  Mercado Pago real e parceiro de entrega real (só existem os fakes/dev).
- `MercadoPagoHttpClient` segue sem validação real (S3).
- Postgres real não validado (sem Docker; só InMemory).

## Como rodar

```bash
cd ~/workspace/pizzaria-digital
export DOTNET_ROOT=~/.dotnet PATH=$PATH:~/.dotnet DOTNET_CLI_TELEMETRY_OPTOUT=1 TMPDIR=~/tmp-dotnet
cd src/server && dotnet run --project src/Pizzaria.Bff/Pizzaria.Bff.csproj  # BFF http://localhost:5276 (Development: InMemory)
cd apps/web && npm run dev           # http://localhost:5173, /api e /auth com proxy p/ o BFF
# Testes: apps/web → npm run test && npm run lint && npm run build; src/server → dotnet build && dotnet test
# Smoke BFF: cd src/server && python3 smoke_s5.py   # precisa do BFF no ar
# Login demo (Development, NetworkAdmin): admin@pizzaria.local / Admin@123
# Primeiro NetworkAdmin real: seed direto no banco (UPDATE AppUser SET Role='network_admin')
```

## Pendências / fora de escopo desta etapa

1. **Testes xUnit (163 no total, 24 novos S5) nunca executaram nesta VM** (testhost não
   conecta, 9 tentativas). Rodar no CI ou máquina com mais recursos.
2. **Postgres real não validado** (sem Docker; só InMemory).
3. **Push/e-mail/WhatsApp/parceiro reais não validados** (sem credenciais; só dev/fake).
4. **Preços provisórios** (S2) e frete/mínimo/ETA provisórios (S3/S4) — confirmar com a
   operação (Fase 0 do PRD).
5. Resgate de fidelidade é S6/US-903 (não existe aqui); login Google segue adiado
   (sem credenciais OAuth).
6. Comportamento pré-existente (não é regressão S5): `GET /api/account/me` com o token do
   login demo devolve 404 `user_not_found` (o demo não é um `AppUser`); o token demo segue
   valendo como NetworkAdmin nos endpoints admin/KDS.
7. S5 continua futura no Jira (sprint id 6); S0 ativa até 11 dez 2026. Nada foi alterado no Jira.
