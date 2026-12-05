# Sprint S2 — Montador e carrinho — Status

Projeto: Pizzaria Digital · Jira PIZ, sprint id 3, **continua futura** (S0 ativa 05–11 dez 2026; S1 futura).
Data deste relatório: 2026-12-05.
Repositório: `~/workspace/pizzaria-digital/` (git).

> **Escopo: exatamente US-301/302/303/304/401 (24 pts).** Implementada em dois
> agentes paralelos (backend + frontend) e integrada/verificada pelo coordenador.
> Nada foi alterado no Jira.

## Status por história

| História | Pontos | Status | Evidência |
|---|---|---|---|
| US-301 / PIZ-28 — Montador de pizza: tamanho P/M/G, massa, adicionais, remoções e observações com preço ao vivo | 8 | ✅ Pronta e verificada | BFF `GET /api/stores/{id}/builder` (tamanhos, massas, bordas, adicionais, produtos) + `PizzaPricing` no domínio; front `PizzaBuilder.tsx` com preço ao vivo (estimativa rotulada). |
| US-302 / PIZ-29 — Meio a meio: preço pelo maior valor entre os sabores, recalculado e validado no servidor (D1) | 5 | ✅ Pronta e verificada | `PizzaPricing`: meio a meio = maior valor no mesmo tamanho; smoke: G Margherita+Calabresa = 68,50; P Margherita+Chocolate = 48,00. |
| US-303 / PIZ-30 — Borda recheada configurável (requeijão, catupiry, cheddar, chocolate) com adicional por tamanho | 3 | ✅ Pronta e verificada | Adicional P 6 / M 8 / G 10; smoke: G + catupiry = 78,50; P + chocolate = 54,00. |
| US-304 / PIZ-31 — Bebidas e extras (refrigerantes, sobremesas, entradas) no mesmo carrinho | 3 | ✅ Pronta e verificada | 9 produtos seed por loja; smoke: refrigerante lata ×3 = 18,00. |
| US-401 / PIZ-32 — Carrinho editável: quantidades, remoção e totais sempre validados no servidor | 5 | ✅ Pronta e verificada | `GET/POST /api/cart/items`, `PUT` quantidade, `DELETE` item, `POST /api/cart/sync` (ignora preço do cliente), `POST /api/cart/validate`; front `CartView.tsx` com totais sempre do servidor. |

## Preços — VALORES PROVISÓRIOS/DEMO (decisão do coordenador)

Verificado por inspeção do plano técnico e do PRD v1.2 em 2026-12-05: **nenhum dos
dois documentos traz valores de preço** — só regras. O rodapé do PRD diz que
"preços, fatias e tempos operacionais ainda precisam de validação com a operação
de cada loja". Os valores abaixo são placeholders a confirmar na Fase 0; NÃO são
preços reais da pizzaria. O exemplo de RF03 (G R$ 60 + R$ 70 + catupiry R$ 12 =
R$ 82) é ilustrativo e NÃO foi usado.

- Base do sabor = `MenuItem.Price` (preço M do cardápio S1). Tamanho: P = base × 0,8;
  M = base × 1,0 (exato); G = base × 1,25. Só P/G são arredondados p/ o múltiplo
  de R$ 0,50 mais próximo. Tamanhos (PRD §5): P 4 fatias (1–2 pessoas), M 6 fatias
  (2–3), G 8 fatias (3–5).
- Meio a meio (D1): maior valor entre os dois sabores no mesmo tamanho.
- Borda: P R$ 6,00; M R$ 8,00; G R$ 10,00 (igual p/ requeijão, catupiry, cheddar,
  chocolate). Sem borda = R$ 0.
- Massa: tradicional (padrão), fina, integral — sem diferença de preço.
- Adicionais (por pizza): mussarela extra 8,00; calabresa extra 8,00; bacon 9,00;
  cebola 3,00; milho 4,00; azeitona 5,00. Remoções grátis, sem desconto.
- Produtos (por loja): refrigerante lata 6,00; 600 ml 8,00; 1,5 L 12,00; 2 L 14,00;
  suco natural 9,00; água 4,00; cerveja 8,00; bruschetta (entrada) 15,00;
  petit gâteau (sobremesa) 16,00.
