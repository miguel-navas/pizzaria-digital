// Retirada no balcão — tela do atendente (Sprint S4 — US-603).
//
// Lista os pedidos de retirada prontos da loja (a partir da fila da
// cozinha, GET /api/stores/{id}/kitchen-queue) e confirma a entrega ao
// cliente com o código de 4 dígitos que ele apresenta
// (POST /api/orders/{id}/pickup-confirm {code}).
// Código errado ou pedido fora do status `ready` → erro pt-BR do BFF.

import { useCallback, useEffect, useState } from 'react'
import { formatPrice, type Store } from '../data/menu'
import {
  confirmPickup,
  fetchKitchenQueue,
  friendlyS4Error,
  type KitchenOrder,
} from '../lib/s4'

export default function PickupConfirmView({
  stores,
  initialStoreId,
}: {
  stores: Store[]
  initialStoreId: string | null
}) {
  const [storeId, setStoreId] = useState<string | null>(initialStoreId)
  const [readyOrders, setReadyOrders] = useState<KitchenOrder[]>([])
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [codes, setCodes] = useState<Record<string, string>>({})
  const [busyId, setBusyId] = useState<string | null>(null)
  const [success, setSuccess] = useState<string | null>(null)
  const [actionError, setActionError] = useState<string | null>(null)

  const loadReady = useCallback((id: string) => {
    setLoading(true)
    setError(null)
    fetchKitchenQueue(id)
      .then((queue) =>
        setReadyOrders(
          queue.filter((o) => o.fulfillment === 'pickup' && o.status === 'ready'),
        ),
      )
      .catch((err: unknown) => setError(friendlyS4Error(err)))
      .finally(() => setLoading(false))
  }, [])

  useEffect(() => {
    if (!storeId) return
    loadReady(storeId)
  }, [storeId, loadReady])

  const handleConfirm = (order: KitchenOrder) => {
    if (!storeId) return
    const code = codes[order.orderId] ?? ''
    setBusyId(order.orderId)
    setSuccess(null)
    setActionError(null)
    confirmPickup(storeId, order.orderId, code)
      .then(() => {
        setSuccess(`Retirada do pedido #${String(order.number)} confirmada.`)
        setReadyOrders((list) => list.filter((o) => o.orderId !== order.orderId))
        setCodes((prev) => ({ ...prev, [order.orderId]: '' }))
      })
      .catch((err: unknown) => setActionError(friendlyS4Error(err)))
      .finally(() => setBusyId(null))
  }

  const store = stores.find((s) => s.id === storeId) ?? null

  return (
    <section className="pickup-confirm" aria-label="Confirmar retirada no balcão">
      <h2>Retirada no balcão</h2>
      <p>Digite o código de 4 dígitos que o cliente apresenta para confirmar a retirada.</p>

      {stores.length > 0 && (
        <label>
          Loja
          <select value={storeId ?? ''} onChange={(event) => setStoreId(event.target.value)}>
            {stores.map((s) => (
              <option key={s.id} value={s.id}>
                {s.name}
              </option>
            ))}
          </select>
        </label>
      )}
      {store && <p>Pedidos prontos para retirar na loja {store.name}.</p>}

      {loading && <p role="status">Carregando pedidos prontos…</p>}
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
      {success && (
        <p className="success-message" role="status">
          {success}
        </p>
      )}
      {actionError && (
        <p className="error-message" role="alert">
          {actionError}
        </p>
      )}
      {!loading && !error && readyOrders.length === 0 && (
        <p role="status">Nenhum pedido pronto para retirar no momento.</p>
      )}

      {readyOrders.length > 0 && (
        <ul className="cart-list">
          {readyOrders.map((order) => (
            <li key={order.orderId} className="cart-item">
              <div>
                <h3>Pedido #{String(order.number)}</h3>
                <p>
                  {order.items.map((i) => `${i.description} × ${i.quantity}`).join('; ')} ·{' '}
                  {formatPrice(order.total)}
                </p>
              </div>
              <div>
                <label htmlFor={`pickup-code-${order.orderId}`}>Código de retirada</label>
                <input
                  id={`pickup-code-${order.orderId}`}
                  type="text"
                  inputMode="numeric"
                  maxLength={4}
                  value={codes[order.orderId] ?? ''}
                  onChange={(event) =>
                    setCodes((prev) => ({
                      ...prev,
                      [order.orderId]: event.target.value.replace(/\D/g, '').slice(0, 4),
                    }))
                  }
                  placeholder="0000"
                />
                <button
                  type="button"
                  onClick={() => handleConfirm(order)}
                  disabled={busyId === order.orderId}
                >
                  {busyId === order.orderId ? 'Confirmando…' : 'Confirmar retirada'}
                </button>
              </div>
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}
