# Sprint S2 — Montador e carrinho — Frontend — Status

Projeto: Pizzaria Digital · Jira PIZ, sprint S2 (futura; S0 ativa 05–11 dez 2026).
Data deste relatório: 2026-12-05.
Repositório: `~/workspace/pizzaria-digital/` (git, árvore com as alterações abaixo
**não commitadas** — o coordenador fará o commit).

> **Escopo deste relatório: só o frontend** (`apps/web/`). O backend da S2
> está sendo feito em paralelo por outro agente e **não foi tocado** (só
> lido para conferir o contrato — ver "Alinhamento com o backend"). Nada
> foi alterado no Jira.

## O que foi construído

### Novos arquivos

| Arquivo | O quê |
|---|---|
| `apps/web/src/lib/cart.ts` | Cliente tipado do carrinho + montador: `fetchBuilderOptions`, `getCart`, `addItem`, `updateQuantity`, `removeItem`, `clearCart`, `syncCart`, `validateCart`, `friendlyCartError`, `estimatePizzaPrice`, `roundToNearestHalf`, `fallbackBuilderOptions`; carrinho de convidado em localStorage (`loadGuestCart`, `addGuestItem`, `updateGuestQuantity`, `removeGuestItem`, `clearGuestCart`, `guestCartItemCount`); tipos `BuilderOptions`, `Cart`, `CartItem`, `GuestCartItem`, `AddPizzaInput`, `AddProductInput`, `SyncResult`, `CartValidation` |
| `apps/web/src/components/PizzaBuilder.tsx` | Montador: 1 sabor ou meio a meio, tamanho P/M/G, massa, borda (nenhuma + 4, com adicional por tamanho), adicionais, remoções (grátis), observações, quantidade, preço ao vivo (estimativa, rotulada), botão "Adicionar ao carrinho", seção "Bebidas e acompanhamentos" com os produtos do builder |
| `apps/web/src/components/CartView.tsx` | Carrinho: lista com resumo da configuração e preço unitário, quantidade editável (+/− e campo, 1–20), remover, subtotal/total do servidor, "Validar totais", limpar carrinho, estado vazio amigável; sem login mostra o carrinho de convidado com preços estimados (rotulados) |
| `apps/web/src/test/cart.test.ts` | 23 testes: cliente (rotas/corpos do contrato, sem preços nos payloads), estimativa de preço, carrinho de convidado |
| `apps/web/src/test/PizzaBuilder.test.tsx` | 12 testes: preço ao vivo, meio a meio, borda/adicionais, quantidade, adicionar (convidado e logado), loja diferente, item indisponível, produtos |
| `apps/web/src/test/CartView.test.tsx` | 11 testes: totais do servidor, editar/remover/validar/limpar (logado), estimativas e edição local (convidado), estado vazio |

### Arquivos alterados

| Arquivo | O quê |
|---|---|
| `apps/web/src/App.tsx` | Abas "Cardápio / Montar pizza / Carrinho (n)" na tela da loja; carrega opções do montador por loja; carrega o carrinho do servidor ao logar; sincroniza o carrinho de convidado no login (e esvazia o localStorage só após o sync com sucesso, listando os pulados); aviso de carrinho de outra loja ao trocar de loja, com botão "Esvaziar carrinho e trocar de loja"; rodapé "Sprint S2 · Montador e carrinho" |
| `apps/web/src/App.css` | Estilos de abas, montador e carrinho |
| `apps/web/src/lib/auth.ts` | `tryRefresh` passou a ser exportado (1 linha) para o cliente do carrinho reutilizar o refresh automático ao 401 — sem mudar o comportamento de conta |
| `apps/web/src/test/App.test.tsx` | Asserção do rodapé atualizada para "Sprint S2 · Montador e carrinho" |

## Decisões

