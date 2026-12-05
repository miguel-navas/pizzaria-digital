// KDS — fila da cozinha por loja (Sprint S4 — US-1001).
//
// Fila de pedidos (mais antigos primeiro, com tempo decorrido ao vivo),
// botões Aceitar, Recusar (com motivo) e Avançar (preparando → pronto),
// e impressão da comanda: uma visão dedicada que usa window.print()
// (não há impressora real — é só a visão imprimível, com CSS de impressão
// em App.css que esconde o resto da página).
//
// Atualiza a fila a cada 30 s (polling) e o tempo decorrido a cada 30 s.
// Todas as ações passam pelo BFF; erro vira mensagem pt-BR.

import { useCallback, useEffect, useState } from 'react'
import { formatPrice, type Store } from '../data/menu'
import { orderStatusLabel, paymentMethodLabel } from '../lib/checkout'
import {
  acceptKitchenOrder,
  advanceKitchenOrder,
  fetchKitchenQueue,
  fetchOrderTicket,
  formatElapsed,
  friendlyS4Error,
  rejectKitchenOrder,
  type KitchenOrder,
  type OrderTicket,
} from '../lib/s4'

const QUEUE_POLL_MS = 30_000
const ELAPSED_TICK_MS = 30_000

/** Próxima ação de "Avançar" para cada status da fila. */
function advanceLabel(order: KitchenOrder): string | null {
  if (order.status === 'preparing') return 'Avançar para pronto'
  if (order.status === 'ready' && order.fulfillment === 'delivery') {
    return 'Saiu para entrega'
  }
  return null
}

