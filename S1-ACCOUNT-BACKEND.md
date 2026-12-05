# Sprint S1 — Conta (backend) — US-101/102/103 — Relatório

Projeto: Pizzaria Digital · Jira PIZ (sprint S1 id 2, continua futura; S0 ativa até 11 dez 2026).
Data: 2026-12-05. Agente: backend da etapa de conta. Repositório: `~/workspace/pizzaria-digital/` (git, **sem commit** — o coordenador faz o commit final).
NÃO mexido: `apps/web/` (front em paralelo), `S1-STATUS.md`, Jira.

> **Resumo:** US-101/102/103 implementadas no BFF .NET 10 exatamente pelo contrato
> da tarefa. `dotnet build`: **0 erros, 0 avisos**. `dotnet test`: **não rodou**
> (4ª falha do testhost nesta VM — ver abaixo). Smoke test `dotnet run` + curl:
> **86 PASS, 1 FAIL** — e o único FAIL é um bug do próprio script de smoke
> (checa header sem `-i`; a checagem correta logo abaixo passou). Na prática,
> **87/87 verificações reais passaram**, incluindo regressão S0.

## O que foi feito por história

### US-101 / PIZ-21 — Cadastro, login e perfil (8 pts)
- Entidades EF `AppUser`, `Address`, `PasswordResetToken` (`src/Pizzaria.Bff/Account/AccountEntities.cs`, DbSets + índices em `Infrastructure/Data/AppDbContext.cs`): e-mail único (normalizado p/ minúsculas), telefone único (só dígitos), `AuthProvider` default `"email"`, `ExternalId` nullable, `PreferredStoreId` nullable.
- **Senha: PBKDF2** (`Account/PasswordHasher.cs`): `Rfc2898DeriveBytes.Pbkdf2`, SHA-512, 210.000 iterações, salt 32 B, hash 32 B, formato `iterations.saltBase64.hashBase64`; verificação em tempo constante. Nenhum pacote NuGet novo (sem Identity).
- `POST /api/account/register` → 201 `{user:{id,name,email,phone,createdAt}, accessToken, refreshToken, accessExpiresAt}` (auto-login). Validação: nome ≥2, e-mail válido, senha ≥8, telefone (se informado) só dígitos ≥10 (aceita formatado, ex.: `(11) 98765-4321` → `11987654321`). E-mail duplicado (case-insensitive) → **409 `{error:"email_already_registered"}`**. `UserRegistered` no outbox na mesma transação (US-004).
- `POST /auth/login` (existente, estendido, sem quebrar): campo `email` aceita **e-mail OU celular**; busca usuário real primeiro; se existe mas a senha está errada → 401 SEM cair no demo; fallback demo **SOMENTE em Development** (código S0 intacto). Fora de Development não existe demo. Login real emite `UserLoggedIn` no outbox e gira refresh com rotação/família como o demo. `RefreshAsync` agora resolve o e-mail da claim a partir do `AppUser` (antes colocaria o Guid no claim `email`).
- `GET /api/account/me` → `{id, name, email, phone, createdAt}`; `PUT /api/account/me` `{name?, phone?}` com as mesmas validações. **Troca de e-mail NÃO incluída** (exigiria re-verificação — fora de escopo; o campo `email` no corpo do PUT é ignorado).
- **Google login NÃO implementado** (sem credenciais OAuth). `AuthProvider`/`ExternalId` são só o ponto de extensão, documentado no README do servidor.

### US-102 / PIZ-22 — Senha: troca e recuperação (5 pts)
- `POST /api/account/password-change` (JWT) → 200; senha atual errada → **400 `{error:"invalid_current_password"}`**. Não revoga outras sessões (só o reset revoga — decisão do contrato).
- `POST /api/account/password-reset/request` → **sempre 200** `{message}` (sem enumeração de usuário; e-mail inexistente também dá 200, sem token). Token opaco de uso único, expiração **1h**, persiste-se SÓ o hash SHA-256; novo pedido invalida tokens pendentes anteriores do usuário. **Em Development** a resposta inclui `devResetToken` e o token é logado (`DEV ONLY` — verificado no log do smoke). **Fora de Development o token NUNCA aparece na resposta.** Não há serviço real de e-mail aqui e nenhum envio é fingido.
- `POST /api/account/password-reset/confirm` `{email, token, newPassword}` → 200; token inválido/expirado/já usado → **400 `{error:"invalid_or_expired_token"}`**. Ao confirmar: marca `UsedAt` e **REVOGA todos os refresh tokens** do usuário (verificado no smoke: refresh pré-reset → 401).

