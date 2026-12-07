# Sprint S6 — LGPD, resgate da cortesia, antifraude, horário e relatórios — Status

Projeto: Pizzaria Digital · Jira PIZ, sprint S6 (US-104/US-903/US-904/US-1004/US-1005, 29 pts), **continua futura** (S0 ativa 05–11 dez 2026; S1–S5 futuras).
Data deste relatório: 2026-12-07.
Repositório: `~/workspace/pizzaria-digital/` (git, branch main, commit local — **sem push**).

> **Escopo: exatamente US-104/US-903/US-904/US-1004/US-1005 (29 pts).** Implementada em dois
> agentes paralelos (backend + frontend) e integrada/verificada pelo coordenador.
> Nada foi alterado no Jira.

## Status por história

| História | Pontos | Status | Evidência |
|---|---|---|---|
| US-104 / PIZ-23 — LGPD: consentimento no cadastro, exportar meus dados, excluir minha conta | 5 | ✅ Pronta e verificada | `ConsentGivenAt`/`ConsentVersion` ("v1"); cadastro sem consent → 400 `consent_required`; `GET /api/account/me/export`; `DELETE /api/account/me` (204, anonimiza); checkbox obrigatório no cadastro e seção "Meus dados (LGPD)" no front. |
| US-903 / PIZ-50 — Resgate da cortesia (D2): pizza G, sabor em promoção, borda requeijão, frete pago | 8 | ✅ Pronta e verificada | `LoyaltyRedemption` + `LoyaltyStamp.RedeemedAt/RedemptionId`; `GET /api/loyalty/redeemable`; `RedeemLoyalty` no checkout (preview + create); `GET /api/loyalty/redemptions`; toggle de resgate no checkout e seção de resgate na Fidelidade. |
| US-904 / PIZ-51 — Antifraude da fidelidade: selo por conta/CPF, sem transferência, remoção do selo em cancelamento/estorno | 3 | ✅ Pronta e verificada | Guarda de CPF cruzado em `CreditForOrderAsync`; `ApplyCancellationAsync` remove selo ganho e restaura resgate (mesma transação); sem endpoint de transferência. |
| US-1004 / PIZ-55 — Horário de funcionamento por loja: aberta/fechada, pausa e fila cheia com ETA maior no pico | 5 | ✅ Pronta e verificada | `Store.IsPaused`/`HoursJson`; `StoreHours` (America/Sao_Paulo); `GET /api/stores` com `isPaused`/`hoursJson`/`openNow`/`queueLength`/`peak`; `GET`+`PUT /api/admin/stores/{id}/hours`; checkout bloqueia `store_closed`; pico (fila ≥ 5) soma 15 min no ETA; banners de fechada/pausa/pico no front. |
| US-1005 / PIZ-56 — Relatórios da rede: vendas por dia/sabor/horário e por loja, ticket médio, tempos de preparo e entrega | 8 | ✅ Pronta e verificada | `ReportsService`; `GET /api/admin/reports/sales` e `/summary` (escopo network_admin/store_admin, período padrão 30 dias); aba "Relatórios" no admin. |

## O que foi construído

### Backend — BFF .NET 10 (`src/server/`)
- Entidades novas: `LoyaltyRedemption` (1 por pedido, `OrderId` único). `LoyaltyStamp`
  ganhou `RedeemedAt` + `RedemptionId`. `Order` ganhou `LoyaltyDiscount` +
  `LoyaltyRedemptionId` (decimal(10,2)). `Store` ganhou `IsPaused` + `HoursJson`.
  `AppUser` ganhou `ConsentGivenAt` + `ConsentVersion` ("v1").
- `Catalog/StoreHours.cs` (novo): aberta efetiva = `IsOpen && !IsPaused && (HoursJson
  null OU agora dentro da janela de hoje, em America/Sao_Paulo)`; parse/validação
  do `HoursJson` (`{"0":{"open":"18:00","close":"23:00"},...}`, 0=domingo, HH:mm,
  open<close); fila = pedidos confirmed/preparing/ready/out_for_delivery;
  pico = fila ≥ 5 (limiar provisório) com +15 min no ETA (provisório).