- **Preço ao vivo é estimativa, e diz isso.** O montador mostra "Estimativa: R$ X" +
  "Estimativa — o total final é confirmado pelo servidor ao adicionar ao
  carrinho." O carrinho logado exibe **sempre** subtotal/total do servidor;
  o carrinho de convidado exibe totais estimados, rotulados como estimativa.
- **Estimativa espelha a fórmula do servidor.** Meio a meio = maior valor
  (D1); preço do sabor no tamanho = preço M × fator, arredondado para o
  múltiplo de R$ 0,50 mais próximo; + borda (por tamanho) + adicionais;
  × quantidade. A regra de arredondamento foi encontrada no código do
  backend (`PizzaPricing.RoundToNearestHalf`/`FlavorPriceAtSize`) e replicada
  em `roundToNearestHalf` — ver "Observação sobre o arredondamento" abaixo.
- **Carrinho de convidado sem preços.** Os itens no localStorage
  (`pizzaria-digital:cart:guest:v1`) guardam só a configuração (sabores,
  tamanho, massa, borda, extras, remoções, observações, quantidade). O
  payload de `POST /api/cart/sync` é verificado nos testes para não conter
  nenhum campo de preço. Itens idênticos se mesclam (quantidade soma, teto
  20). O carrinho de convidado é de uma loja: adicionar item de outra loja
  é recusado com mensagem amigável.
- **Sincronização no login.** `handleAuthSuccess` (cadastro ou login) chama
  `POST /api/cart/sync` com os itens locais quando há carrinho de
  convidado; só esvazia o localStorage após o sync com sucesso e mostra
  aviso com os itens pulados (`skipped[].reason`) quando houver. Se o sync
  falhar, o carrinho local é preservado e o usuário é avisado. Sem itens
  locais, só carrega o carrinho do servidor.
- **Carrinho por loja.** Trocar de loja com carrinho ativo de outra loja
  mostra o aviso "Seu carrinho pertence à loja X…" com a opção de esvaziar
  o carrinho. O montador também recusa a adição antes de chamar a API
  nesse caso; os erros `store_mismatch` / `item_unavailable` / 401 da API
  viram mensagens amigáveis (`friendlyCartError`).
- **Fallback offline do montador.** Se `GET /api/stores/{id}/builder`
  falhar, o App usa `fallbackBuilderOptions` (dados do contrato: tamanhos,
  massas, bordas, adicionais e produtos) e o montador avisa que está
  mostrando as opções salvas no aparelho. Os adicionais de borda
  (P 6 / M 8 / G 10, iguais para as 4 bordas) foram confirmados no código
  do backend (`PizzaPricing.Crusts`); a API continua sendo a fonte da
  verdade quando está no ar.
- **Produtos do builder.** Bebidas/acompanhamentos (9 itens do contrato)
  aparecem no montador com botão "Adicionar" (quantidade 1; repete para
  somar). Nenhum sabor ou preço foi inventado: só Margherita 49,90,
  Calabresa 54,90 e Chocolate com Morango 59,90 do cardápio/demo.
- **Quantidade.** O campo de quantidade do montador usa rascunho (como o
  do carrinho): apagar o valor e digitar outro funciona — um teste
  encontrou e corrigiu o bug do campo controlado que transformava "2" em
  "12". Quantidade válida: 1–20, validada no cliente e no servidor.

## Alinhamento com o backend (leitura, sem alteração)

O backend da S2 já existe na árvore (arquivos não commitados do agente de
backend: `CartEndpoints.cs`, `Cart/`, `CartTests.cs`) e o BFF **não estava
no ar** — a integração ao vivo ficou pendente (ver "Pendências"). Só li o
código para conferir o contrato:

- Rotas presentes: `GET /stores/{id}/builder`, `GET /cart`, `POST /cart/items`,
  `PUT /cart/items/{itemId}`, `DELETE /cart/items/{itemId}`,
  `POST /cart/sync`, `POST /cart/validate`, `DELETE /cart` — todas as do
  contrato.
