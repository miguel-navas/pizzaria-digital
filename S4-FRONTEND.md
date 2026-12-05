# Sprint S4 — Frontend — Notas

Detalhe completo no `S4-STATUS.md` (coordenador). Resumo do trabalho de frontend:

## Arquivos criados
- `src/lib/s4.ts` — cliente tipado (cancelamento, zonas, entrega, KDS, retirada, admin)
- `src/components/DeliveryZones.tsx` (US-601), `KitchenView.tsx` (US-1001),
  `PickupConfirmView.tsx` (US-603), `AdminView.tsx` (US-1002/1003)
- Testes novos: `src/test/s4.test.ts`, `OrdersView.s4.test.tsx`,
  `KitchenView.test.tsx`, `DeliveryZones.test.tsx`, `PickupConfirmView.test.tsx`,
  `AdminView.test.tsx` (45 testes novos)

## Arquivos alterados
`OrdersView.tsx` (cancelar, parceiro/rastreio, código de 4 dígitos + QR + banner
"Pronto para retirar"), `Checkout.tsx` (zonas no passo de entrega), `App.tsx` (abas
Cozinha/Retirada/Administração, zonas na loja, rodapé S4), `App.css` (impressão da
comanda), `lib/checkout.ts` e `lib/auth.ts` (tipos novos), `test/App.test.tsx`.

## Contratos reais do backend (alinhados durante o trabalho)
- Cancelamento responde `{order, refund}`; pago online volta `refunded`;
  `refund.status` é `approved`/`failed`; cliente só cancela `awaiting_payment`/`confirmed`.
- Zonas: `{id, storeId, minKm, maxKm, fee, active}`; `maxKm` sempre numérico.
- Entrega: `GET /api/orders/{id}/delivery` (404 = não acionada), sem `trackingUrl`.
- KDS: base `/api/stores/{id}/kds`; `advance` devolve envelope `{order, dispatch}`.
- Toggle: `POST .../menu/{itemId}/toggle-availability` sem body.
- Promoções: `name`, `discountType` (`percent`|`fixed`), `discountValue`, `validTo`;
  a tela de admin trabalha só com desconto percentual.
- Papéis reais: `customer`/`store_admin`/`network_admin`.

## Verificação (agente de frontend)
- `npm run test` → 18 arquivos, 167 testes, 167 passed; `npm run lint` → exit 0;
  `npm run build` → exit 0 (JS 350,21 kB / gzip 103,39 kB).
- Integração contra o BFF real (smokes próprios em /tmp): 18/18 + 14/14 PASS.
