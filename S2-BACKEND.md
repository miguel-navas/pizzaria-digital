# Sprint S2 — Montador e carrinho — Backend — Relatório

Projeto: Pizzaria Digital · Jira PIZ, sprint S2 (futura — S0 ativa até 11 dez 2026).
Data deste relatório: 2026-12-05.
Repositório: `~/workspace/pizzaria-digital/` (git, HEAD `ab45a32`).
**Nada foi commitado** — alterações no working tree, para o coordenador commitar.
**Nada foi alterado no Jira nem em `apps/web/`** (há mudanças no front no working
tree — `App.tsx`, `CartView.tsx`, `PizzaBuilder.tsx`, `S2-FRONTEND.md` — que são
do agente de frontend paralelo, não deste relatório).

## Arquivos criados / alterados (backend)

| Arquivo | O quê |
|---|---|
| `src/server/src/Pizzaria.Bff/Cart/CartEntities.cs` (novo) | Entidades `Product`, `Cart`, `CartItem` + seed dos 9 produtos demo |
| `src/server/src/Pizzaria.Bff/Cart/PizzaPricing.cs` (novo) | Serviço de domínio de preço da pizza (única fonte de preço de pizza) |
| `src/server/src/Pizzaria.Bff/Cart/CartService.cs` (novo) | Serviço de domínio do carrinho (regras, validações, reprice) |
| `src/server/src/Pizzaria.Bff/Api/Endpoints/CartEndpoints.cs` (novo) | Endpoints `/api/stores/{id}/builder` e `/api/cart*` |
| `src/server/src/Pizzaria.Bff/Infrastructure/Data/AppDbContext.cs` | DbSets `Products`, `Carts`, `CartItems` + config + seed de produtos |
| `src/server/src/Pizzaria.Bff/Program.cs` | Registra `CartService` (scoped) + `MapCartEndpoints()` |
| `src/server/tests/Pizzaria.Bff.Tests/CartTests.cs` (novo) | 27 métodos de teste (22 `[Fact]` + 5 `[Theory]`), **46 casos** no total |

## Decisões de preço (PROVISÓRIAS — decisão do coordenador)

Nem o plano técnico nem o PRD v1.2 trazem valores de preço — só regras. Todos os
valores abaixo são **provisórios/demo, a confirmar com a operação (Fase 0 do PRD)**.
Documentados assim nos comentários de `PizzaPricing.cs`, `CartEntities.cs` e
`CartTests.cs`. **Não apresentá-los como preços reais.**

- Base do sabor = `MenuItem.Price` (preço M): Margherita 49,90 · Calabresa 54,90 ·
  Chocolate com Morango 59,90 (seed S1, inalterado).
- Tamanho: P = base × 0,8; M = base × 1,0; G = base × 1,25.
  **M é o base exato, nunca arredondado** — o `Price` do cardápio É o preço M.
  P e G são arredondados para o múltiplo de R$ 0,50 mais próximo
  (ex.: 49,90 × 0,8 = 39,92 → 40,00; 49,90 × 1,25 = 62,375 → 62,50).
  *Correção encontrada no smoke test:* a primeira versão arredondava também o M
  (49,90 → 50,00; 54,90 → 55,00) — o que mudaria o preço do cardápio. Corrigido
  em `PizzaPricing.FlavorPriceAtSize` (fator 1,0 retorna o base sem arredondar);
  smoke re-rodado: 29/29 PASS.
- Meio a meio (D1): **maior valor** entre os dois sabores naquele tamanho.
- Borda recheada (requeijão, catupiry, cheddar, chocolate): P R$ 6,00; M R$ 8,00;
  G R$ 10,00 — igual para todos os sabores de borda. Sem borda = R$ 0.
- Massa (tradicional/fina/integral): sem diferença de preço.
- Adicionais (por pizza, somados uma vez por unidade): mussarela extra 8,00;
  calabresa extra 8,00; bacon 9,00; cebola 3,00; milho 4,00; azeitona 5,00.
  Remoções de ingredientes: grátis, sem desconto.
- Produtos avulsos (preço unitário × quantidade, seed nas 2 lojas): Refrigerante
  lata 6,00; 600 ml 8,00; 1,5 L 12,00; 2 L 14,00; Suco natural 9,00; Água 4,00;
  Cerveja 8,00; Bruschetta (entrada) 15,00; Petit gâteau (sobremesa) 16,00.
- Dinheiro: `decimal`, `decimal(10,2)` como o `Price` existente.
- O exemplo de RF03 do PRD (G R$ 60 + R$ 70 + catupiry R$ 12 = R$ 82) é
  **ilustrativo** e não foi usado em nenhum valor.
- `total == subtotal` nesta sprint (sem taxa de entrega nem desconto — S3/S5).

## Modelo

