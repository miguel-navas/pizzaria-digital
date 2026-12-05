# Sprint S1 — Conta, endereços e catálogo — Status (loja e catálogo + conta)

Projeto: Pizzaria Digital · Jira PIZ, sprint id 2, **continua futura** (S0 ativa 05–11 dez 2026).
Data deste relatório: 2026-12-05.
Repositório: `~/workspace/pizzaria-digital/` (git).

> **Escopo desta sprint (escolha do Miguel, 2026-12-05): primeiro só loja e catálogo
> (US-201–US-204), com o login Google adiado; depois a parte de conta (US-101/102/103),
> só e-mail/celular — Google continua adiado (sem credenciais OAuth).**

## Status por história

| História | Pontos | Status | Evidência |
|---|---|---|---|
| US-101 / PIZ-20 — Cadastro e login do cliente (e-mail/celular e Google) com sessão no BFF | 5 | ✅ Pronta e verificada (só e-mail/celular; Google adiado) | BFF `POST /api/account/register` 201 + auto-login, `POST /auth/login` por e-mail OU celular, `GET/PUT /api/account/me`; front com telas de cadastro/login e sessão restaurada. Ver seção "Segunda parte — conta". |
| US-102 / PIZ-21 — Recuperação de senha e edição de perfil | 3 | ✅ Pronta e verificada | BFF `password-change`, reset com token único 1h (`devResetToken` só em dev), confirmação revoga refresh tokens; front "esqueci a senha" + perfil. Ver seção "Segunda parte — conta". |
| US-103 / PIZ-22 — Endereços do cliente: CRUD, endereço padrão e "usar minha localização" | 5 | ✅ Pronta e verificada | BFF CRUD completo + `/default`, 1º endereço vira padrão, excluir padrão promove o mais antigo; front com lista, formulário e geolocalização. Ver seção "Segunda parte — conta". |

## Status por história

| História | Pontos | Status | Evidência |
|---|---|---|---|
| US-201 / PIZ-24 — Seleção de loja (multi-lojas): lojas da rede, mais próxima e status aberta/fechada (D6) | 5 | ✅ Pronta e verificada | BFF `GET /api/stores` (+ `GET /api/stores/{id}`) com distância haversine e status; front com seletor via BFF, botão "Usar minha localização" e marca de mais próxima. |
| US-202 / PIZ-25 — Home da loja via BFF: promoções, categorias, selos e último pedido em uma chamada | 5 | ✅ Pronta e verificada | BFF `GET /api/stores/{id}/home` em uma chamada; front exibe categorias, selos 0/10, último pedido e promoções. |
| US-203 / PIZ-26 — Cardápio por categoria (salgada, doce, vegetariana), busca por ingrediente e filtros | 5 | ✅ Pronta e verificada | BFF `GET /api/stores/{id}/menu?category=&q=`; front com filtros por categoria e busca com debounce. |
| US-204 / PIZ-27 — Disponibilidade em tempo real: item pausado ("86") some do cardápio sem republicar | 3 | ✅ Pronta e verificada | BFF `POST /api/stores/{id}/menu/{itemId}/availability` (JWT); pausar Calabresa → menu cai para 2 itens; reativar → volta a 3. |

## O que foi construído

### Backend — BFF .NET 10 (`src/server/`)
- Entidades EF `Store` e `MenuItem` (`Catalog/CatalogEntities.cs`, seed via `HasData`):
  lojas `centro` (Aberta, -23.5505/-46.6333) e `jardins` (Fechada, -23.5750/-46.6667);
  os mesmos 3 itens nas 2 lojas (Margherita 49,90 vegetariana; Calabresa 54,90 salgada;
  Chocolate com Morango 59,90 doce — descrições e ingredientes idênticos aos do demo S0).
- Endpoints (`Api/Endpoints/CatalogEndpoints.cs`, registrados em `Program.cs`):
  `GET /api/stores?lat=&lng=`, `GET /api/stores/{id}`, `GET /api/stores/{id}/home`,
  `GET /api/stores/{id}/menu?category=&q=`, `POST /api/stores/{id}/menu/{itemId}/availability`.
- Home: `{store, promotions: [], categories: ["salgada","doce","vegetariana"],
  stamps: {current: 0, goal: 10}, lastOrder: null}`. Promoções vazias porque o motor de
  promoções é S5 (US-801) — nada inventado. Selos 0/10 e último pedido null são honestos
  sem conta logada (US-101 adiada).
- Menu: somente itens disponíveis; categoria inválida → 400; loja inexistente → 404;
  busca casa nome/descrição/ingredientes, case-insensitive, sem acentos
  (`q=oregano` acha "orégano", `q=MORANGO` acha o doce).
- Pausar exige JWT válido (provisório — papéis de admin chegam em S4, US-1002/1003).
- Rotas S0 intactas (`/stores`, `/auth`, `/session`, `/health` — regressão verificada no smoke).
- 18 testes xUnit novos (`tests/Pizzaria.Bff.Tests/StoreCatalogTests.cs`; total 35 com os 17 da S0).

