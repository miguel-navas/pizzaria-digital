// Rastreio do pedido em tempo real (Sprint S5 — US-701/702/704).
//
// - Linha do tempo via GET /api/orders/{id}/timeline (status com horário,
//   estado atual destacado, ETA, código de rastreio/parceiro).
// - Tempo real via hub SignalR /hubs/orders (grupo order:{id}, evento
//   OrderStatusChanged). Se a conexão falhar — ou o SignalR não estiver
//   disponível — o fallback OBRIGATÓRIO é polling da timeline a cada 15 s,
//   e a tela mostra discretamente o modo ("Tempo real" / "Atualizando a
//   cada 15 segundos").
// - Eventos do parceiro e prova de entrega (US-702) vêm de
//   GET /api/orders/{id}/delivery (S4, estendido na S5).
// - "Notificações enviadas" (US-704) lista GET /api/orders/{id}/notifications
//   — só exibição do log do servidor; nada de envio é inventado aqui.
// - O controle de push (US-703) fica no componente PushNotifications.

import { useCallback, useEffect, useRef, useState } from 'react'
import { orderStatusLabel } from '../lib/checkout'
import { fetchOrderDelivery, type OrderDelivery } from '../lib/s4'
import {
  connectOrderHub,
  deliveryEventLabel,
  fetchOrderNotifications,
  fetchOrderTimeline,
  formatTimelineTime,
  friendlyS5Error,
  notificationChannelLabel,
  notificationKindLabel,
  type OrderNotification,
  type OrderTimeline,
} from '../lib/s5'
import PushNotifications from './PushNotifications'

/** Intervalo do polling de fallback da timeline (US-701): 15 s. */
export const TRACKING_POLL_INTERVAL_MS = 15_000

export interface OrderTrackingViewProps {
  orderId: string
  onBack?: () => void
}

type TrackingMode = 'connecting' | 'realtime' | 'polling'