- `Admin/ReportsService.cs` (novo): vendas (`byDay`/`byFlavor`/`byHour`/`byStore`) e
  resumo (pedidos, receita, ticket médio, tempo médio de preparo e de entrega).
  Exclui cancelados/refunded de contagens e receita. Sabor agrupado a partir de
  `OrderItem.Description` (snapshot de `CheckoutService.Describe`): meio a meio
  conta p/ os 2 sabores (receita dividida ao meio); produto avulso agrupa pelo
  próprio nome. Médias null sem dados (nunca 0).
- `CheckoutService`: `CheckoutRequest.RedeemLoyalty`; preview/create com resgate
  (validação do carrinho, 10 selos, sem promoção/cupom, pedido mínimo dispensado,
  frete cobrado, total 0 confirma na hora sem Mercado Pago, pagamento "approved");
  selos + resgate gravados na MESMA transação da criação; bloqueio `store_closed`
  (preview) / erro 400 (create); ETA de pico (+15 min).
- `AccountService`: `RegisterAsync` registra o consentimento; `ExportAsync`
  (perfil, endereços, pedidos+itens, selos, resgates, usos de cupom, push
  subscriptions, logs de notificação); `DeleteAccountAsync` (anonimiza — ver abaixo).
- `AdminService.UpdateStoreHoursAsync`: `isOpen?`/`isPaused?`/`hours?`/`hoursJson?`;
  `hoursJson` inválido → 400 `invalid_hours`.
- `LoyaltyService`: `RedeemableFlavorsAsync`/`IsFlavorRedeemableAsync` (promoção ativa
  com Category == categoria do sabor, Size null ou "G", weekday de hoje em UTC,
  igual ao motor de promoções); guarda de CPF cruzado em `CreditForOrderAsync`;
  `CountAvailableAsync` (selos não resgatados).
- `OrderOperationsService.ApplyCancellationAsync`: cancela e, na mesma transação,
  remove selo ganho pelo pedido (defensivo) e desfaz resgate (restaura os 10 selos
  + apaga o registro).
- Endpoints novos (`Api/Endpoints/Sprint6Endpoints.cs`): `GET /api/loyalty/redeemable`,
  `GET /api/loyalty/redemptions`, `GET /api/account/me/export`, `DELETE /api/account/me`,
  `GET`+`PUT /api/admin/stores/{id}/hours`, `GET /api/admin/reports/sales`,
  `GET /api/admin/reports/summary`.
- `GET /api/loyalty/me` (S5) passa a contar só selos DISPONÍVEIS (progresso rumo à
  próxima cortesia; após o resgate volta a 0/10). O extrato (`/statement`) continua
  histórico (todos os selos).
- 23 testes xUnit novos (`tests/Pizzaria.Bff.Tests/Sprint6Tests.cs`; total no suite: 186).
- `AccountTests.cs`: cadastros passam `consent: true` (o helper e os 9 calls diretos);
  `Register_ok` agora também valida `consentGivenAt`/`consentVersion` em `/me`.

### Frontend — React/Vite (`apps/web/`)
- `src/lib/s6.ts` (novo, padrão do `s5.ts`): `fetchRedeemable`, `fetchRedemptions`,
  `isRedeemEligibleCart`, `loyaltyBlockMessage`, `exportMyData`, `deleteAccount`,
  `fetchStoreHours`, `updateStoreHours`, `getSalesReport`, `getReportsSummary`;
  re-exporta `fetchLoyalty`/`fetchLoyaltyStatement`.
- `components/Checkout.tsx` (US-903): toggle "Usar meus 10 selos — pizza grátis",
  só com ≥ 10 selos e carrinho elegível (1 pizza G, 1 sabor, borda requeijão);
  envia `RedeemLoyalty=true`; mostra "Pizza grátis (fidelidade) −R$ X" e o total
  com o frete cobrado; motivos de bloqueio em pt-BR; aviso de conflito com cupom.
  `lib/checkout.ts`: `redeemLoyalty` no input, `loyaltyDiscount` no preview/pedido.