- `AddItemRequest(StoreId, Kind, FlavorIds, Size, Dough, Crust, ExtraIds,
  RemovedIngredients, ProductId, Notes, Quantity)` — **idêntico** ao corpo
  enviado pelo front. `SyncRequest(StoreId, Items)` — idêntico.
- `CartItemDto` devolve `FlavorNames`, `CrustName`, `ExtraIds`,
  `RemovedIngredients`, `UnitPrice`, `LineTotal` — compatível com o tipo
  `CartItem` do front.
- Preço do servidor: maior sabor no tamanho (D1) + borda + extras, com
  arredondamento p/ R$ 0,50 por sabor — replicado na estimativa local.
- Bordas: mesmo adicional por tamanho para as 4 bordas (6/8/10) — confirma
  o fallback offline do front.

## Resultados de build/testes (verificados em 2026-12-05)

### Frontend — ✅ tudo verde

```
cd apps/web
npm run test  → 8 arquivos, 96 testes, 96 passed, 0 failed (12,11 s)
                (antes da S2: 5 arquivos, 50 testes — +46 testes: 23 cart,
                12 PizzaBuilder, 11 CartView)
npm run lint  → OK, exit 0, zero erros (ESLint)
npm run build → OK, exit 0 (tsc + Vite; dist/index.html 1,05 kB;
                CSS 6,81 kB; JS 274,58 kB, gzip 81,93 kB)
npm run preview + curl → / /assets/index-*.js /manifest.webmanifest
                /sw.js /icons/icon-512.svg = HTTP 200
```

## Observação sobre o arredondamento (para o coordenador / Miguel)

O backend da S2 arredonda o preço de **cada sabor no tamanho** para o
múltiplo de R$ 0,50 mais próximo — inclusive no tamanho M (fator 1,0).
Na prática: Margherita M sai a **R$ 50,00** (e não R$ 49,90), Calabresa M
a **R$ 55,00** (não R$ 54,90) e Chocolate com Morango M a **R$ 60,00**
(não R$ 59,90). O front replica a regra na estimativa, então o valor
mostrado no montador é igual ao que o servidor cobrará — mas o cardápio
continua exibindo 49,90/54,90/59,90. Vale confirmar com o Miguel se esse
arredondamento é intencional (preço "redondo" no checkout) ou se o preço
do cardápio deveria valer sem arredondar. **Não alterei o backend** — só
registro a divergência aparente.

## Pendências

1. **Integração front ↔ BFF (ao vivo) pendente.** O BFF não estava no ar
   quando cheguei a essa etapa (`curl :5276/health` sem resposta) e o
   backend da S2 ainda está em arquivos não commitados do agente paralelo.
   Validar, com o BFF rodando: `GET /builder` via proxy do Vite, adicionar
   pizza/produto logado e convidado, sync após login, validate, e o fluxo
   store_mismatch. Até lá, a integração foi validada só com mocks.
2. **Testes xUnit do backend (71 da S1 + novos da S2) nunca executaram
   nesta VM** (testhost não conecta — pendência herdada da S0/S1).
3. **Postgres real / Docker não validados** (sem daemon nesta VM —
   pendência herdada da S0/S1).
4. Confirmar com o Miguel o arredondamento p/ R$ 0,50 (ver observação
   acima) antes de considerar o preço final fechado.

## Como rodar

```bash
cd ~/workspace/pizzaria-digital
# BFF (quando o backend da S2 estiver no ar):
export DOTNET_ROOT=~/.dotnet PATH=$PATH:~/.dotnet DOTNET_CLI_TELEMETRY_OPTOUT=1 TMPDIR=~/tmp-dotnet
cd src/server && dotnet run          # BFF em http://localhost:5276
cd apps/web && npm install && npm run dev   # http://localhost:5173, /api com proxy p/ o BFF
# Testes: cd apps/web && npm run test && npm run lint && npm run build
```