export default function KitchenView({
  stores,
  initialStoreId,
}: {
  stores: Store[]
  initialStoreId: string | null
}) {
  const [storeId, setStoreId] = useState<string | null>(initialStoreId)
  const [queue, setQueue] = useState<KitchenOrder[]>([])
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [actionError, setActionError] = useState<string | null>(null)
  const [actionBusyId, setActionBusyId] = useState<string | null>(null)
  const [rejectingId, setRejectingId] = useState<string | null>(null)
  const [rejectReason, setRejectReason] = useState('')
  const [now, setNow] = useState(() => new Date())

  // Comanda para impressão.
  const [ticket, setTicket] = useState<OrderTicket | null>(null)
  const [ticketLoading, setTicketLoading] = useState(false)

  const loadQueue = useCallback((id: string) => {
    setLoading(true)
    setError(null)
    fetchKitchenQueue(id)
      .then((list) => setQueue(list))
      .catch((err: unknown) => setError(friendlyS4Error(err)))
      .finally(() => setLoading(false))
  }, [])

  useEffect(() => {
    if (!storeId) return
    loadQueue(storeId)
    const timer = window.setInterval(() => loadQueue(storeId), QUEUE_POLL_MS)
    return () => window.clearInterval(timer)
  }, [storeId, loadQueue])

  // Tempo decorrido ao vivo.
  useEffect(() => {
    const timer = window.setInterval(() => setNow(new Date()), ELAPSED_TICK_MS)
    return () => window.clearInterval(timer)
  }, [])

  const runAction = (
    orderId: string,
    action: (storeId: string, orderId: string) => Promise<KitchenOrder>,
  ) => {
    if (!storeId) return
    setActionBusyId(orderId)
    setActionError(null)
    action(storeId, orderId)
      .then((updated) =>
        setQueue((list) => list.map((o) => (o.orderId === orderId ? updated : o))),
      )
      .catch((err: unknown) => setActionError(friendlyS4Error(err)))
      .finally(() => setActionBusyId(null))
  }

  const handleReject = (orderId: string) => {
    if (!storeId) return
    if (!rejectReason.trim()) {
      setActionError('Informe o motivo da recusa.')
      return
    }
    setActionBusyId(orderId)
    setActionError(null)
    rejectKitchenOrder(storeId, orderId, rejectReason)
      .then((updated) => {
        setQueue((list) => list.map((o) => (o.orderId === orderId ? updated : o)))
        setRejectingId(null)
        setRejectReason('')
      })
      .catch((err: unknown) => setActionError(friendlyS4Error(err)))
      .finally(() => setActionBusyId(null))
  }

  const handlePrintTicket = (orderId: string) => {
    if (!storeId) return
    setTicketLoading(true)
    setActionError(null)
    fetchOrderTicket(storeId, orderId)
      .then((t) => setTicket(t))
      .catch((err: unknown) => setActionError(friendlyS4Error(err)))
      .finally(() => setTicketLoading(false))
  }

  const store = stores.find((s) => s.id === storeId) ?? null

  return (
    <section className="kitchen" aria-label="Cozinha (KDS)">
      <h2>Cozinha (KDS)</h2>

      {stores.length > 0 && (
        <label>
          Loja
          <select
            value={storeId ?? ''}
            onChange={(event) => {
              setStoreId(event.target.value)
              setTicket(null)
            }}
          >
            {stores.map((s) => (
              <option key={s.id} value={s.id}>
                {s.name}
              </option>
            ))}
          </select>
        </label>
      )}
      {store && <p>Fila da loja {store.name} — pedidos mais antigos primeiro.</p>}

      {loading && <p role="status">Carregando fila…</p>}
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
      {actionError && (
        <p className="error-message" role="alert">
          {actionError}
        </p>
      )}
      {!loading && !error && queue.length === 0 && (
        <p role="status">Nenhum pedido na fila no momento.</p>
      )}

      {queue.length > 0 && (
        <ul className="kitchen-list">
          {queue.map((order) => {
            const advance = advanceLabel(order)
            const busy = actionBusyId === order.orderId
            return (
              <li key={order.orderId} className="kitchen-item">
                <div>
                  <h3>
                    Pedido #{String(order.number)} · {orderStatusLabel(order.status)}
                  </h3>
                  <p data-testid={`kitchen-elapsed-${order.orderId}`}>
                    Há {formatElapsed(order.createdAt, now)} ·{' '}
                    {order.fulfillment === 'delivery' ? 'Entrega' : 'Retirada'} ·{' '}
                    {paymentMethodLabel(order.paymentMethod ?? '')} ·{' '}
                    {formatPrice(order.total)}
                  </p>
                  <ul>
                    {order.items.map((item, index) => (
                      <li key={index}>
                        {item.description} × {item.quantity}
                      </li>
                    ))}
                  </ul>
                </div>
                <div className="kitchen-actions">
                  {order.status === 'confirmed' && (
                    <>
                      <button
                        type="button"
                        onClick={() => runAction(order.orderId, acceptKitchenOrder)}
                        disabled={busy}
                      >
                        Aceitar
                      </button>
                      <button
                        type="button"
                        className="link-button danger"
                        onClick={() => {
                          setRejectingId(order.orderId)
                          setRejectReason('')
                          setActionError(null)
                        }}
                        disabled={busy}
                      >
                        Recusar
                      </button>
                    </>
                  )}
                  {advance && (
                    <button
                      type="button"
                      onClick={() => runAction(order.orderId, advanceKitchenOrder)}
                      disabled={busy}
                    >
                      {advance}
                    </button>
                  )}
                  <button
                    type="button"
                    className="link-button"
                    onClick={() => handlePrintTicket(order.orderId)}
                    disabled={ticketLoading}
                  >
                    Imprimir comanda
                  </button>
                  {rejectingId === order.orderId && (
                    <div className="reject-form" role="group" aria-label="Motivo da recusa">
                      <label htmlFor={`reject-reason-${order.orderId}`}>Motivo da recusa</label>
                      <input
                        id={`reject-reason-${order.orderId}`}
                        type="text"
                        value={rejectReason}
                        onChange={(event) => setRejectReason(event.target.value)}
                        placeholder="Ex.: sem ingrediente no momento"
                      />
                      <button
                        type="button"
                        className="link-button danger"
                        onClick={() => handleReject(order.orderId)}
                        disabled={busy}
                      >
                        Confirmar recusa
                      </button>
                      <button
                        type="button"
                        className="link-button"
                        onClick={() => {
                          setRejectingId(null)
                          setRejectReason('')
                        }}
                      >
                        Cancelar
                      </button>
                    </div>
                  )}
                </div>
              </li>
            )
          })}
        </ul>
      )}

      {/* Visão imprimível da comanda (US-1001). */}
      {ticket && (
        <div className="ticket-print" aria-label="Comanda para impressão">
          <h3>Comanda — Pedido #{String(ticket.number)}</h3>
          {store && <p>{store.name}</p>}
          <p>
            {new Date(ticket.createdAt).toLocaleString('pt-BR')} ·{' '}
            {orderStatusLabel(ticket.status)} ·{' '}
            {ticket.fulfillment === 'delivery' ? 'Entrega' : 'Retirada no balcão'}
          </p>
          {ticket.addressSnapshot && <p>{ticket.addressSnapshot}</p>}
          <ul>
            {ticket.items.map((item, index) => (
              <li key={index}>
                {item.description} × {item.quantity}
              </li>
            ))}
          </ul>
          <p>
            <strong>Total: {formatPrice(ticket.total)}</strong>
          </p>
          <p>Pagamento: {paymentMethodLabel(ticket.paymentMethod ?? '')}</p>
          {ticket.pickupCode && <p>Código de retirada: {ticket.pickupCode}</p>}
          <button
            type="button"
            onClick={() => window.print()}
          >
            Imprimir
          </button>
          <button type="button" className="link-button" onClick={() => setTicket(null)}>
            Fechar comanda
          </button>
        </div>
      )}
    </section>
  )
}
