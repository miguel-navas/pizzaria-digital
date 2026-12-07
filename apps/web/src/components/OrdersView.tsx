// Meus pedidos (Sprint S3 — US-402/501/502/503/504; Sprint S4 — US-505/602/603).
//
// Lista os pedidos via GET /api/orders e mostra o detalhe via
// GET /api/orders/{id}. O status exibido é sempre o do BFF — o front
// nunca infere pagamento a partir de callback local (US-503).
//
// S4:
//   US-505 — botão Cancelar pedido (com confirmação e regra de estorno),
//     POST /api/orders/{id}/cancel; resultado mostra o estorno.
//   US-602 — entrega terceirizada: parceiro e código de rastreio quando o
//     pedido está a caminho (campos `delivery` do detalhe).
//   US-603 — retirada no balcão: código de 4 dígitos em destaque + QR Code
//     (lib `qrcode`, mesmo padrão do Pix no Checkout) e aviso
//     "Pronto para retirar" quando o status é `ready`.

import { useEffect, useState } from 'react'
import QRCode from 'qrcode'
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
import {
  cancelOrder,
  cancelRefundRule,
  cancelResultMessage,
  fetchOrderDelivery,
  friendlyS4Error,
  isCancellable,
  type OrderDelivery,
} from '../lib/s4'
import OrderTrackingView from './OrderTrackingView'

