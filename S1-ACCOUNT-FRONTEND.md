# Sprint S1 — Conta (US-101/102/103) — Frontend — Relatório

Projeto: Pizzaria Digital · Jira PIZ, sprint id 2 (continua futura; S0 ativa até 11 dez 2026).
Data deste relatório: 2026-12-05.
Repositório: `~/workspace/pizzaria-digital/` (git, **sem commit** — o coordenador fará o commit final).
Nada foi alterado no Jira nem em `S1-STATUS.md`.

## Status por história

| História | Pontos | Status | Evidência |
|---|---|---|---|
| US-101 / PIZ-21 — Cadastro e login (e-mail ou celular; Google adiado) | 5 | ✅ Pronta e verificada (mocks) | `src/lib/auth.ts` (register/login/logout/refresh), `AuthForms.tsx` (Login/Register), header com saudação; 50 testes passando (ver abaixo). Integração real pendente — backend de conta ainda não estava no ar (ver "Divergências"). |
| US-102 / PIZ-22 — Recuperação de senha e perfil | 5 | ✅ Pronta e verificada (mocks) | `ForgotPasswordForm` (pedido → confirmação com token; `devResetToken` exibido só como "código de demonstração"), `ProfileScreen` (ver/editar nome e celular, trocar senha, sair); refresh automático com 1 tentativa. |
| US-103 / PIZ-23 — Endereços | 3 | ✅ Pronta e verificada (mocks) | `AddressesScreen` (listar com selo "Padrão", criar/editar/excluir com confirmação em dois passos, definir padrão, "Usar minha localização" com fallback amigável). |

## O que foi construído (só frontend; `src/server/` não tocado)

- `apps/web/src/lib/auth.ts` — cliente tipado seguindo o padrão de `api.ts` (`ApiError`, `fetch` injetável para testes):
  `register`, `login`, `logout`, `refresh` (interno), `fetchMe`, `updateProfile`,
  `changePassword`, `requestPasswordReset`, `confirmPasswordReset`,
  `list/create/update/delete/setDefaultAddress`. Tokens em `localStorage`
  (`pizzaria-digital:auth:access-token` / `...:refresh-token`); `Authorization: Bearer`
  automático nas rotas com `auth=true`; ao receber 401, **uma** tentativa de refresh
  (`POST /auth/refresh`) e repetição da chamada; se o refresh falhar, tokens limpos e
  erro 401 "Sua sessão expirou. Faça login novamente.". Mensagens de erro em PT-BR:
  usa `message`/`error` do corpo quando presente, senão o padrão por status
  (400 dados inválidos, 401 credenciais inválidas, 409 e-mail já cadastrado).
  Validação no cliente antes da rede: nome ≥ 2, e-mail válido, senha ≥ 8.
- `apps/web/src/components/AuthForms.tsx` — `LoginForm` (e-mail **ou** celular + senha),
  `RegisterForm` (nome, e-mail, celular opcional, senha + confirmação),
  `ForgotPasswordForm` (pedir e-mail → confirmar com token + nova senha).
  Google login **não existe** aqui: nenhum botão, link ou texto o oferece.
- `apps/web/src/components/AccountScreens.tsx` — `ProfileScreen` (dados, edição de
  nome/celular, troca de senha, sair, atalho para endereços) e `AddressesScreen`
  (lista, formulário criar/editar com latitude/longitude, geolocalização via
  `navigator.geolocation` com mensagem amigável quando negada/indisponível).
- `apps/web/src/App.tsx` — header com "Entrar"/"Criar conta" (sem login) ou
  "Olá, {primeiro nome}" + "Minha conta" / "Meus endereços" / "Sair" (logado);
  sessão restaurada ao abrir o app via `GET /api/account/me` (com refresh se expirado);
  telas de conta substituem o conteúdo da home sem quebrar loja/catálogo — sem login,
  o fluxo de loja/catálogo funciona exatamente como antes (testes antigos intactos).
- `apps/web/vite.config.ts` — proxy de dev: além de `/api`, agora também `/auth` →
  `http://localhost:5276` (o login usa a rota S0 sem prefixo `/api`; sem isso o
  login não funcionaria em dev). Em produção o nginx precisará do mesmo proxy
  para `/auth`.
