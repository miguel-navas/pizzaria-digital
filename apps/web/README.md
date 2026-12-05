# Pizzaria Digital — Web (PWA)

Frontend React 19 + TypeScript + Vite 8 do projeto Pizzaria Digital.

## Scripts

| Comando         | O que faz                                  |
| --------------- | ------------------------------------------ |
| `npm run dev`   | Servidor de desenvolvimento (HMR)          |
| `npm run build` | Type-check (`tsc -b`) + build de produção  |
| `npm run preview` | Serve o build de produção localmente     |
| `npm run lint`  | ESLint                                     |
| `npm run test`  | Vitest (jsdom + Testing Library)           |
| `npm run test:watch` | Vitest em modo watch                  |

## PWA

- `public/manifest.webmanifest` — nome, ícones SVG, `display: standalone`, `start_url: /`.
- `public/sw.js` — service worker manual:
  - app shell: cache-first (pré-cache na instalação);
  - cardápio (`/api/menu`, legado da S0, e `/api/stores/*/menu` da S1):
    stale-while-revalidate, com fallback 503 offline;
  - demais GETs: network-first com fallback ao cache.
- `src/lib/menuCache.ts` — mesma estratégia em localStorage (TTL 10 min),
  com uma chave de cache por loja; em caso de falha usa o cardápio demo.
- `src/lib/api.ts` — cliente tipado do BFF (S1): `fetchStores(lat?, lng?)`,
  `fetchStoreHome(storeId)`, `fetchMenu(storeId, { category, q? })`.
  Em dev, o Vite faz proxy de `/api` para `http://localhost:5276` (BFF);
  em produção, o nginx faz proxy de `/api/` para o serviço `bff`.
- O SW só é registrado em build de produção (`src/lib/registerServiceWorker.ts`);
  em `npm run dev` ele não é registrado.

### Como testar a instalação

1. `npm run build && npm run preview` (ou suba o container `web` do Compose).
2. Abra http://localhost:4173 (ou :3000 no container) no Chrome/Edge.
3. DevTools → Application → Manifest: confira nome, ícones e `start_url`.
4. DevTools → Application → Service Workers: o SW deve estar ativo;
   em Network, marque "Offline" e recarregue — a home e o cardápio demo
   continuam disponíveis.
5. Na barra de endereço aparece o ícone de instalação (ou menu ⋮ →
   "Instalar Pizzaria Digital").

## Estrutura

- `src/App.tsx` — home S1: seletor de loja do BFF (com geolocalização e
  aviso de loja fechada), home da loja (categorias, selos, último pedido,
  promoções) e cardápio com filtros por categoria e busca por ingrediente.
- `src/data/menu.ts` — lojas e pizzas demo (fallback offline; só as 3 pizzas
  do PRD: Margherita, Calabresa e Chocolate com Morango).
- `src/lib/api.ts` — cliente tipado do BFF (lojas, home da loja, cardápio).
- `src/lib/menuCache.ts` — cache SWR do cardápio, por loja.
- `src/test/` — testes (Vitest): cliente da API, render da home, seletor de
  loja, filtros/busca, geolocalização, cache/offline.