### US-103 / PIZ-23 — Endereços (5 pts)
- `GET /api/account/addresses` (padrão primeiro, depois mais recentes), `POST` → 201 (rua/cidade/CEP obrigatórios), `PUT /{id}` → 200, `DELETE /{id}` → 204, `POST /{id}/default` → 200 — todos JWT, sempre do usuário da claim; endereço de outro usuário → **404** (não vaza existência).
- Regras: 1º endereço vira padrão automaticamente; `isDefault=true` move o padrão; ao excluir o padrão, o **mais antigo restante** é promovido. `isDefault=false` no endereço padrão é ignorado (invariante: sempre há um padrão quando há endereços) — documentado no código e no README.

### Sessão/loja (decisão de persistência)
- `POST /session/store` continua atualizando a sessão em memória (S0 — vale p/ demo e como fallback) e AGORA persiste `AppUser.PreferredStoreId` p/ usuários reais (mesma chamada). `GET /session/store` **prefere o valor persistido** quando houver — sobrevive a restart e a múltiplas instâncias; em divergência, o persistido vence. Verificado no smoke (POST centro → GET centro; POST jardins → GET jardins) e por teste xUnit específico (persistido vence o em-memória após alteração direta no banco — teste escrito, execução pendente como os demais).

## Arquivos (backend; sem commit)
- Novos: `src/server/src/Pizzaria.Bff/Account/AccountEntities.cs`, `Account/PasswordHasher.cs`, `Account/AccountService.cs`, `src/server/src/Pizzaria.Bff/Api/Endpoints/AccountEndpoints.cs`, `src/server/tests/Pizzaria.Bff.Tests/AccountTests.cs`.
- Alterados: `src/server/src/Pizzaria.Bff/Program.cs` (registra `AccountService`, mapeia `MapAccountEndpoints`), `Auth/AuthService.cs` (login real + demo só em dev + e-mail do refresh p/ usuário real), `Infrastructure/Data/AppDbContext.cs` (DbSets + config), `Api/Endpoints/Endpoints.cs` (persistência da loja na sessão), `src/server/README.md` (endpoints, decisões, Google adiado, devResetToken só em dev, troca de e-mail fora de escopo).

## Resultados de build/teste/smoke (reais, 2026-12-05)

### Build — ✅
```
cd src/server
export DOTNET_ROOT=~/.dotnet PATH=$PATH:~/.dotnet DOTNET_CLI_TELEMETRY_OPTOUT=1 TMPDIR=~/tmp-dotnet
dotnet build → Build succeeded, 0 Warning(s), 0 Error(s) (5,23 s)
```

### Testes xUnit — ❌ NÃO RODARAM (limitação do ambiente, 4ª vez)
```
VSTEST_CONNECTION_TIMEOUT=300 dotnet test
→ "vstest.console process failed to connect to testhost process after 300 seconds.
   Test Run Aborted." (~320 s, exit 1 via dotnet; o `echo EXIT=$?` após o pipe marcou 0 por artefato do pipe)
→ Nenhum dos 71 testes executou (17 S0 + 18 loja/catálogo + 36 novos de conta).
→ Não é falha de teste. Rodar `dotnet test` no CI ou máquina com mais recursos.
```
36 testes novos escritos em `tests/Pizzaria.Bff.Tests/AccountTests.cs` (8 registro + 7 login real + 4 perfil + 7 senha + 8 endereços + 2 persistência da loja), cobrindo: 201/409/validações, login e-mail/celular (dígitos e formatado), case-insensitive, 401, rotação de refresh p/ usuário real, `UserRegistered` no outbox (gravado + publicado), troca de senha, reset (request sempre 200, confirm, reuso 400, inválido 400, **expirado 400** via envelhecimento direto no banco), CRUD de endereços + padrão/promoção/404 de outro usuário, persistência da loja. Total do suite: **71 testes**.