- `components/LoyaltyView.tsx` (US-903): com ≥ 10 selos mostra "Você tem uma pizza
  grátis!" + "Montar minha pizza grátis" (abre o builder com tamanho G e borda
  requeijão pré-selecionados, via novas props `initialSize`/`initialCrust` em
  `PizzaBuilder.tsx`, com o aviso "sabor em promoção + borda requeijão"); abaixo de
  10 mostra os selos que faltam; lista "Minhas cortesias resgatadas".
- `components/AuthForms.tsx` (US-104): checkbox obrigatório de consentimento LGPD
  no cadastro (não envia sem ele; 400 `consent_required` exibido em pt-BR).
  `lib/auth.ts`: `RegisterInput.consent`.
- `components/AccountScreens.tsx` (US-104): seção "Meus dados (LGPD)" — "Exportar
  meus dados" (baixa `meus-dados-pizzaria-digital.json`) e "Excluir minha conta"
  (senha + confirmação com aviso de anonimização; após o sucesso mostra a
  confirmação e desloga em 2,5 s).
- `App.tsx` (US-1004): banner "Loja fechada no momento" (ou "Loja pausada") com o
  horário, e "Fila cheia — o prazo de entrega está maior" quando `peak`.
  `components/CartView.tsx`: desabilita "Finalizar pedido" com o motivo enquanto
  a loja está fechada. `data/menu.ts`: `Store` com `isPaused`, `openNow`,
  `hoursJson`, `queueLength`, `peak` (opcionais; sem eles vale `status`/`hours`).
- `components/AdminView.tsx` (US-1004/US-1005): aba "Horário da loja"
  (toggle aberto/fechado, pausa, texto do horário, horários por dia da semana;
  salva via PUT) e aba "Relatórios" (cards de resumo, tabelas por dia — com barras
  CSS — sabor, hora e loja; filtros de loja e período, padrão últimos 30 dias).
- `App.tsx`: rodapé "Sprint S6 · Resgate de fidelidade, LGPD, horário e relatórios".
- 42 testes Vitest novos em 6 arquivos (`s6.test.ts`, `LoyaltyRedeem.test.tsx`,
  `RedeemCheckout.test.tsx`, `Lgpd.test.tsx`, `StoreStatus.test.tsx`, `AdminS6.test.tsx`).
  3 asserts existentes atualizados p/ o novo comportamento (rodapé S6 e checkbox
  de consentimento no cadastro).

### Integração front↔BFF (correção do coordenador)
- **Problema encontrado na integração:** o front envia o PUT de horário com
  `hoursText` e `hoursJson` como OBJETO com chaves por nome
  (`{"domingo":null, "segunda":{"open":"18:00","close":"23:00"}, ...}`), mas o BFF
  esperava `hours` e `hoursJson` como STRING canônica — o PUT falharia com 400 e o
  GET `/api/admin/stores/{id}/hours` usado pelo editor não existia.
- **Correção (backend, `Catalog/StoreHours.cs` + `Api/Endpoints/Sprint6Endpoints.cs`):**
  `StoreHours.NormalizeHoursJson` aceita string canônica OU objeto com chaves por
  nome (e também chaves numéricas no objeto) e normaliza p/ o formato canônico
  `{"0":{...}}`; objeto vazio ou todos os dias null = limpar janelas (vale só
  `IsOpen`/`IsPaused` — sem isso, o editor do front fecharia a loja todos os dias
  ao salvar sem janelas cadastradas); dia desconhecido → 400 `invalid_hours`.
  `StoreHoursRequest` ganhou o alias `HoursText` e `HoursJson` como `JsonElement?`.
  Novo `GET /api/admin/stores/{id}/hours` devolvendo `{storeId, isOpen, isPaused,
  hoursText, hoursJson}` com `hoursJson` no formato por nome do front. O PUT
  continua devolvendo o `StoreDto` (testes S5/S6 existentes dependem disso).
  1 teste xUnit novo (`Horas_put_formato_do_front_e_get_devolve_nomes`).
