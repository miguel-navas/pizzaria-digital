# Sprint S4 — Backend — Notas

Detalhe completo no `S4-STATUS.md` (coordenador). Resumo do trabalho de backend:

## Arquivos criados
- `Delivery/DeliveryEntities.cs` (`DeliveryZone` + seed, `Dispatch`),
  `DeliveryPartner.cs` (`IDeliveryPartnerClient` + `FakeDeliveryPartnerClient`),
  `DeliveryZoneService.cs`
- `Checkout/OrderOperationsService.cs` (cancelamento, KDS, retirada, dispatch)
- `Admin/Roles.cs`, `AdminEntities.cs` (`Promotion`), `AdminService.cs`
- `Api/Endpoints/AdminAuth.cs`, `DeliveryZoneEndpoints.cs`,
  `OrderOperationsEndpoints.cs`, `KdsEndpoints.cs`, `AdminEndpoints.cs`
- `tests/Pizzaria.Bff.Tests/Sprint4Tests.cs` (23 testes xUnit novos)

## Arquivos alterados
`CheckoutEntities.cs` (status novos, `PickupCode`, `Refund`), `CheckoutService.cs`
(frete por zonas, código de retirada), `MercadoPago.cs` (`RefundPaymentAsync`),
`AppDbContext.cs` (novos DbSets + seed de zonas), `AccountEntities.cs` /
`AccountService.cs` / `AuthService.cs` (papéis + claims JWT), `AccountEndpoints.cs`
(`/me` devolve `role`/`storeId`), `CatalogEndpoints.cs` (availability exige admin),
`CheckoutEndpoints.cs` (`pickupCode` só no detalhe do dono), `Program.cs` (DI + mapas).
Ajustes mínimos em testes existentes (`AccountTests.cs`, `CartTests.cs`,
`CheckoutTests.cs`) pela exigência de admin no "86".

## Regras principais
- Cancelamento por status (ver `S4-STATUS.md`); estorno integral via fake; falha no
  estorno → 502 e nada muda; `OrderCancelled` no outbox na mesma transação.
- Zonas seed = S3 (0–3 km R$ 5,00; 3–6 km R$ 8,00; fora da área acima), provisório.
- Parceiro fake `EntregaFake`, rastreio `FAKE-xxxxxxxx`, acionamento automático e
  idempotente ao ficar `ready`; checkout NÃO aplica desconto de promoção (motor é S5).
- Papéis: fonte de verdade é o banco; bootstrap do primeiro NetworkAdmin por seed
  direto no banco; demo S0 vale como NetworkAdmin em Development.

## Verificação (agente de backend)
- `dotnet build` → 0 erros, 0 warnings; smoke próprio (`/tmp/smoke_s4.py`): 22 PASS.
- `dotnet test` não executado (testhost não conecta nesta VM — ver `S4-STATUS.md`).