export default function OrderTrackingView({ orderId, onBack }: OrderTrackingViewProps) {
  const [timeline, setTimeline] = useState<OrderTimeline | null>(null)
  const [delivery, setDelivery] = useState<OrderDelivery | null>(null)
  const [notifications, setNotifications] = useState<OrderNotification[]>([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)
  const [mode, setMode] = useState<TrackingMode>('connecting')
  const [lastUpdatedAt, setLastUpdatedAt] = useState<Date | null>(null)
  const mountedRef = useRef(true)

  useEffect(() => {
    mountedRef.current = true
    return () => {
      mountedRef.current = false
    }
  }, [])

  /** Recarrega timeline + entrega (usado no polling e no evento do hub). */
  const refreshTracking = useCallback(async () => {
    try {
      const [freshTimeline, freshDelivery] = await Promise.all([
        fetchOrderTimeline(orderId),
        fetchOrderDelivery(orderId),
      ])
      if (!mountedRef.current) return
      setTimeline(freshTimeline)
      setDelivery(freshDelivery)
      setLastUpdatedAt(new Date())
    } catch (err) {
      // Erro no refresh não apaga o que já está na tela (a carga inicial
      // é quem mostra o erro); o próximo polling tenta de novo.
      void err
    }
  }, [orderId])

  // Carga inicial: timeline + entrega + notificações.
  useEffect(() => {
    let cancelled = false
    setLoading(true)
    setError(null)
    Promise.all([
      fetchOrderTimeline(orderId),
      fetchOrderDelivery(orderId),
      fetchOrderNotifications(orderId),
    ])
      .then(([freshTimeline, freshDelivery, freshNotifications]) => {
        if (cancelled) return
        setTimeline(freshTimeline)
        setDelivery(freshDelivery)
        setNotifications(freshNotifications)
        setLastUpdatedAt(new Date())
      })
      .catch((err: unknown) => {
        if (!cancelled) setError(friendlyS5Error(err))
      })
      .finally(() => {
        if (!cancelled) setLoading(false)
      })
    return () => {
      cancelled = true
    }
  }, [orderId])

  // Tempo real (SignalR); sem conexão, cai para o polling de 15 s.
  useEffect(() => {
    let cancelled = false
    let hub: { stop: () => Promise<void> } | null = null
    connectOrderHub(orderId, () => {
      void refreshTracking()
    })
      .then((connection) => {
        if (cancelled) {
          void connection.stop()
          return
        }
        hub = connection
        setMode('realtime')
      })
      .catch(() => {
        if (!cancelled) setMode('polling')
      })
    return () => {
      cancelled = true
      if (hub) void hub.stop()
    }
  }, [orderId, refreshTracking])

  // Polling de fallback (US-701): só quando o SignalR não conectou.
  useEffect(() => {
    if (mode !== 'polling') return
    const timer = window.setInterval(() => {
      void refreshTracking()
    }, TRACKING_POLL_INTERVAL_MS)
    return () => window.clearInterval(timer)
  }, [mode, refreshTracking])

  const currentIndex = (() => {
    if (!timeline) return -1
    const match = timeline.timeline
      .map((event, index) => ({ event, index }))
      .filter(({ event }) => event.status === timeline.status)
    if (match.length > 0) return match[match.length - 1].index
    return timeline.timeline.length - 1
  })()

  const partnerEvents = delivery?.events ?? []
  // Prova de entrega: campos planos no dispatch (formato real do BFF).
  const proofType = delivery?.proofType ?? null
  const proofDetail = delivery?.proofDetail ?? null
  const deliveredAt = delivery?.deliveredAt ?? null

  return (
    <section className="order-tracking" aria-label="Acompanhar pedido">
      <h2>
        {timeline
          ? `Acompanhar pedido #${String(timeline.number)}`
          : 'Acompanhar pedido'}
      </h2>
      {onBack && (
        <p>
          <button type="button" className="link-button" onClick={onBack}>
            ← Voltar aos pedidos
          </button>
        </p>
      )}
      {loading && <p role="status">Carregando rastreio…</p>}
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
      {timeline && (
        <>
          <p data-testid="tracking-status">
            Status: {orderStatusLabel(timeline.status)}
          </p>
          <p data-testid="tracking-mode" role="status">
            {mode === 'realtime'
              ? 'Tempo real'
              : mode === 'polling'
                ? 'Atualizando a cada 15 segundos'
                : 'Conectando…'}
          </p>
          <p>
            {timeline.fulfillment === 'delivery' ? 'Entrega em casa' : 'Retirada no balcão'}
            {timeline.etaLabel
              ? ` · ${timeline.etaLabel}`
              : timeline.etaMinutes !== null
                ? ` · previsão de ${timeline.etaMinutes} min`
                : ''}
          </p>
          {timeline.partner && <p>Parceiro de entrega: {timeline.partner}</p>}
          {timeline.trackingCode && (
            <p data-testid="tracking-code">Código de rastreio: {timeline.trackingCode}</p>
          )}
          {lastUpdatedAt && (
            <p className="price-note">
              Última atualização: {lastUpdatedAt.toLocaleTimeString('pt-BR')}
            </p>
          )}

          <h3>Linha do tempo</h3>
          <ol className="tracking-timeline">
            {timeline.timeline.map((event, index) => (
              <li
                key={`${event.status}-${event.at}-${index}`}
                aria-current={index === currentIndex ? 'step' : undefined}
                className={index === currentIndex ? 'current' : ''}
              >
                <strong>{event.label || orderStatusLabel(event.status)}</strong>
                {' · '}
                <time dateTime={event.at}>{formatTimelineTime(event.at)}</time>
                {index === currentIndex && ' (atual)'}
              </li>
            ))}
          </ol>

          {/* US-702 — eventos do parceiro + prova de entrega. */}
          {partnerEvents.length > 0 && (
            <div aria-label="Eventos da entrega">
              <h3>Entrega</h3>
              <ul>
                {partnerEvents.map((event, index) => (
                  <li key={`${event.event}-${event.at}-${index}`}>
                    <strong>{deliveryEventLabel(event.event)}</strong>
                    {' · '}
                    <time dateTime={event.at}>{formatTimelineTime(event.at)}</time>
                    {event.proofDetail ? ` — ${event.proofDetail}` : ''}
                  </li>
                ))}
              </ul>
            </div>
          )}
          {proofType && (
            <p data-testid="proof-of-delivery">
              Prova de entrega: {proofType}
              {proofDetail ? ` — ${proofDetail}` : ''}
              {deliveredAt ? ` · ${formatTimelineTime(deliveredAt)}` : ''}
            </p>
          )}

          {/* US-704 — notificações enviadas (log do servidor). */}
          <div aria-label="Notificações enviadas">
            <h3>Notificações enviadas</h3>
            {notifications.length === 0 ? (
              <p role="status">Nenhuma notificação enviada ainda.</p>
            ) : (
              <ul>
                {notifications.map((notification, index) => (
                  <li key={`${notification.kind}-${notification.sentAt}-${index}`}>
                    <strong>
                      {notificationChannelLabel(notification.channel)} ·{' '}
                      {notificationKindLabel(notification.kind)}
                    </strong>
                    {notification.content ? ` — ${notification.content}` : ''}
                    {' · '}
                    <time dateTime={notification.sentAt}>
                      {formatTimelineTime(notification.sentAt)}
                    </time>
                  </li>
                ))}
              </ul>
            )}
          </div>

          {/* US-703 — Web Push. */}
          <PushNotifications />
        </>
      )}
    </section>
  )
}