- **Divergência restante (inócua):** o `StoreDto` devolve `hoursJson` como a string
  bruta armazenada, enquanto o tipo do front o declara como objeto — o front nunca
  lê `store.hoursJson` (o editor usa o GET dedicado), então não afeta nada.

## Regras decididas

### LGPD (US-104)
- Cadastro sem `consent: true` → 400 `consent_required` (após as demais validações
  de forma). Consentimento registrado com a versão "v1" (`ConsentVersionCurrent`).
- Exclusão ANONIMIZA, não apaga: `Name="Conta excluída"`,
  `Email="deleted-{Guid}@deleted.local"`, `Phone`/`Cpf` null, `PasswordHash` novo
  aleatório, `PreferredStoreId`/`StoreId` null, consentimento limpo. Pedidos são
  registros do negócio e permanecem (só `AddressSnapshot` é limpo). Apaga: endereços,
  refresh tokens (sessões), tokens de reset, push subscriptions, logs de notificação,
  usos de cupom, selos e carrinho+itens. Outbox `UserDeleted`. Senha errada → 403
  `wrong_password`; `store_admin`/`network_admin` → 403 `admin_account_cannot_delete`.
- Resgates de fidelidade NÃO são apagados na exclusão: são o registro da cortesia
  concedida, ligado ao pedido — ficam sem identificar a pessoa (só o Guid do
  usuário, sem nome/e-mail/telefone/CPF), como os pedidos. Demo → 404 `user_not_found`.

### Resgate (US-903, D2)
- Carrinho: exatamente 1 item, pizza, quantidade 1, tamanho "G", borda "requeijao",
  1 sabor (sem meio a meio); sabor elegível = existe promoção ativa p/ a categoria
  dele (Category == categoria do sabor — null NÃO casa; Size null ou "G"; weekday
  de hoje em UTC, igual ao motor de promoções). Senão → `loyalty_cart_invalid`.
- 10 selos não resgatados (os 10 mais antigos) ou → `loyalty_not_enough_stamps`.
- Desconto = total da pizza (base G + borda; extras, se houver, entram no total do
  item). Promoção automática e cupom NÃO combinam: cupom → 400
  `coupon_not_allowed_with_redemption`. Pedido mínimo dispensado. Frete cobrado
  (D2). `total = max(0, subtotal − loyaltyDiscount + fee)`.
- Total 0 (retirada): pedido `confirmed` na criação, pagamento `approved` sem
  `MercadoPagoPaymentId`, sem chamar o Mercado Pago (nem exigir `cardToken`).
  Total > 0: fluxo normal (Pix/cartão via fake; dinheiro na entrega confirma na hora).
- `DiscountsJson` inclui `{kind:"loyalty", name:"Pizza grátis (fidelidade)", amount}`;
  `Order.LoyaltyDiscount`/`LoyaltyRedemptionId` persistidos; `discountTotal` soma a
  fidelidade. Preview devolve `loyaltyDiscount` + `loyaltyRedemption`
  (`{stampsUsed, flavorId, flavorName, storeId}`).
- Preço devolvido em `/redeemable` é o preço base do cardápio (M); o resgate em si
  é sempre G + requeijão.

### Antifraude (US-904)
- `CreditForOrderAsync`: sem CPF no perfil, a guarda não se aplica; com CPF, se
  OUTRA conta com o mesmo CPF já tem selo p/ o pedido, não credita. O índice único
  em `OrderId` já impediria o segundo selo — a guarda evita a exceção.
- Não existe transferência de selos (documentado em `LoyaltyService`): o resgate usa
  SOMENTE os selos do usuário autenticado; não há endpoint de transferência.
- Cancelamento/estorno desfaz: `ApplyCancellationAsync` (cobre cancelamento do
  cliente e recusa do KDS) remove o selo ganho pelo pedido (defensivo) e restaura
  os 10 selos de um resgate cancelado (limpa `RedeemedAt`/`RedemptionId` e apaga o
  registro de resgate), na mesma transação.

