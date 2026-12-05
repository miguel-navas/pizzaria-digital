// Meus pedidos (Sprint S3 — US-402/501/502/503/504).
//
// Lista os pedidos via GET /api/orders e mostra o detalhe via
// GET /api/orders/{id}. O status exibido é sempre o do BFF — o front
// nunca infere pagamento a partir de callback local (US-503).

import { useEffect, useState } from 'react'
import { formatPrice } from '../data/menu'
import {
  friendlyCheckoutError,
  getOrder,
  listOrders,
  orderStatusLabel,
  paymentMethodLabel,
  type Order,
  type OrderSummary,
} from '../lib/checkout'

export default function OrdersView() {
  const [orders, setOrders] = useState<OrderSummary[]>([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [selected, setSelected] = useState<Order | null>(null)
  const [detailLoading, setDetailLoading] = useState(false)
  const [detailError, setDetailError] = useState<string | null>(null)

  useEffect(() => {
    let cancelled = false
    listOrders()
      .then((list) => {
        if (!cancelled) setOrders(list)
      })
      .catch((err: unknown) => {
        if (!cancelled) setError(friendlyCheckoutError(err))
      })
      .finally(() => {
        if (!cancelled) setLoading(false)
      })
    return () => {
      cancelled = true
    }
  }, [])

  const handleSelect = (orderId: string) => {
    setSelectedId(orderId)
    setSelected(null)
    setDetailError(null)
    setDetailLoading(true)
    getOrder(orderId)
      .then((order) => setSelected(order))
      .catch((err: unknown) => setDetailError(friendlyCheckoutError(err)))
      .finally(() => setDetailLoading(false))
  }

  return (
    <section className="orders" aria-label="Meus pedidos">
      <h2>Meus pedidos</h2>
      {loading && <p role="status">Carregando pedidos…</p>}
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
      {!loading && !error && orders.length === 0 && (
        <p role="status">Você ainda não fez nenhum pedido.</p>
      )}
      {orders.length > 0 && (
        <ul className="cart-list">
          {orders.map((order) => (
            <li key={order.orderId} className="cart-item">
              <div>
                <h3>
                  Pedido #{String(order.number)} · {orderStatusLabel(order.status)}
                </h3>
                <p>
                  {order.fulfillment === 'delivery' ? 'Entrega' : 'Retirada'} ·{' '}
                  {paymentMethodLabel(order.paymentMethod)} · {formatPrice(order.total)}
                  {order.etaMinutes !== null ? ` · previsão de ${order.etaMinutes} min` : ''}
                </p>
              </div>
              <button
                type="button"
                className="link-button"
                onClick={() => handleSelect(order.orderId)}
                aria-expanded={selectedId === order.orderId}
              >
                {selectedId === order.orderId ? 'Fechar detalhe' : 'Ver detalhe'}
              </button>
            </li>
          ))}
        </ul>
      )}

      {selectedId && (
        <div className="order-detail" aria-label="Detalhe do pedido">
          {detailLoading && <p role="status">Carregando detalhe…</p>}
          {detailError && (
            <p className="error-message" role="alert">
              {detailError}
            </p>
          )}
          {selected && (
            <>
              <h3>Pedido #{String(selected.number)}</h3>
              <p data-testid="order-detail-status">
                Status: {orderStatusLabel(selected.status)}
              </p>
              <p>
                {selected.fulfillment === 'delivery' ? 'Entrega em casa' : 'Retirada no balcão'}
                {selected.etaLabel
                  ? ` · ${selected.etaLabel}`
                  : selected.etaMinutes !== null
                    ? ` · previsão de ${selected.etaMinutes} min`
                    : ''}
              </p>
              <p>Pagamento: {paymentMethodLabel(selected.payment.method)}</p>
              {selected.items && selected.items.length > 0 && (
                <ul>
                  {selected.items.map((item, index) => (
                    <li key={item.cartItemId ?? index}>
                      {item.description ?? `Item ${index + 1}`}
                      {item.quantity ? ` × ${item.quantity}` : ''}
                      {item.total !== undefined ? ` — ${formatPrice(item.total)}` : ''}
                    </li>
                  ))}
                </ul>
              )}
              <p>Subtotal: {formatPrice(selected.subtotal)}</p>
              <p>
                Entrega:{' '}
                {selected.deliveryFee === 0 ? 'Grátis' : formatPrice(selected.deliveryFee)}
              </p>
              <p>
                <strong>Total: {formatPrice(selected.total)}</strong>
              </p>
              {selected.payment.method === 'cash_on_delivery' &&
                selected.payment.changeFor !== undefined &&
                selected.payment.changeFor !== null && (
                  <p>Troco para {formatPrice(selected.payment.changeFor)}</p>
                )}
            </>
          )}
        </div>
      )}
    </section>
  )
}
