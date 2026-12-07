# Pizzaria Digital

Plataforma de pedidos online para pizzaria: pagamento, acompanhamento de
entrega ou retirada no balcão, 3 tamanhos de pizza, sabores salgados, doces
e vegetarianos, meio a meio, borda recheada, pizzas promocionais, fidelidade
(10 pizzas, a próxima é grátis) e refrigerantes.

Repositório: https://github.com/miguel-navas/pizzaria-digital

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

## Status — S0 a S5 prontas em código (38 histórias, 195 pts)

| Sprint | Escopo | Histórias | Pontos | Status |
| ------ | ------ | --------- | ------ | ------ |
| S0 | Fundação técnica (repos, Compose, CI, BFF JWT + refresh, outbox, PWA, observabilidade) | 6 | 27 | ✅ pronta |
| S1 | Loja e catálogo, conta (e-mail/celular), endereços | 7 | 31 | ✅ pronta |
| S2 | Montador de pizza e carrinho (meio a meio pelo maior preço, borda recheada) | 5 | 24 | ✅ pronta |
| S3 | Pagamento e checkout (Pix, cartão, VR/VA, webhook) | 5 | 29 | ✅ pronta |
| S4 | Entrega, KDS e admin (cancelamento com reembolso, zonas, parceiro, retirada com código) | 7 | 40 | ✅ pronta |
| S5 | Rastreio em tempo real, promoções, cupons e fidelidade | 8 | 44 | ✅ pronta |
| S6 | Resgate da cortesia (US-903), LGPD, antifraude, horários e relatórios | 5 | 29 | ⏳ próxima |

Detalhes de cada sprint em `S0-STATUS.md` … `S5-STATUS.md`. No Jira
(PIZ), a S0 é a sprint ativa (05–11 dez 2026); S1–S5 estão prontas em
código e seguem como sprints futuras até a decisão de abertura.

## CI

`.github/workflows/ci.yml` roda em push/PR para `main`:

- **Backend (.NET 10):** `dotnet build` + `dotnet test` — 163 testes xUnit.
- **Frontend (React/Vite):** `npm ci`, lint, 204 testes Vitest e build.
- **Análise estática:** `dotnet format --verify-no-changes` + ESLint.

CI verde. A branch `main` tem proteção ativa exigindo os três checks
antes do merge.

## Pré-requisitos

| Ferramenta | Versão usada |
| ---------- | ------------ |
| Node.js    | 24.x         |
| npm        | 10.x         |
| .NET SDK   | 10.0.x       |
| Docker + Docker Compose | para subir a stack completa |

> **Limitação desta VM:** não há Docker daemon nem `dotnet` no PATH
> padrão (o SDK 10.0.404 está em `~/.dotnet/dotnet`). O `docker-compose.yml`
> existe e foi revisado, mas **não foi executado** aqui — `docker compose up`
> precisa ser validado num ambiente com Docker. Da mesma forma, não há
> Postgres real rodando nesta VM, e os testes xUnit não executam nela
> (o testhost não conecta) — eles rodam no CI.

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

Em Development o BFF usa banco em memória e escuta em http://localhost:5276;
o Vite faz proxy de `/api` e `/auth` para ele.

Login demo (só em Development): `admin@pizzaria.local` / `Admin@123`.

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
npm run test        # 204 testes
npm run lint        # ESLint
npm run build       # tsc + build de produção

# Backend (xUnit — roda no CI; não executa nesta VM)
cd src/server
dotnet test         # 163 testes
```

Smoke tests por sprint em `src/server/smoke_s*.py` (rodam contra o BFF
em memória).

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
│       ├── data/menu.ts      # lojas e cardápio demo
│       ├── lib/              # cache, tracking (SignalR), fidelidade, etc.
│       └── test/             # testes Vitest
├── src/server/               # BFF .NET 10
│   ├── src/Pizzaria.Bff/     # API, hubs SignalR, checkout, promoções, fidelidade
│   ├── tests/                # testes xUnit
│   └── smoke_s*.py           # smoke tests por sprint
├── .github/workflows/ci.yml  # CI: build, testes, lint, análise estática
├── docker-compose.yml        # db + bff + web
├── docker-compose.override.yml  # dev: hot reload do web
├── docker-compose.hml.yml    # homologação
├── S0-STATUS.md … S5-STATUS.md  # relatórios de cada sprint
├── .env.example
└── README.md
```

## Decisões do PRD v1.2 (D1–D7)

- **D1:** pizza meio a meio cobrada pelo maior preço.
- **D2:** cortesia da fidelidade = pizza grande, sabor promocional, borda
  de requeijão, entrega paga; 1 selo por pedido concluído, a cada 10 selos.
- **D3:** PWA no MVP. **D4:** Mercado Pago. **D5:** entrega terceirizada.
- **D6:** multi-loja. **D7:** aceita VR/VA.

## Limitações conhecidas

1. **Sem Docker nesta VM:** `docker compose up` não foi executado; o Compose
   foi validado apenas por revisão. Validar com Docker antes de considerar
   a stack "rodando".
2. **Sem Postgres real validado:** a validação do backend usa banco em
   memória.
3. **Testes xUnit não executam nesta VM** (testhost não conecta); rodam no CI.
4. **Mercado Pago, parceiro de entrega, push, e-mail e WhatsApp são
   fakes/dev** nesta fase — não há credenciais reais e nada é enviado de
   verdade. Validação ao vivo pendente.
5. **Preços, frete (R$ 5 / R$ 8), pedido mínimo (R$ 25) e ETAs são
   provisórios** — confirmar com a operação.
6. **Login com Google adiado** — sem credenciais OAuth; conta só por
   e-mail/celular. Reset de senha com token dev (sem e-mail real).
7. **Resgate da cortesia ainda não existe** — é a S6 (US-903).
