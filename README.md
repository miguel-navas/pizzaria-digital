# Pizzaria Digital

Plataforma de pedidos online para pizzaria: pagamento, acompanhamento de
entrega ou retirada no balcão, 3 tamanhos de pizza, sabores salgados, doces
e vegetarianos, meio a meio, borda recheada, pizzas promocionais, fidelidade
(10 pizzas, a próxima é grátis) e refrigerantes.

## Arquitetura

```
React 19 + PWA (apps/web)
        │  HTTPS / /api/*
        ▼
BFF .NET 10 (src/server) ── DDD modular ── PostgreSQL 16
        │
        ├── Mercado Pago (D4)
        └── Entrega terceirizada (D5)
```

- **Web (PWA):** React + TypeScript + Vite, instalável, com cache offline
  do cardápio (service worker + cache local).
- **BFF:** .NET 10, monólito modular em DDD, expõe a API para o app e
  orquestra pagamentos e entrega.
- **Banco:** PostgreSQL 16.
- **Multi-loja (D6)** e **VR/VA (D7)** fazem parte do escopo do PRD v1.2.

## Pré-requisitos

| Ferramenta | Versão usada na S0 |
| ---------- | ------------------ |
| Node.js    | 24.x               |
| npm        | 10.x               |
| .NET SDK   | 10.0.x             |
| Docker + Docker Compose | para subir a stack completa |

> **Limitação desta VM (S0):** não há Docker daemon nem `dotnet` no PATH
> padrão (o SDK 10.0.404 está em `~/.dotnet/dotnet`). O `docker-compose.yml`
> existe e foi revisado/validadado sintaticamente, mas **não foi executado**
> aqui — `docker compose up` precisa ser validado num ambiente com Docker.
> Da mesma forma, não há Postgres real rodando nesta VM.

## Como rodar

### Opção A — Docker Compose (recomendado)

```bash
cp .env.example .env   # ajuste senhas/chaves
docker compose up --build
```

- Web (PWA): http://localhost:3000
- BFF: http://localhost:5000
- PostgreSQL: localhost:5432

Em dev, o `docker-compose.override.yml` é aplicado automaticamente e o web
roda o Vite dev server com hot reload (porta 3000 → 5173 no container).

**Homologação:**

```bash
docker compose -f docker-compose.yml -f docker-compose.hml.yml up --build
```

### Opção B — Rodar cada parte localmente

```bash
# Banco: suba só o db
docker compose up db

# BFF (a partir da raiz do repo)
cd src/server
~/.dotnet/dotnet run --project src/Pizzaria.Bff   # ou `dotnet run` se estiver no PATH

# Web
cd apps/web
npm install
npm run dev        # http://localhost:5173
```

## Variáveis de ambiente

Copie `.env.example` para `.env`. Principais:

| Variável | Descrição | Padrão (dev) |
| -------- | --------- | ------------ |
| `POSTGRES_USER` / `POSTGRES_PASSWORD` / `POSTGRES_DB` | Credenciais do Postgres | `pizzaria` / `pizzaria_dev` / `pizzaria` |
| `POSTGRES_PORT` | Porta do Postgres no host | `5432` |
| `BFF_PORT` | Porta do BFF no host | `5000` |
| `WEB_PORT` | Porta do web no host | `3000` |
| `JWT_KEY` | Chave de assinatura JWT (≥ 32 caracteres em hml/prod) | chave insegura só para dev |
| `ASPNETCORE_ENVIRONMENT` | `Development` / `Staging` | `Development` |

Nunca commite `.env` nem segredos — só o `.env.example`.

## Testes

```bash
# Frontend (Vitest + Testing Library)
cd apps/web
npm run test        # 7 testes: home, seletor de loja, cache/offline do cardápio
npm run lint        # ESLint
npm run build       # tsc + build de produção

# Backend (xUnit)
cd src/server
dotnet test
```

## CI/CD (US-002)

`.github/workflows/ci.yml` roda em push/PR para `main`:

- **backend:** `dotnet build` + `dotnet test` (.NET 10).
- **frontend:** `npm ci`, lint, testes e build (Node 24).
- **static-analysis:** `dotnet format --verify-no-changes` + ESLint.

**Para bloquear o merge de fato**, ative a proteção de branch no GitHub
(Settings → Branches → `main` → Require status checks) exigindo os checks
`backend`, `frontend` e `static-analysis`. Não há repositório remoto
configurado nesta VM — a proteção precisa ser ativada quando o repo for
publicado.

## PWA — como testar a instalação

1. `cd apps/web && npm run build && npm run preview` (ou suba o container `web`).
2. Abra a URL no Chrome/Edge.
3. DevTools → Application → Manifest: confira nome, ícones e `start_url`.
4. DevTools → Application → Service Workers: o SW deve estar ativo.
5. Em Network, marque "Offline" e recarregue: a home e o cardápio demo
   continuam disponíveis (cache-first do app shell; stale-while-revalidate
   em `/api/menu`).
6. O ícone de instalação aparece na barra de endereço (ou menu ⋮ →
   "Instalar Pizzaria Digital").

Detalhes em `apps/web/README.md`.

## Estrutura de pastas

```
.
├── apps/web/                 # PWA React (Vite + TS)
│   ├── public/
│   │   ├── manifest.webmanifest
│   │   ├── sw.js             # service worker (cache do shell + /api/menu)
│   │   └── icons/            # ícones SVG do PWA
│   └── src/
│       ├── data/menu.ts      # lojas e cardápio demo (S0; API chega na S1)
│       ├── lib/menuCache.ts  # cache SWR do cardápio (localStorage)
│       └── test/             # testes Vitest
├── src/server/               # BFF .NET 10 (workstream de backend)
├── .github/workflows/ci.yml  # CI: build, testes, lint, análise estática
├── docker-compose.yml        # db + bff + web
├── docker-compose.override.yml  # dev: hot reload do web
├── docker-compose.hml.yml    # homologação
├── .env.example
└── README.md
```

## Status da Sprint S0

| História | Escopo (frontend/infra) | Status |
| -------- | ----------------------- | ------ |
| US-001 / PIZ-14 | Repos, Compose, ambientes dev/hml | ✅ feito (esta entrega) |
| US-002 / PIZ-15 | Pipeline CI/CD bloqueando merge | ✅ workflow criado; proteção de branch pendente (GitHub) |
| US-005 / PIZ-18 | PWA shell instalável + cache do cardápio | ✅ feito (esta entrega) |
| US-006 | Observabilidade | Backend (outro workstream) |

## Limitações conhecidas

1. **Sem Docker nesta VM:** `docker compose up` não foi executado; o Compose
   foi validado apenas por revisão manual + `yaml.safe_load`. Validar com
   Docker antes de considerar a S0 "rodando".
2. **Sem Postgres real validado:** não foi possível testar a conexão do BFF
   com o banco aqui.
3. **Dockerfile do BFF:** o serviço `bff` do Compose aponta para
   `src/server/Dockerfile`, que é responsabilidade do workstream de backend
   (outro agente). Até ele existir, `docker compose up` falha no build do
   `bff` — o `db` e o `web` sobem normalmente.
4. **Ícones PWA em SVG:** o manifest usa ícones SVG gerados na S0. O prompt
   de instalação do Chrome prefere PNG 192/512 — gerar os PNGs a partir dos
   SVGs é um refinamento previsto (não bloqueia o registro do SW nem o
   funcionamento offline).
5. **Cardápio demo:** a home usa dados de demonstração (`src/data/menu.ts`).
   O cardápio real vem da API `/api/menu` na S1; o cache (SW + localStorage)
   já está pronto para ela.