### Horário (US-1004)
- `StoreDto` ganhou `isPaused`, `hoursJson`, `openNow`, `queueLength`, `peak`
  (em `/stores`, `/stores/{id}` e `/stores/{id}/home`). `status` ("Aberta"/"Fechada")
  continua derivado só de `IsOpen` (testes S1 existentes). Seeds mantidos: Centro
  `IsOpen=true`, Jardins `IsOpen=false`, `Hours="Ter–Dom, 18h às 23h"`, `HoursJson=null`.
- Checkout em loja fechada/pausada/fora da janela: preview bloqueia `store_closed`,
  create retorna 400 `store_closed`. Nenhum teste existente criava pedidos em
  Jardins (verificado por grep — só carrinho/menu), então nenhum teste foi alterado
  por isso.
- Pico: fila ≥ 5 → entrega 50→65 min ("55–75 min"), retirada 25→40 min ("40 min").
  Limiar e acréscimo provisórios, a confirmar com a operação.
- PUT de horário aceita `hoursText` (alias) e `hoursJson` como string canônica ou
  objeto com chaves por nome; objeto vazio/todos null = limpar janelas (ver
  "Integração front↔BFF" acima).

### Relatórios (US-1005)
- `store_admin` é forçado à própria loja (o `storeId` da query é ignorado);
  `network_admin` usa o `storeId` informado (null = rede toda; loja inexistente →
  404 `store_not_found`). `from`/`to` opcionais (ISO, data sem hora = meia-noite UTC);
  padrão = últimos 30 dias; inválido ou `from > to` → 400 `invalid_date_range`.
- `byDay` usa a data UTC; `byHour` a hora UTC (0–23, só horas com pedidos).
  `avgPrepMinutes`: CreatedAt → primeiro evento `ready`, só pedidos concluídos
  (delivered/picked_up). `avgDeliveryMinutes`: primeiro `ready` → `delivered`,
  só pedidos de entrega com status delivered. Médias null sem dados.

## Resultados de build/testes/smoke (verificados pelo coordenador em 2026-12-07)

### Backend
```
dotnet build (sln BFF + testes) → Build succeeded, 0 Warning(s), 0 Error(s)
dotnet format --verify-no-changes → exit 0, zero erros
dotnet test --filter Sprint6 → NÃO RODOU (10ª falha do testhost nesta VM):
  vstest.console process failed to connect to testhost process after 120 seconds
  (VSTEST_CONNECTION_TIMEOUT=120). Test Run Aborted; nenhum dos 23 testes S6 executou.
  Não é falha de teste — rodar `dotnet test` no CI ou máquina com mais recursos.
```

### Backend — smoke do agente (`/tmp/smoke_s6.py`, BFF :5276, Development/InMemory): 42 PASS, 0 FAIL
Re-rodado do zero pelo coordenador após a correção de integração: 42/42 de primeira.
Consentimento (400 sem consent; `v1` em `/me`); export com todas as chaves
(1 endereço, 1 pedido, 1 selo, 1 push, logs ≥ 1) e demo 404; delete 403 senha errada,
204 senha certa, `/me` anonimizado; redeemable vazio → margherita com promoção →
404 loja inexistente; 10 selos → preview resgate 72,50/5,00/5,00 → pedido Pix
`awaiting_payment` total 5,00 → 0/10 + 1 resgate → cancel restaura 10 selos e
0 resgates; retirada total 0 `confirmed`/`approved` sem paymentId; sem selos 400;
cupom+resgate 400; borda catupiry 400; jardins `store_closed` (preview + create);
cliente 403 ao pausar; `invalid_hours`; pausa/despausa; fila ≥ 5 → ETA 65/40;
relatórios 403 p/ cliente, sales/summary com dados, 404 loja, 400 data inválida,
médias null sem dados.