- Dinheiro: `decimal` (decimal(10,2)), como o `Price` existente.

## O que foi construído

### Backend — BFF .NET 10 (`src/server/`)
- Entidades EF `Product`, `Cart`, `CartItem` (`Cart/CartEntities.cs`, seed via
  `HasData`): 9 produtos nas 2 lojas; carrinho ativo por usuário+loja.
- `Cart/PizzaPricing.cs`: serviço de domínio (nunca no controller) — preço da pizza
  a partir do catálogo; `Cart/CartService.cs`: regras do carrinho, recálculo total
  a cada leitura/mutação; preço do cliente sempre ignorado.
- Endpoints (`Api/Endpoints/CartEndpoints.cs`, registrados em `Program.cs`):
  `GET /api/stores/{id}/builder` (público), `GET /api/cart`,
  `POST /api/cart/items`, `PUT /api/cart/items/{id}`, `DELETE /api/cart/items/{id}`,
  `POST /api/cart/sync`, `POST /api/cart/validate`, `DELETE /api/cart` (todos JWT,
  exceto builder).
- 46 casos xUnit novos (`tests/Pizzaria.Bff.Tests/CartTests.cs`, 27 métodos; total
  117 com S0+S1).
- Decisões: PUT quantity 0 = remover o item; carrinho vazio é apagado (novo add em
  outra loja não esbarra em `store_mismatch`); sem merge de linhas idênticas;
  `divergences` sempre `[]` nesta sprint (cliente nunca envia preços — o bloqueio
  fica para o checkout S3); reprice mantém snapshot quando o item não pode ser
  reprecificado (86 posterior); só usuário real (Guid) tem carrinho — identidade
  demo S0 recebe 404 `user_not_found`, como `/api/account/me`.

### Frontend — React/Vite (`apps/web/`)
- `src/lib/cart.ts`: cliente tipado (builder, cart, add, update, remove, clear,
  sync, validate), estimativa de preço (espelha o servidor, rotulada como
  estimativa), fallback offline do builder e carrinho de convidado em localStorage
  (só configuração, **sem preços**; mescla idênticos, teto 20, uma loja só).
- `src/components/PizzaBuilder.tsx`: 1 sabor ou meio a meio, P/M/G, massa, borda
  com adicional por tamanho, adicionais, remoções grátis, observações, quantidade,
  preço ao vivo + seção de bebidas/acompanhamentos; sem login vai p/ o carrinho
  local, logado chama a API; erros `store_mismatch`/`item_unavailable`/401 com
  mensagens amigáveis.
- `src/components/CartView.tsx`: resumo da configuração, quantidade editável (+/−
  e campo, 1–20), remover, subtotal/total **sempre do servidor**, "Validar totais",
  limpar, estado vazio; convidado mostra estimativas rotuladas.
- `App.tsx`: abas Cardápio / Montar pizza / Carrinho (n), sync do carrinho de
  convidado no login (esvazia o localStorage só após sucesso, avisa pulados),
  aviso de carrinho de outra loja ao trocar de loja. Rodapé "Sprint S2".

## Correções do coordenador na integração (2026-12-05)

1. **Arredondamento do M (bug real):** a primeira versão do backend arredondava
   também o M (49,90 → 50,00). Corrigido pelo agente de backend: M é exato, só
   P/G arredondam. O front replicava a regra antiga na estimativa (50,00 no
   montador vs 49,90 no cardápio) — corrigido pelo coordenador em
   `src/lib/cart.ts` (`estimatePizzaPrice`: fator 1,0 não arredonda) e nas
   expectativas de 8 testes (`cart.test.ts`, `PizzaBuilder.test.tsx`).
2. **IDs de produtos divergentes (bug real):** o backend semeava `refri-lata`,
   `refri-600ml`, `refri-1-5l`, `refri-2l`; o front (contrato) usava
   `refrigerante-lata`, `refrigerante-600ml`, `refrigerante-1-5l`,
   `refrigerante-2l`. O smoke do coordenador falhou 4× por isso (produto
   `item_unavailable`). Corrigido pelo coordenador: backend alinhado ao contrato
   (`CartEntities.cs`, `CartTests.cs`, `S2-BACKEND.md`).