- `apps/web/src/App.css` — estilos das telas de conta (formulários, botões, mensagens
  de erro/sucesso, selo "Padrão", cartões de endereço).

## Resultados verificados (2026-12-05)

```
cd apps/web
npm run test  → 5 arquivos, 50 testes, 50 passed, 0 failed (8,53 s)
                (antes: 3 arquivos, 22 testes; novos: auth.test.ts 16 testes,
                 Account.test.tsx 12 testes de fluxo no App)
npm run lint  → exit 0, zero erros
npm run build → exit 0 (tsc + Vite; dist/index.html 1,05 kB; CSS 4,73 kB;
                JS 251,07 kB, gzip 76,49 kB)
npm run preview + curl → / /manifest.webmanifest /sw.js /icons/icon-512.svg = HTTP 200
```

### Integração front ↔ BFF (parcial)
- BFF no ar em `:5276` é a **build antiga** (sem endpoints de conta): `POST /api/account/register`
  → **404** (verificado por curl direto e via proxy do Vite, 2026-12-05 ~13:52).
- Proxy `/auth` validado de ponta a ponta com a rota S0 existente: `POST localhost:5173/auth/login`
  (`admin@pizzaria.local` / `Admin@123`) → **200** com JWT + refresh reais do BFF.
- App servida pelo Vite dev em `:5173` → **200**.
- Cadastro/login/perfil/endereços reais contra o BFF **não puderam ser testados ainda**:
  os arquivos do backend de conta (`AccountEndpoints.cs`, `Account/`, `AccountTests.cs`)
  apareceram no git durante este trabalho (agente de backend em paralelo), mas o
  processo do BFF em execução ainda não os serve. **O coordenador deve reiniciar o
  BFF e rodar a integração final** (cadastro real → login → /me → endereços via
  proxy do Vite).

## Divergências de contrato encontradas

Nenhuma divergência **confirmada** — os endpoints de conta não estavam no ar para
comparar. O front foi programado **exatamente** contra o contrato da tarefa
(inclusive `devResetToken` e as rotas `/auth/*` sem prefixo `/api`). Pontos de
atenção para a integração final:
1. `POST /auth/login` — o contrato diz que o campo `email` aceita e-mail **ou**
   celular; o front envia o valor digitado como `email`, sem distinguir.
2. `POST /api/account/password-reset/request` — o front mostra `devResetToken`
   **somente** quando a resposta o inclui, rotulado "Código de demonstração".
3. `DELETE /api/account/addresses/{id}` → 204 sem corpo: o cliente trata 204 sem
   tentar ler JSON (se o backend devolver corpo em 204, nada quebra; se devolver
   200 com JSON, o cliente também aceita — o `request` só evita o parse em 204).
4. `PUT /api/account/me` — o front envia `{name?, phone?}`; se o backend exigir
   outros campos, a integração vai acusar.
5. O login demo S0 (`admin@pizzaria.local`) continua funcionando; o front não
   depende dele — qualquer conta criada por `/api/account/register` usa o mesmo
   `/auth/login`.

## Pendências / fora de escopo

1. **Integração real front ↔ BFF de conta** (ver acima): reiniciar o BFF com os
   endpoints de conta e testar cadastro/login/perfil/endereços pelo proxy do Vite.
2. **Testes xUnit do backend** e **Postgres real** seguem pendentes (herdados da S0/S1).
3. **Google login**: não implementado, por decisão (sem credenciais OAuth) — nenhum
   botão funcional; nada a fazer aqui.
4. Em produção, o proxy do nginx precisa cobrir `/auth` além de `/api` (mesma
   mudança feita aqui no `vite.config.ts` para dev).
5. Selos de fidelidade e último pedido reais dependem de US-101 no backend
   (`GET /api/stores/{id}/home` hoje devolve 0/10 e null sem conta logada).

## Como rodar

```bash
cd ~/workspace/pizzaria-digital/apps/web
npm install && npm run dev   # http://localhost:5173, /api e /auth com proxy p/ o BFF :5276
npm run test && npm run lint && npm run build
```