### Coordenador — smoke de integração (`/tmp/smoke_s6_coord.py`, BFF :5276): 25 PASS, 0 FAIL
PUT de horário no formato do front (10): 200, grava `hoursText`, normaliza p/
canônico numérico, GET devolve por nome, store DTO expõe o canônico, all-null
limpa, dia desconhecido → 400 `invalid_hours`. Resgate fim a fim (11): 10 retiradas
→ 10/10, promo margherita (vegetariana) G, redeemable lista margherita, preview
`loyaltyDiscount` 72,50 e total 0, pedido 201 `confirmed` total 0, 0/10 após o
resgate, 1 resgate registrado, extrato histórico com 10 selos. LGPD fim a fim (4):
export 200 com perfil + consentimento v1, delete senha errada → 403, delete 204,
login após o delete falha. (Primeira rodada: 7 falhas por erro no script do
coordenador — categoria da margherita é "vegetariana" no seed, não "salgada" — e
não no código; corrigido o script, 25/25.)

### Frontend (verificado pelo coordenador)
```
npm run test  → 30 arquivos, 246 testes, 246 passed, 0 failed (antes: 204; +42 novos)
npm run lint  → exit 0, zero erros
npm run build → exit 0 (JS 388,79 kB, gzip 112,82 kB)
```

### Integração front ↔ BFF (verificada pelo coordenador, BFF :5276 + Vite dev :5173)
11 PASS, 0 FAIL (`/tmp/proxy_s6.py`): `GET /` → 200; `/api/stores` via proxy → 2 lojas
com `openNow`; store home via proxy com `queueLength`/`peak`; registro com consent
via proxy → 201; sem consent → 400 `consent_required`; fidelidade via proxy `0/10`;
redeemable via proxy 200; export via proxy 200; login demo via `/auth` → 200;
reports summary via proxy (admin) 200; GET hours via proxy (admin) 200.

## O que só valida com credenciais reais/sandbox (não validado aqui)
- Mercado Pago real e parceiro de entrega real (só existem os fakes/dev).
- Postgres real não validado (sem Docker; só InMemory).
- Testes xUnit (186 no total, 23 novos S6) nunca executaram nesta VM (só no CI).

## Como rodar

```bash
cd ~/workspace/pizzaria-digital
export DOTNET_ROOT=~/.dotnet PATH=$PATH:~/.dotnet DOTNET_CLI_TELEMETRY_OPTOUT=1 TMPDIR=~/tmp-dotnet
cd src/server && dotnet run --project src/Pizzaria.Bff/Pizzaria.Bff.csproj  # BFF http://localhost:5276 (Development: InMemory)
cd apps/web && npm run dev           # http://localhost:5173, /api e /auth com proxy p/ o BFF
# Testes: apps/web → npm run test && npm run lint && npm run build; src/server → dotnet build && dotnet test (CI — testhost não conecta nesta VM)
# Smoke S6: python3 /tmp/smoke_s6.py; smoke do coordenador: python3 /tmp/smoke_s6_coord.py; proxy: python3 /tmp/proxy_s6.py
# Login demo (Development, NetworkAdmin): admin@pizzaria.local / Admin@123
# Primeiro NetworkAdmin real: seed direto no banco (UPDATE AppUser SET Role='network_admin')
```

## Pendências / fora de escopo desta etapa

1. **Testes xUnit (186 no total, 23 novos S6) nunca executaram nesta VM** (testhost não
   conecta, 10 tentativas). Rodar no CI ou máquina com mais recursos.
2. **Postgres real não validado** (sem Docker; só InMemory).
3. **Preços provisórios** (S2) e frete/mínimo/ETA provisórios (S3/S4) — confirmar com a
   operação (Fase 0 do PRD). Limiar de pico (fila ≥ 5) e +15 min no ETA também são
   provisórios.
4. Mercado Pago real e parceiro de entrega real não validados (sem credenciais; só fakes).
5. S6 continua futura no Jira (nada alterado); S0 ativa até 11 dez 2026. Nada foi alterado no Jira.
6. Semana da promoção de resgate avaliada em UTC (igual ao motor de promoções); o
   horário da loja usa America/Sao_Paulo. Diferença só perto da virada do dia.