export default function OrdersView() {
  const [orders, setOrders] = useState<OrderSummary[]>([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [selected, setSelected] = useState<Order | null>(null)
  const [detailLoading, setDetailLoading] = useState(false)
  const [detailError, setDetailError] = useState<string | null>(null)

  // US-505 — cancelamento.
  const [confirmingCancel, setConfirmingCancel] = useState(false)
  const [cancelBusy, setCancelBusy] = useState(false)
  const [cancelMessage, setCancelMessage] = useState<string | null>(null)
  const [cancelError, setCancelError] = useState<string | null>(null)

  // US-603 — QR do código de retirada.
  const [pickupQr, setPickupQr] = useState<string | null>(null)

  // US-602 — entrega terceirizada (endpoint separado do detalhe).
  const [delivery, setDelivery] = useState<OrderDelivery | null>(null)

  // S5 — US-701: rastreio em tempo real do pedido selecionado.
  const [trackingOrderId, setTrackingOrderId] = useState<string | null>(null)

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
    setConfirmingCancel(false)
    setCancelMessage(null)
    setCancelError(null)
    setPickupQr(null)
    setDelivery(null)
    setDetailLoading(true)
    getOrder(orderId)
      .then((order) => setSelected(order))
      .catch((err: unknown) => setDetailError(friendlyCheckoutError(err)))
      .finally(() => setDetailLoading(false))
  }

  // QR do código de retirada (mesmo padrão do QR do Pix no Checkout).
  useEffect(() => {
    const code = selected?.pickupCode
    if (!code) {
      setPickupQr(null)
      return
    }
    let cancelled = false
    QRCode.toDataURL(code, { margin: 1, width: 256 })
      .then((url) => {
        if (!cancelled) setPickupQr(url)
      })
      .catch(() => {
        if (!cancelled) setPickupQr(null)
      })
    return () => {
      cancelled = true
    }
  }, [selected?.pickupCode])

  // Entrega terceirizada: buscada à parte quando o pedido está a caminho
  // (GET /api/orders/{id}/delivery; 404 = ainda não acionada).
  useEffect(() => {
    if (!selected || selected.status !== 'out_for_delivery') return
    let cancelled = false
    fetchOrderDelivery(selected.orderId)
      .then((info) => {
        if (!cancelled) setDelivery(info)
      })
      .catch(() => {
        // Sem rastreio disponível: o bloco simplesmente não aparece.
      })
    return () => {
      cancelled = true
    }
  }, [selected?.orderId, selected?.status])

  const handleCancel = () => {
    if (!selected) return
    setCancelBusy(true)
    setCancelError(null)
    cancelOrder(selected.orderId)
      .then((result) => {
        // Pedido pago online volta com status "refunded" (estorno aprovado).
        setSelected({ ...selected, status: result.status, refund: result.refund ?? null })
        setOrders((list) =>
          list.map((o) =>
            o.orderId === selected.orderId ? { ...o, status: result.status } : o,
          ),
        )
        setCancelMessage(cancelResultMessage(result))
        setConfirmingCancel(false)
      })
      .catch((err: unknown) => setCancelError(friendlyS4Error(err)))
      .finally(() => setCancelBusy(false))
  }

  const isPickup = selected?.fulfillment === 'pickup'
  const showPickupCode = isPickup && selected?.pickupCode
  const readyForPickup = isPickup && selected?.status === 'ready'
  const isCancelled =
    selected?.status === 'cancelled' || selected?.status === 'refunded'
  const showTracking =
    selected?.status === 'out_for_delivery' &&
    (delivery !== null || (selected?.delivery !== undefined && selected?.delivery !== null))
  const tracking = delivery ?? selected?.delivery ?? null

  // S5 — US-701: a tela de rastreio substitui a lista enquanto aberta.
  if (trackingOrderId) {
    return (
      <OrderTrackingView
        orderId={trackingOrderId}
        onBack={() => setTrackingOrderId(null)}
      />
    )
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
              {/* S5 — US-701: abre o rastreio em tempo real do pedido. */}
              <button
                type="button"
                className="link-button"
                onClick={() => setTrackingOrderId(order.orderId)}
              >
                Acompanhar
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

              {/* US-603 — retirada no balcão: código + QR. */}
              {readyForPickup && (
                <p className="success-message" role="status">
                  Pronto para retirar — apresente o código abaixo no balcão.
                </p>
              )}
              {showPickupCode && (
                <div className="pickup-code" aria-label="Código de retirada">
                  <p>Código de retirada</p>
                  <strong data-testid="pickup-code">{selected.pickupCode}</strong>
                  {pickupQr && (
                    <img src={pickupQr} alt="QR Code do código de retirada" width={160} height={160} />
                  )}
                  <p>Mostre este código (ou o QR Code) ao atendente para retirar o pedido.</p>
                </div>
              )}

              {/* US-602 — entrega terceirizada a caminho. */}
              {showTracking && tracking && (
                <div className="delivery-tracking" aria-label="Entrega terceirizada">
                  <h4>Entrega a caminho</h4>
                  {tracking.partner && <p>Parceiro de entrega: {tracking.partner}</p>}
                  {tracking.trackingCode && (
                    <p>Código de rastreio: {tracking.trackingCode}</p>
                  )}
                  {tracking.status && <p>{tracking.status}</p>}
                </div>
              )}

              {/* US-505 — cancelamento. */}
              {isCancelled && (
                <p className="success-message" role="status">
                  {cancelMessage ?? 'Pedido cancelado.'}
                </p>
              )}
              {isCancellable(selected.status) && !confirmingCancel && (
                <button
                  type="button"
                  className="link-button danger"
                  onClick={() => {
                    setConfirmingCancel(true)
                    setCancelError(null)
                  }}
                >
                  Cancelar pedido
                </button>
              )}
              {isCancellable(selected.status) && confirmingCancel && (
                <div className="cancel-confirm" role="group" aria-label="Confirmar cancelamento">
                  <p>Tem certeza que deseja cancelar este pedido?</p>
                  <p>{cancelRefundRule(selected.payment.method)}</p>
                  {cancelError && (
                    <p className="error-message" role="alert">
                      {cancelError}
                    </p>
                  )}
                  <button
                    type="button"
                    className="link-button danger"
                    onClick={handleCancel}
                    disabled={cancelBusy}
                  >
                    {cancelBusy ? 'Cancelando…' : 'Sim, cancelar pedido'}
                  </button>
                  <button
                    type="button"
                    className="link-button"
                    onClick={() => setConfirmingCancel(false)}
                    disabled={cancelBusy}
                  >
                    Voltar
                  </button>
                </div>
              )}
            </>
          )}
        </div>
      )}
    </section>
  )
}
