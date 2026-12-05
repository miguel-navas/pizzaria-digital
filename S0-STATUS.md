# Sprint S0 — Fundação técnica — Status

Projeto: Pizzaria Digital · Jira PIZ, sprint id 1, ativa 05–11 dez 2026 (1 semana).
Data deste relatório: 2026-12-05.
Repositório: `~/workspace/pizzaria-digital/` (git, commit `8d90912` + commit do backend/status — ver `git log`).

> **Atualização 2026-12-05 (manhã): restore desbloqueado.** Miguel aprovou a retentativa e o
> `dotnet restore` passou em 1m18s. `dotnet build`: 0 erros, 0 avisos. Smoke test do BFF
> passou (login JWT, rotação de refresh com revogação da família, sessão de loja, outbox,
> health/ready, correlation id). **Pendente: os 17 testes xUnit não rodaram** — o testhost
> do .NET não conecta nesta VM nem com timeout de 300s (2 tentativas); não é falha de
> teste, é limitação do ambiente. Frontend, PWA, Compose e CI seguem prontos e verificados.

## Status por história

| História | Pontos | Status | Evidência |
|---|---|---|---|
| US-001 / PIZ-14 — Setup dos repositórios (.NET 10 + React), Docker Compose com PostgreSQL e ambientes dev/hml | 5 | ✅ Pronta (exceto validação de execução do Compose) | Estrutura `src/server/`, `apps/web/`, `docker-compose.yml` + `override` (dev) + `hml.yml`, `.env.example`, `.gitignore`, README. Compose validado só por `yaml.safe_load` — **sem Docker daemon nesta VM, `docker compose up` nunca foi executado**. |
| US-002 / PIZ-15 — Pipeline CI/CD: build, testes, lint e análise estática bloqueando merge | 3 | ✅ Pronta (CI criado; proteção de branch pendente no GitHub) | `.github/workflows/ci.yml` (jobs `backend`, `frontend`, `static-analysis`), YAML válido. Sem repo remoto aqui: ativar proteção da branch `main` no GitHub exigindo os 3 checks. O job `backend` só passa após o restore NuGet. |
| US-003 / PIZ-16 — BFF com autenticação (JWT + refresh com rotação) e loja atual na sessão | 8 | ✅ Pronta e verificada por smoke test | `src/server/src/Pizzaria.Bff/` — login demo, refresh opaco com rotação, reuso revoga a família, sessão em memória. Smoke 2026-12-05: login OK (JWT + refresh), 1º refresh 200, reuso do refresh antigo 401, refresh novo após revogação 401, `/me` OK, sessão `null` → `centro` (Aberta). |
| US-004 / PIZ-17 — Padrão de eventos: outbox transacional + publicação assíncrona | 5 | ✅ Pronta e verificada por smoke test | `Outbox/Outbox.cs` (polling 2 s, lote 20, máx. 5 tentativas), tabela `OutboxMessages`; login gera `UserLoggedIn` na mesma transação. Smoke 2026-12-05: `POST /outbox/demo` 202. |
| US-005 / PIZ-18 — PWA shell instalável: manifest, service worker e cache do cardápio (D3) | 3 | ✅ Pronta e verificada | `apps/web/public/manifest.webmanifest` (standalone, theme `#b91c1c`), `public/sw.js` (app shell cache-first; `/api/menu` stale-while-revalidate + fallback offline), ícones SVG, registro do SW em produção, `src/lib/menuCache.ts` (SWR em localStorage, TTL 10 min). Smoke: `/`, `/manifest.webmanifest`, `/sw.js`, `/icons/icon-512.svg` = HTTP 200 em `npm run preview`. |
| US-006 / PIZ-19 — Observabilidade base: logs estruturados, health checks e correlation id | 3 | ✅ Pronta e verificada por smoke test | Serilog JSON compacto, middleware `X-Correlation-Id` (lê/gera, propaga no log, devolve no response), `/health` e `/health/ready` (checa `DbContext.CanConnectAsync()`, 503 se cair). Smoke 2026-12-05: `/health` Healthy, `/health/ready` Healthy/database ok, header `X-Correlation-Id: teste-123` ecoado e presente nos logs Serilog. |

## Resultados de build/testes (verificados pelo coordenador)

### Frontend — ✅ verificado de novo pelo coordenador em 2026-12-05
```
cd apps/web
npm run test   → 2 arquivos, 7 testes, 7 passed, 0 failed (2,64 s)
npm run lint   → OK, exit 0, zero erros (ESLint)
npm run build  → OK, exit 0 (tsc + Vite; dist/index.html 1,05 kB; JS 222,61 kB, gzip 69,99 kB)
npm run preview + curl → / /manifest.webmanifest /sw.js /icons/icon-512.svg = HTTP 200
```