## Resultados de build/testes/smoke (verificados pelo coordenador em 2026-12-05)

### Backend
```
dotnet build → Build succeeded, 0 Warning(s), 0 Error(s)
dotnet test  → NÃO RODOU (6ª falha do testhost nesta VM, 5ª do agente de backend + esta):
  vstest.console process failed to connect to testhost process after 300 seconds
  (VSTEST_CONNECTION_TIMEOUT=300, ~314 s). Nenhum dos 117 testes executou.
  Não é falha de teste — rodar `dotnet test` no CI ou máquina com mais recursos.
```

### Backend — smoke do agente (após a correção do arredondamento): 29 PASS, 0 FAIL
Primeira rodada: 22 PASS / 7 FAIL (bug do arredondamento do M).

### Backend — smoke do coordenador (`dotnet run` + curl, :5276, Development/InMemory)
- 1ª rodada: **14 PASS, 4 FAIL** — todos pelo bug dos IDs de produto (acima).
- 2ª rodada (após a correção): **17 PASS, 0 FAIL** — registro 201, login, builder
  (bordas + produtos), pizza M Calabresa 54,90 exato, meio a meio G + catupiry
  78,50, refrigerante lata ×3 = 18,00, total 151,40, PUT quantidade 200, DELETE
  produto 200, validate `divergences: []`, 86 → 400, sem JWT → 401, sync ignora
  preço falso (P Margherita = 40,00) e pula inválido, health OK.

### Frontend
```
npm run test  → 8 arquivos, 96 testes, 96 passed, 0 failed (antes: 50; +46 novos)
npm run lint  → exit 0, zero erros
npm run build → exit 0 (JS 274,59 kB, gzip 81,94 kB)
npm run preview + curl → / /assets/*.js /manifest.webmanifest /sw.js /icons/icon-512.svg = HTTP 200
```

### Integração front ↔ BFF (verificada pelo coordenador, BFF :5276 + Vite :5173)
- 1ª rodada: 3 PASS (builder, menu e app via proxy); etapa de login inválida —
  usuário não existia no InMemory novo (cada `dotnet run` zera o banco); não é
  falha do produto.
- 2ª rodada: **5 PASS, 0 FAIL** — registro 201 via proxy, login via proxy, add
  meio a meio P Margherita+Chocolate com borda chocolate = 54,00 (59,90×0,8 =
  47,92→48,00 + 6,00), add 201, carrinho total 108,00 (×2).

## Como rodar

```bash
cd ~/workspace/pizzaria-digital
export DOTNET_ROOT=~/.dotnet PATH=$PATH:~/.dotnet DOTNET_CLI_TELEMETRY_OPTOUT=1 TMPDIR=~/tmp-dotnet
cd src/server && dotnet run          # BFF http://localhost:5276 (Development: InMemory)
cd apps/web && npm run dev           # http://localhost:5173, /api e /auth com proxy p/ o BFF
# Testes: apps/web → npm run test && npm run lint && npm run build; src/server → dotnet build && dotnet test
```

## Pendências / fora de escopo desta etapa

1. **Testes xUnit (117 no total) nunca executaram nesta VM** (testhost não conecta
   nem com 300s, 6 tentativas). Rodar no CI ou máquina com mais recursos.
2. **Postgres real não validado** (sem Docker daemon; só InMemory). Validar seed de
   `Product`, índice único `(UserId, StoreId)` e `text[]`.
3. **Preços provisórios** — confirmar cardápio/preços reais por loja com a operação
   (Fase 0 do PRD) antes de tratar os valores como definitivos.
4. Google login adiado (sem credenciais); envio real de e-mail de reset não existe.
5. S3 precisará bloquear no checkout item 86 e divergência de preço (nesta sprint
   só ignorado/mantido); papéis de admin chegam em S4 (pausar item aceita qualquer
   JWT válido).
6. S2 continua futura no Jira (sprint id 3); S0 ativa até 11 dez 2026. Nada foi
   alterado no Jira.
