# Sprint S3 — Pagamento e checkout — Frontend — Status

Projeto: Pizzaria Digital · Jira PIZ, sprint id 4, **continua futura** (S0 ativa 05–11 dez 2026).
Data deste relatório: 2026-12-05.
Repositório: `~/workspace/pizzaria-digital/` (git, árvore com as mudanças abaixo **não commitadas** — o coordenador commita no fim).

> **Escopo: exatamente US-402/501/502/503/504 (29 pts).** Implementado só o
> app React/Vite em `apps/web/`; nada foi tocado em `src/server/` nem no Jira.
> O BFF foi implementado em paralelo por outro agente; o front foi programado
> contra o contrato da tarefa e depois **conferido contra o código real do
> backend** (`CheckoutEndpoints.cs` / `CheckoutService.cs`, lidos sem alterar)
> — as divergências encontradas foram adaptadas (ver "Divergências do
> contrato" abaixo) e validadas com smoke ao vivo contra o BFF real.

## Status por história

| História | Pontos | Status | Evidência |
|---|---|---|---|
| US-402 / PIZ-33 — Checkout: entrega ou retirada, frete por zona, pedido mínimo e ETA | 8 | ✅ Pronta e verificada | `Checkout.tsx` (3 passos + revisão), preview a cada mudança, bloqueios com motivo e confirmação desabilitada, preço divergente pede confirmação de novo. Smoke ao vivo: preview real com frete 5,00, mínimo 25,00, ETA "40–60 min"; retirada frete 0, ETA "25 min". |
| US-501 / PIZ-34 — Pix via Mercado Pago: QR Code e copia e cola com expiração e tela de aguardando | 5 | ✅ Pronta e verificada | Tela "Aguardando pagamento" com QR gerado do copia-e-cola (lib `qrcode`), botão "Copiar código", contagem regressiva da expiração e botão "Já paguei? Verificar status". Teste cobre QR + cópia + polling. Pix real é **fake/dev no BFF** (ver "O que é fake/dev"). |
| US-502 / PIZ-35 — Cartão online tokenizado e VR/VA via Mercado Pago (D4 + D7) | 8 | ✅ Pronta e verificada | `cardTokenize.ts`: validação (Luhn, validade, CVV), token `tok_dev_<last4>_<aleatório>`; o BFF recebe **só o token** — teste assertivo prova que número/CVV nunca vão no corpo. VR/VA é uma opção do cartão, sem diferenciar os dados. Tokenização real aguarda public key (ver pendências). |
| US-503 / PIZ-36 — Webhook como fonte de verdade (polling do status, nunca callback local) | 5 | ✅ Pronta e verificada | Tela de aguardando faz polling de `GET /api/orders/{id}` a cada 5 s e só avança quando o BFF devolve status diferente de `awaiting_payment`; não existe nenhuma confirmação local. Teste cobre polling + verificação manual. |
| US-504 / PIZ-37 — Pagamento na entrega/retirada: dinheiro com troco e cartão na maquininha | 3 | ✅ Pronta e verificada | Dinheiro com "troco para quanto?" validado (troco ≥ total, mostra o troco); cartão na maquininha sem dados de cartão; pedido confirmado com número, ETA e resumo. Smoke ao vivo: dinheiro confirmado com troco 100. |

## O que foi construído (só `apps/web/`)

- `src/lib/checkout.ts`: cliente tipado — `fetchCheckoutPreview`, `createOrder`,
  `listOrders`, `getOrder` — com `ApiError`, Bearer automático + 1 refresh ao
  401 (padrão de `auth.ts`/`cart.ts`), `friendlyCheckoutError` e `blockMessage`
  (mensagens pt-BR por código de bloqueio, incluindo `empty_cart` e
  `address_required`, encontrados no backend real).
- `src/lib/cardTokenize.ts`: abstração da tokenização — `validateCardForm`,
  `isValidCardNumber` (Luhn), `isValidExpiry`, `isValidCvv`, `detectBrand`,
  `tokenizeCard`, `formatCardNumber`, `formatExpiry`. Modo atual `fake`
  (`CARD_TOKENIZE_MODE = 'fake'`); o modo `real` é o ponto de integração do
  MercadoPago.js (lança erro explícito sem public key).
- `src/components/Checkout.tsx`: fluxo em passos (1 entrega/retirada, 2
  pagamento, 3 revisão) + telas de aguardando pagamento (Pix e cartão) e de
  pedido confirmado. Endereços via `listAddresses`, padrão pré-selecionado; sem
  endereço, orienta a cadastrar em "Minha conta". Preview com debounce de
  400 ms a cada mudança relevante; bloqueios exibidos com motivo e "Confirmar
  pedido" desabilitado; total divergente na revisão mostra o novo total e exige
  "Confirmar o novo total" antes de liberar a confirmação.
- `src/components/OrdersView.tsx`: "Meus pedidos" — lista (resumo do BFF) e
  detalhe via `GET /api/orders/{id}` (itens, totais, ETA, troco).
- `src/App.tsx`: aba "Meus pedidos" (logado), fluxo de checkout a partir do
  carrinho (`CartView` ganhou o botão "Finalizar pedido" + prop `onCheckout`;
  convidado vê "Faça login para finalizar o pedido"), rodapé "Sprint S3 ·
  Pagamento e checkout", logout volta ao cardápio.
- `src/App.css`: estilos do checkout (fieldsets, passos, QR, detalhe do pedido).
- `package.json` / `package-lock.json`: `qrcode@1.5.4` + `@types/qrcode` (dev).
- Testes novos: `src/test/checkout.test.ts` (8), `src/test/cardTokenize.test.ts` (8),
  `src/test/Checkout.test.tsx` (7), `src/test/OrdersView.test.tsx` (3) — **26 novos**;
  `src/test/App.test.tsx` atualizado (rodapé S2 → S3).

## Divergências do contrato (encontradas no backend real e adaptadas)

O contrato da tarefa dizia que os itens do preview/pedido teriam
`{id, name, ..., lineTotal}` e que `GET /api/orders` devolveria pedidos
completos. O backend implementado devolve:

1. **Itens**: `PreviewItemDto` / `OrderItemDto` =
   `{cartItemId, description, quantity, unitPrice, total}` — não há `name` nem
   `lineTotal`. O front foi adaptado (`PreviewItem` com `description`/`total`;
   revisão e detalhe usam esses campos). Sem a adaptação, a revisão mostraria
   "Item 1" sem preço.
2. **Lista de pedidos**: `GET /api/orders` devolve `OrderSummaryDto` =
   `{orderId, number, status, storeId, fulfillment, total, etaMinutes,
   paymentMethod, paymentStatus, createdAt}` — sem `payment` aninhado, sem
   subtotal/frete/itens/etaLabel. O front ganhou o tipo `OrderSummary` e a
   lista usa `paymentMethod`/`etaMinutes`; o detalhe continua vindo de
   `GET /api/orders/{id}` (pedido completo).
3. **Códigos extras**: o backend também emite `empty_cart` (preview com
   carrinho vazio) e `address_required` — mapeados em `blockMessage`.
4. **Pix fake no BFF**: `paymentId` e `pixQrCode` vêm como strings
   `"fake-..."` (não são data-URL de imagem). O front só usa `pixQrCode` se
   começar com `data:image`; caso contrário gera o QR a partir do
   `pixCopyPaste` (que é um EMV válido de demonstração). Nada de QR falso.
5. Demais pontos do contrato confirmados no código real: preview 200 mesmo
   bloqueado, create bloqueado → 400 com os mesmos códigos, pedido mínimo
   R$ 25,00, ETA entrega 50 min ("40–60 min"), retirada 25 min ("25 min"),
   número do pedido no formato `"20261205-0001"` (string).

## O que é fake/dev (honesto)

- **Pix**: o BFF gera `pixCopyPaste`/`pixQrCode`/`paymentId` falsos (prefixo
  `fake-`) e expira em 30 min; nenhum pagamento real acontece e o webhook real
  do Mercado Pago não está ligado. O QR exibido é gerado de verdade a partir
  do copia-e-cola (lib `qrcode`), não é desenho falso.
- **Cartão**: `tokenizeCard` gera `tok_dev_<last4>_<aleatório>` localmente; o
  BFF aceita o token como demonstração. Nenhum dado do cartão é persistido nem
  enviado. A tokenização real (MercadoPago.js + public key) é o ponto de
  integração em `src/lib/cardTokenize.ts` (`CARD_TOKENIZE_MODE = 'real'`).
- **Preços**: continuam os provisórios da S2 (nenhum valor novo foi inventado).

## Resultados de build/testes/smoke (verificados em 2026-12-05)

### Frontend
```
cd apps/web
npm run test  → 12 arquivos, 122 testes, 122 passed, 0 failed (antes: 96; +26 novos)
npm run lint  → exit 0, zero erros
npm run build → exit 0 (dist/index.html 1,05 kB; CSS 7,71 kB; JS 323,69 kB, gzip 98,01 kB)
npm run preview + curl → / e /assets/*.js = HTTP 200
```

### Backend — build (só para validar a integração; código do backend não tocado)
```
dotnet build → Build succeeded, 0 Warning(s), 0 Error(s)
```

### Integração front ↔ BFF ao vivo (BFF :5276, Development/InMemory, rodado p/ o smoke e parado)
- Registro 201 + token; endereço com coordenadas criado; pizza M Calabresa
  (54,90) + refrigerante lata ×2 (12,00) no carrinho.
- `POST /api/checkout/preview` (entrega, pix) → 200: subtotal 66,90, frete
  5,00, total 71,90, mínimo 25,00 atingido, ETA "40–60 min", `blocked: []`,
  `canCheckout: true`, itens com `description`/`total`.
- `POST /api/checkout/orders` (pix) → 201, nº `20261205-0001`,
  `awaiting_payment`, `pixCopyPaste` EMV fake, `pixExpiresAt` +30 min.
- `GET /api/orders/{id}` → pedido completo (polling); `GET /api/orders` →
  resumo com `paymentMethod: "pix"`.
- Dinheiro com `changeFor: 100` → 201 `confirmed`; cartão com
  `cardToken: "tok_dev_4242_abc123"` → 201 `awaiting_payment`; retirada →
  preview com frete 0 e ETA "25 min".
- Via proxy do Vite (:5173): `GET /api/stores` → 200;
  `POST /api/checkout/preview` → 200 com bloqueio `empty_cart`
  (usuário novo, carrinho vazio) — o front trata o bloqueio.
- O "FAIL" do script de smoke era um bug do próprio script (check placeholder
  invertido); todos os checks reais passaram.

## Como rodar

```bash
cd ~/workspace/pizzaria-digital
export DOTNET_ROOT=~/.dotnet PATH=$PATH:~/.dotnet DOTNET_CLI_TELEMETRY_OPTOUT=1 TMPDIR=~/tmp-dotnet
cd src/server/src/Pizzaria.Bff && dotnet run --urls http://localhost:5276  # BFF (Development: InMemory)
cd apps/web && npm install && npm run dev   # http://localhost:5173, /api e /auth com proxy p/ o BFF
# Testes: apps/web → npm run test && npm run lint && npm run build
```

## Pendências / fora de escopo desta etapa

1. **Tokenização real do Mercado Pago**: sem public key, o cartão continua em
   modo fake/dev. Quando houver a credencial, plugar o MercadoPago.js em
   `tokenizeCard` (modo `real`) — nenhum outro arquivo precisa mudar.
2. **Webhook real do Mercado Pago**: o BFF já tem o endpoint com HMAC; falta a
   configuração do `WebhookSecret` e o apontamento no painel do Mercado Pago.
   O front já está pronto (polling) e não precisa de mudança.
3. **Testes xUnit do backend** (117 + os novos da S3) nunca executaram nesta VM
   (testhost não conecta); Postgres real não validado (sem Docker). Herdado de S0–S2.
4. **Google login adiado** (sem credenciais OAuth); envio real de e-mail de
   reset não existe. Herdado de S1.
5. **Preços provisórios** — confirmar com a operação (Fase 0 do PRD).
6. S3 continua futura no Jira (sprint id 4); S0 ativa até 11 dez 2026. Nada foi
   alterado no Jira. Nada foi commitado (o coordenador commita no fim).