- `Product`: chave composta `(StoreId, Id)` (como `MenuItem`), `Name`,
  `Description`, `Price`, `Kind` (`bebida`|`entrada`|`sobremesa`), `Available`.
  Seed: 9 produtos × 2 lojas = 18 linhas.
- `Cart`: `Id` Guid, `UserId` Guid, `StoreId`, `CreatedAt`, `UpdatedAt`.
  Índice único `(UserId, StoreId)` — um carrinho ativo por usuário+loja.
- `CartItem`: `Id` Guid, `CartId` (cascade), `Kind` (`pizza`|`product`),
  `Quantity`, `UnitPrice` (snapshot calculado pelo servidor), `Notes`.
  Pizza: `FlavorIds` (1–2), `FlavorNames` (snapshot), `Size`, `Dough`,
  `Crust` (nullable), `CrustName` (snapshot), `ExtraIds`, `RemovedIngredients`.
  Produto: `ProductId`, `ProductName` (snapshot).
  Listas `List<string>` mapeadas como no `MenuItem.Ingredients` (`text[]` no
  Postgres, em memória no InMemory).

## Endpoints (grupo `/api`, erros `{error, detail?}` no padrão existente)

| Endpoint | Comportamento |
|---|---|
| `GET /api/stores/{storeId}/builder` (público) | `{storeId, sizes:[{id,slices,serves,factor}] (P 4/0,8; M 6/1,0; G 8/1,25), doughs, crusts:[{id,name,surchargeBySize:{P:6,M:8,G:10}}], extras:[{id,name,price}], products:[{id,name,description,price,kind,available}]}`. Sabores NÃO duplicados aqui — vêm de `GET /api/stores/{id}/menu`. Loja inexistente → 404 `store_not_found`. |
| `GET /api/cart` (JWT) | Carrinho ativo reprecificado. Sem carrinho: `{storeId:null, items:[], subtotal:0, total:0}` — **não cria** carrinho vazio. |
| `POST /api/cart/items` (JWT) | 201 `{item, cart}` (item criado + carrinho recalculado). Validações: loja 404; `item_unavailable` (sabor/produto inexistente ou 86); 1–2 sabores; sabores distintos (`duplicate_flavors`); size/crust/extra inválidos; quantity 1–20; loja diferente da do carrinho ativo → 400 `store_mismatch`. Preço sempre do servidor. |
| `PUT /api/cart/items/{itemId}` (JWT) | `{quantity}` 1–20; **quantity 0 = remover o item** (decisão S2, documentada). 404 `cart_item_not_found` se não é do usuário. Retorna carrinho recalculado. |
| `DELETE /api/cart/items/{itemId}` (JWT) | Remove; 404 se não é do usuário. Retorna carrinho recalculado. |
| `POST /api/cart/sync` (JWT) | Reprecifica o carrinho de convidado, **substitui** o carrinho da loja, ignora itens inválidos e os lista em `skipped:[{index, reason}]`. Retorna o carrinho recalculado + `skipped`. Loja diferente → 400 `store_mismatch`; loja inexistente → 404. |
| `POST /api/cart/validate` (JWT) | `{subtotal, total, items:[{itemId, unitPrice, lineTotal}], divergences:[]}`. `divergences` é **sempre `[]` nesta sprint**: o cliente nunca envia preços, então não há o que divergir — o bloqueio por divergência é do checkout (S3). |
| `DELETE /api/cart` (JWT) | Limpa o carrinho ativo → 204 (idempotente). |

Regras transversais (em `CartService`, nunca no endpoint):

- Servidor é a única fonte de preço; preço do cliente é ignorado (nunca bloqueia
  aqui — o checkout S3 fará o bloqueio).
- Totais sempre recalculados a cada leitura/mutação (`RepriceAsync`); se um
  sabor/produto não puder ser reprecificado (sumiu do catálogo ou foi pausado
  depois de entrar no carrinho), o snapshot é mantido — o bloqueio no fechamento
  é do checkout (S3).
- Carrinho vazio é apagado junto com o último item — um novo add em outra loja
  não esbarra em `store_mismatch` por um carrinho vazio.
- Adicionar o mesmo item duas vezes cria **duas linhas** (sem merge — não inventado).
- Identidade: só usuário real (Guid na claim, como `/api/account/me`). A
  identidade demo S0 (`demo-...`) não é Guid e recebe 404 `user_not_found`.
- Namespace do domínio é `Pizzaria.Bff.Carts` (e não `Cart`): `Cart` como
  namespace colidia com a classe `Cart` (CS0118).

## Testes (TDD, xUnit + WebApplicationFactory)