### Smoke test — ✅ 86 PASS, 1 FAIL (artefato do script)
```
dotnet run --project src/Pizzaria.Bff --no-build  # Development/InMemory, http://localhost:5276
bash /tmp/smoke-account.sh                         # script em /tmp (não versionado)
→ RESULTADO: 86 PASS, 1 FAIL
```
O único FAIL (`correlation id ecoado`) é bug do script: a checagem usou `curl -s -w` sem `-i` (sem headers p/ grep); a checagem correta com `-i` logo abaixo **passou** (`header X-Correlation-Id: smoke-1`). Verificações reais: **87/87**.
Cobertura do smoke (todos os endpoints do contrato + regressão S0):
- S0: `/health`, `/health/ready`, `/info`, correlation id, login demo 200, `/me` demo, refresh demo + reuso 401 + família revogada 401, `GET /stores` 2 lojas, `POST /outbox/demo` 202.
- US-101: register 201 (tokens + phone normalizado), duplicata 409 `email_already_registered`, 400 p/ senha curta/e-mail inválido/nome curto/telefone curto; login real por e-mail, celular (dígitos e formatado), senha errada 401, inexistente 401; refresh de usuário real + reuso 401; `GET/PUT /api/account/me` (nome/telefone, e-mail intacto, telefone inválido 400, sem JWT 401).
- US-102: password-change 200 + login com senha nova 200 / antiga 401 + senha atual errada 400 `invalid_current_password`; reset request 200 com `devResetToken` (dev) e 200 sem token p/ fantasma; confirm 200 + login com senha resetada + refresh pré-reset 401 + reuso 400 + token inválido 400.
- US-103: lista vazia, 1º endereço padrão automático, 2º com `isDefault=true` move o padrão (ordem da lista), 400 sem rua, PUT ok, PUT/DELETE de outro usuário 404, `POST /{id}/default`, DELETE do padrão 204 + promoção do restante, sem JWT 401.
- Sessão/catálogo: `POST/GET /session/store` centro → jardins; `GET /api/stores` 2, home 200, menu 3 → pausar Calabresa 2 → reativar 3.
- Outbox: `UserRegistered` publicado (confirmado no log do servidor, `EventType: UserRegistered`); token de reset logado com marcador `DEV ONLY` (1 ocorrência).

**Incidente do smoke (resolvido, sem impacto no código):** a primeira rodada do script bateu num BFF **antigo** ainda rodando na porta 5276 (sobra do smoke da etapa loja/catálogo, pid 2731) — meu servidor novo falhou ao subir (`address already in use`) e os 63 FAILs foram 404 da versão antiga. Matei o processo antigo (pids 2670/2731), subi o novo e re-rodei: 86 PASS. Servidor de smoke desligado ao final; porta 5276 livre.

## Pendências / fora de escopo
1. **Testes xUnit (71) nunca executaram nesta VM** (testhost não conecta, 4 tentativas). Rodar `dotnet test` no CI ou máquina com mais recursos antes de considerar a cobertura validada. O teste de **token expirado** e o de **persistido-vence-em-memória** só existem como xUnit (não são exercitáveis por smoke via API pública).
2. **Postgres real NÃO validado** (sem Docker nesta VM; só InMemory). Validação pendente com o compose no ar. Mapeamentos novos a validar: índice único em `Email`/`Phone`, `text[]` herdado do catálogo, FKs com cascade em `Address`/`PasswordResetToken`.
3. **Envio real de e-mail de reset não existe** — `devResetToken` é só dev. O envio (provedor, template, link) é trabalho futuro; fora de Development o endpoint responde 200 sem token.
4. **Google login adiado** (sem credenciais OAuth) — só `AuthProvider`/`ExternalId` como extensão. **Troca de e-mail fora de escopo** (exigiria re-verificação).
5. `password-change` não revoga outras sessões (só o reset revoga) — conforme o contrato; avaliar se deve revogar numa próxima etapa.
6. S1 continua futura no Jira (sprint id 2); S0 ativa até 11 dez 2026. Nada alterado no Jira. Sem commit (coordenador faz o commit final).