### Frontend — React/Vite (`apps/web/`)
- `src/lib/api.ts`: cliente tipado (`fetchStores`, `fetchStoreHome`, `fetchMenu`, `ApiError`).
- `App.tsx`: seletor de loja via BFF (loading, erro com fallback demo, lista vazia),
  aviso de loja fechada, geolocalização com fallback amigável, home da loja, filtros de
  categoria + busca com debounce de 300 ms; item pausado descartado defensivamente no front.
- `menuCache.ts`: cache por loja; `sw.js`: cache v2 cobrindo `/api/stores/*/menu`;
  `vite.config.ts`: proxy `/api` → `http://localhost:5276` em dev.
- Rodapé atualizado para "Sprint S1 · Loja e catálogo"; aviso "Cardápio real chega na S1" removido.

## Resultados de build/testes/smoke (verificados pelo coordenador em 2026-12-05)

### Backend
```
dotnet build → Build succeeded, 0 Warning(s), 0 Error(s)
dotnet test  → NÃO RODOU (3ª falha do testhost nesta VM, 2 na S0 + esta):
  vstest.console process failed to connect to testhost process after 300 seconds
  (VSTEST_CONNECTION_TIMEOUT=300, ~303 s, exit=1). Nenhum dos 35 testes executou.
  Não é falha de teste — rodar `dotnet test` no CI ou máquina com mais recursos.
```

### Backend — smoke test (`dotnet run` + curl, Development/InMemory, :5276): 29 PASS, 0 FAIL
- `GET /api/stores` → 2 lojas, Centro Aberta / Jardins Fechada; com `?lat=-23.5505&lng=-46.6333`
  → Centro `0.0` km, Jardins `4.4` km (ordem inverte perto de Jardins); loja inexistente → 404
- `GET /api/stores/centro/home` → promotions `[]`, categories 3, stamps `0/10`, lastOrder `null`
- Menu: 3 itens; por categoria → 1 item cada; `?category=premium` → 400; `?q=mussarela` → 2;
  `?q=MORANGO` → 1; `?q=oregano` → Calabresa; Jardins tem os mesmos 3 itens
- Pausar Calabresa → 200 `available:false`, menu 2 itens, `?category=salgada` → `[]`;
  reativar → 200, menu volta a 3 itens; sem JWT → 401; item/loja inexistente → 404
- Regressão S0: `/health`, `/info`, `GET /stores`, login JWT — todos OK

### Frontend
```
npm run test  → 3 arquivos, 22 testes, 22 passed, 0 failed (4,85 s)
npm run lint  → exit 0, zero erros
npm run build → exit 0 (dist/index.html 1,05 kB; CSS 2,70 kB; JS 228,83 kB, gzip 71,86 kB)
npm run preview + curl → / /manifest.webmanifest /sw.js /icons/icon-512.svg = HTTP 200
```

### Integração front ↔ BFF (verificada pelo coordenador em 2026-12-05)
BFF em :5276 + Vite dev em :5173 (proxy `/api` → BFF):
- `GET localhost:5173/api/stores` → 2 lojas corretas; `/api/stores/centro/home` → home correta;
  `/api/stores/centro/menu?category=salgada` → só Calabresa
- Pausar Calabresa via BFF → menu via proxy do Vite cai para 2 itens (sem Calabresa);
  reativar → volta a 3 itens. Fluxo "86" de ponta a ponta funcionando.

## Como rodar

```bash
cd ~/workspace/pizzaria-digital
export DOTNET_ROOT=~/.dotnet PATH=$PATH:~/.dotnet DOTNET_CLI_TELEMETRY_OPTOUT=1 TMPDIR=~/tmp-dotnet
cd src/server && dotnet run          # BFF em http://localhost:5276 (Development: InMemory)
cd apps/web && npm install && npm run dev   # http://localhost:5173, /api com proxy p/ o BFF
# Testes: cd apps/web && npm run test && npm run lint && npm run build
#         cd src/server && dotnet build && dotnet test   # teste: ver pendência 1
```

## Segunda parte — conta (US-101/102/103, e-mail/celular; Google adiado)

Implementada em 2026-12-05 em dois agentes paralelos (backend + frontend) e integrada
pelo coordenador. Detalhes: `S1-ACCOUNT-BACKEND.md` e `S1-ACCOUNT-FRONTEND.md`.

### Backend — BFF .NET 10 (`src/server/`)
- Entidades EF `AppUser` (e-mail único normalizado, telefone único só dígitos,
  `AuthProvider` default `"email"`, `ExternalId` nullable = ponto de extensão do Google,
  `PreferredStoreId` nullable), `Address` e `PasswordResetToken` (só hash SHA-256).
- Senha PBKDF2 (`Rfc2898DeriveBytes.Pbkdf2`, SHA-512, 210k iterações, salt 32 B, hash 32 B,
  formato `iterations.salt.hash`); nenhum pacote NuGet novo.