`tests/Pizzaria.Bff.Tests/CartTests.cs` — 27 métodos, **46 casos**: builder
público (tamanhos/massas/bordas/adicionais/9 produtos) e 404; carrinho vazio e
401; preço P/M/G por sabor com fator e arredondamento (9 casos); meio a meio =
maior valor em P/M/G; borda por tamanho; adicionais somados; remoção sem
desconto; massa sem diferença de preço; produto × quantidade; totais
recalculados; 86 (sabor pausado → 400, reativado → entra); loja inexistente
404; `store_mismatch`; sem JWT 401; validações (sabores duplicados, 3 sabores,
size/crust/extra inválidos, produto sem id, quantity 0/21); PUT (quantity 2 e
quantity 0 = remover); DELETE item; item de outro usuário → 404; DELETE
`/api/cart` 204 + idempotente; validate (totais + `divergences:[]`); sync
(ignora `unitPrice` do cliente, pula inválidos com `index`/`reason`, substitui
o carrinho, `store_mismatch`, 401). Cada teste registra seu próprio usuário
real (e-mail único); o teste de 86 vive em classe separada com factory própria
(mesmo padrão de `MenuAvailabilityTests`).

## Resultados REAIS de build / teste / smoke (2026-12-05)

### Build — ✅ OK
```
dotnet build → Build succeeded, 0 Warning(s), 0 Error(s)
```

### `dotnet test` — ❌ NÃO RODOU (5ª falha do testhost nesta VM)
```
dotnet test --filter "FullyQualifiedName~CartTests|FullyQualifiedName~CartAvailabilityTests"
  (VSTEST_CONNECTION_TIMEOUT=300, ~308 s)
  vstest.console process failed to connect to testhost process after 300 seconds.
  Test Run Aborted. Nenhum dos 46 casos executou.
```
Não é falha de teste — é a mesma limitação de ambiente das S0/S1 (4 tentativas
anteriores). **Rodar `dotnet test` no CI ou numa máquina com mais recursos**
antes de considerar a cobertura validada.

### Smoke test (`dotnet run` + curl, Development/InMemory, :5276) — ✅ 29 PASS, 0 FAIL
Script em `/tmp/s2-smoke.sh` (efêmero; não commitado). Cobertura real:

- builder 200 (9 produtos, bordas P 6/M 8/G 10) e 404; `GET /api/cart` vazio
  (`storeId:null`) e 401 sem JWT; register 201 + token.
- Margherita M → unitPrice 49,90; meio a meio G (margherita+calabresa) → 68,50;
  chocolate P + requeijão → 54,00; calabresa M + bacon + cebola → 66,90;
  refrigerante-lata ×3 → lineTotal 18,00; total do carrinho **257,30**.
- Erros: outra loja 400 `store_mismatch`; loja inexistente 404
  `store_not_found`; sabores duplicados 400 `duplicate_flavors`; sem JWT 401.
- PUT quantity 2 → total 307,20; PUT quantity 0 remove o item → 207,40;
  DELETE item → 189,40; validate → total 189,40, `divergences:[]`.
- Sync (preço do cliente `unitPrice:1,00` ignorado; sabor inexistente pulado):
  2× calabresa M + suco → total **118,80**, `skipped:[{index:1,
  reason:"item_unavailable"}]`.
- 86: pausar calabresa → add 400 `item_unavailable`; reativar → 200.
- DELETE `/api/cart` → 204; GET após DELETE vazio.

Primeira rodada do smoke: **22 PASS, 7 FAIL** — todos pelo arredondamento do M
(49,90 → 50,00). Causa raiz: `RoundToNearestHalf` aplicado também ao fator 1,0.
Corrigido (M exato) e re-rodado: **29 PASS, 0 FAIL**. O BFF usado no smoke foi
parado ao final (porta 5276 livre).

## Pendências / fora de escopo

1. **Testes xUnit (46 casos novos; 117 no total com S0+S1) nunca executaram
   nesta VM** (testhost não conecta nem com 300 s, 5ª tentativa). Rodar no CI.
2. **Postgres real não validado** (sem Docker nesta VM; só InMemory foi
   exercido). Validar com o compose no ar: seed de `Product` (18 linhas),
   índice único `(UserId, StoreId)`, FKs com cascade de `CartItem` e as
   coleções `List<string>` (`text[]`).
3. Checkout (S3) precisa bloquear: item pausado/indisponível no fechamento e
   divergência de preço — nesta sprint o preço do cliente é só ignorado e o
   snapshot é mantido no reprice quando o item não pode ser reprecificado.
4. `GET /api/cart` e `DELETE /api/cart` operam sobre o carrinho ativo do
   usuário (o mais recentemente atualizado); com o índice único e a regra de
   apagar o carrinho vazio, há no máximo um carrinho por usuário por vez.
5. `POST /api/cart/items` sem merge de linhas idênticas (decisão documentada
   acima); o front decide se agrupa antes de enviar.
6. O front (agente paralelo) consome estes endpoints; integração front ↔ BFF
   fica para o coordenador.