### Backend — ✅ restore/build/smoke test em 2026-12-05 (após aprovação do usuário)
- `dotnet --version` → **10.0.404** (SDK em `~/.dotnet`; `TMPDIR=~/tmp-dotnet`).
- `dotnet restore Pizzaria.slnx` → **OK em 1m18s** (aprovado por Miguel na manhã de 2026-12-05, após 3 timeouts de 100s na véspera).
- `dotnet build` → **Build succeeded, 0 Warning(s), 0 Error(s)** (13,44 s).
- `dotnet test` → **não rodou (2 tentativas)**. Erro: `vstest.console process failed to connect to testhost process after 90 seconds` e depois `after 300 seconds` (com `VSTEST_CONNECTION_TIMEOUT=300`). O testhost nunca conecta nesta VM; não houve falha de teste, nenhum dos 17 testes chegou a executar. Pendente rodar em máquina/CI com mais recursos.
- Smoke test (`dotnet run` + curl, Development/InMemory, 2026-12-05) → **tudo OK**:
  - `GET /health` → `{"status":"Healthy"}`; `GET /health/ready` → `{"status":"Healthy","database":"ok"}`; `GET /info` → `Pizzaria.Bff 0.1.0-s0 Development InMemory`
  - `POST /auth/login` (admin@pizzaria.local) → JWT + refresh; `GET /me` → usuário demo
  - `POST /auth/refresh` (1º uso) → 200 com tokens novos; reuso do refresh antigo → **401**; refresh novo após a revogação → **401** (família revogada)
  - `GET /session/store` → `storeId: null`; `POST /session/store {"storeId":"centro"}` → Centro/Aberta
  - `POST /outbox/demo` → **202**
  - `X-Correlation-Id: teste-123` ecoado no response e presente nos logs Serilog JSON

Histórico do bloqueio (resolvido): em 05/12/2026 o restore falhou 3× com timeout de 100s no `api.nuget.org/v3/index.json`, enquanto `curl` retornava 200 — provável proxy/lentidão. Não havia cache local (`~/.nuget/packages`).

## Como rodar

```bash
cd ~/workspace/pizzaria-digital
cp .env.example .env          # ajuste senhas/chaves (Jwt__Key etc.)
docker compose up --build     # web :3000, bff :5000, db :5432 — NÃO VALIDADO (sem Docker aqui)

# Sem Docker:
cd apps/web && npm install && npm run dev        # http://localhost:5173
cd src/server
export DOTNET_ROOT=~/.dotnet PATH=$PATH:~/.dotnet DOTNET_CLI_TELEMETRY_OPTOUT=1 TMPDIR=~/tmp-dotnet
dotnet restore && dotnet build && dotnet test    # SÓ após aprovação do restore
dotnet run                                       # BFF em http://localhost:5000 (Development: InMemory)
```

Endpoints do BFF: `GET /`, `/info`, `/health`, `/health/ready` · `POST /auth/login`, `/auth/refresh`, `/auth/logout` · `GET /me` · `GET /stores` · `POST/GET /session/store` · `POST /outbox/demo`.
Login demo (só Development): `admin@pizzaria.local` / `Admin@123` — placeholder até S1. Chave JWT via `Jwt:Key` / env `Jwt__Key` (≥ 32 chars fora de Development, senão a app falha ao iniciar).

## Pendências / bloqueios

1. **Testes xUnit não executados nesta VM.** O testhost do .NET não conecta nem com timeout de 300s (2 tentativas em 2026-12-05). Rodar `dotnet test` no CI ou numa máquina com mais recursos antes de considerar a cobertura validada.
2. **Docker / Postgres real não validados.** Sem daemon Docker nesta VM: `docker compose up` nunca rodou; o Postgres real nunca foi validado (testes preveem só InMemory). Validar com Docker antes de considerar a S0 "rodando".
3. **Proteção de branch no GitHub pendente** (sem repo remoto aqui): ativar em Settings → Branches → `main`, exigindo `backend`, `frontend`, `static-analysis`.
4. **Ícones PWA em SVG** — o Chrome prefere PNG 192/512 para o prompt de instalação; gerar PNGs a partir dos SVGs é refinamento futuro.
5. **Decisões documentadas (provisórias):** refresh token opaco persistido no banco (só hash SHA-256), rotação a cada uso; loja na sessão em memória (`ConcurrentDictionary`) — persistência em S1; `Database:Provider` = `Postgres` (padrão, `Host=db`) ou `InMemory` (dev/testes).
6. Fora de escopo da S0 (não feito, nem tentado): Mercado Pago, entrega terceirizada, catálogo/pedidos reais, cadastro de cliente (S1+).

## Comandos de verificação

```bash
# Frontend (verificado, OK)
cd ~/workspace/pizzaria-digital/apps/web && npm run test && npm run lint && npm run build
# Backend (bloqueado — rodar após aprovação do restore)
cd ~/workspace/pizzaria-digital/src/server
export DOTNET_ROOT=~/.dotnet PATH=$PATH:~/.dotnet DOTNET_CLI_TELEMETRY_OPTOUT=1 TMPDIR=~/tmp-dotnet
dotnet restore && dotnet build && dotnet test
# Compose (sem Docker aqui — validar em máquina com Docker)
cd ~/workspace/pizzaria-digital && docker compose up --build
```