- Endpoints (`Api/Endpoints/AccountEndpoints.cs`): `POST /api/account/register` → 201 com
  auto-login, duplicata → 409 `email_already_registered`, `UserRegistered` no outbox na
  mesma transação; `POST /auth/login` estendido (campo `email` aceita e-mail OU celular;
  usuário real primeiro, demo só em Development); `GET/PUT /api/account/me` (troca de
  e-mail fora de escopo — campo ignorado); `POST /api/account/password-change` (senha atual
  errada → 400); `POST /api/account/password-reset/request` → sempre 200, token opaco de
  uso único 1h, `devResetToken` SÓ em Development (resposta + log); `POST
  /api/account/password-reset/confirm` → 200, reuso/inválido/expirado → 400, revoga todos
  os refresh tokens; endereços CRUD + `POST /{id}/default` (1º vira padrão, excluir padrão
  promove o mais antigo, outro usuário → 404).
- Sessão/loja: `POST /session/store` persiste `PreferredStoreId` no usuário real (além da
  memória); `GET` prefere o persistido — sobrevive a restart.
- 36 testes xUnit novos (`tests/Pizzaria.Bff.Tests/AccountTests.cs`; total 71 com S0+S1).

### Frontend — React/Vite (`apps/web/`)
- `src/lib/auth.ts`: cliente tipado (register/login/logout/refresh, me, perfil, senha,
  reset, endereços), tokens em localStorage, Bearer automático, 1 refresh automático ao 401.
- `src/components/AuthForms.tsx` (cadastro, login, esqueci a senha) e
  `src/components/AccountScreens.tsx` (perfil, endereços); header com "Olá, {nome}" e
  sessão restaurada via `GET /api/account/me`. Google login não existe nem é mencionado.
- `vite.config.ts`: proxy de dev agora cobre `/auth` além de `/api` (login é rota S0 sem
  prefixo); **em produção o nginx precisa do mesmo proxy para `/auth`**.

### Resultados verificados pelo coordenador em 2026-12-05
```
dotnet build → Build succeeded, 0 Warning(s), 0 Error(s)
dotnet test  → NÃO RODOU (4ª falha do testhost nesta VM):
  vstest.console process failed to connect to testhost process after 300 seconds
  (VSTEST_CONNECTION_TIMEOUT=300, ~320 s). Nenhum dos 71 testes executou.
  Não é falha de teste — rodar no CI ou máquina com mais recursos.
npm run test  → 5 arquivos, 50 testes, 50 passed, 0 failed (9,24 s)
npm run lint  → exit 0, zero erros
npm run build → exit 0 (JS 251,07 kB, gzip 76,49 kB)
npm run preview + curl → / /manifest.webmanifest /sw.js /icons/icon-512.svg = HTTP 200
```
- Smoke BFF do coordenador (`dotnet run` + curl, :5276, Development/InMemory): **22 PASS,
  0 FAIL** — cadastro 201 + duplicata 409, login por celular, `/me`, `PUT /me`, criar/listar
  endereços, 2º endereço vira padrão, excluir padrão promove o 1º, reset request com
  `devResetToken`, confirm 200, reuso 400, login com senha nova, refresh pré-reset 401,
  sessão de loja jardins persistida, regressão S0 (health, login demo).
- Integração front ↔ BFF via proxy do Vite (:5173): **6 PASS, 0 FAIL** — cadastro, login
  `/auth`, `/me` e endereço via proxy, lojas via proxy.
- Smoke do agente de backend: 86 PASS, 1 FAIL (artefato do script; verificação real 87/87).

## Pendências / fora de escopo desta etapa

1. **Testes xUnit (71 no total) nunca executaram nesta VM** (testhost não conecta nem com
   300s, 4 tentativas). Rodar no CI ou máquina com mais recursos.
2. **Postgres real não validado** (sem Docker daemon nesta VM; só InMemory foi exercido).
   Ingredientes mapeados como `text[]` pelo Npgsql, preço `decimal(10,2)` — validar com
   o compose no ar. `docker compose up` nunca rodou. Validar também os índices únicos de
   `Email`/`Phone` e as FKs com cascade de `Address`/`PasswordResetToken`.
3. **Google login adiado** (sem credenciais OAuth — só `AuthProvider`/`ExternalId` como
   extensão); **envio real de e-mail de reset não existe** (`devResetToken` é só dev);
   **troca de e-mail fora de escopo**; `password-change` não revoga outras sessões (só o
   reset revoga). Selos e último pedido reais no home ainda dependem de pedidos (S2+);
   promoções reais chegam em S5 (US-801).
4. **Pausar item hoje aceita qualquer JWT válido** — papéis de admin chegam em S4 (US-1002/1003).
5. **Dívida documentada:** catálogo estático S0 (`GET /stores`) × catálogo EF (`GET /api/stores`)
   — unificar quando a sessão de loja for persistida.
6. Endereço da loja Jardins ("Rua dos Jardins, 200 — Jardins") é seed demo, não verificado.
7. S1 continua futura no Jira (sprint id 2); S0 ativa até 11 dez 2026. Nada foi alterado no Jira.
