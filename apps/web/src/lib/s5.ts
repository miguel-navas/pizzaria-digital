// Cliente tipado do rastreio, push, notificações, cupons e fidelidade
// (Sprint S5 — US-701/702/703/704/801/802/901/902).
//
// Segue o padrão de src/lib/s4.ts (ApiError, fetch injetável para testes,
// Bearer automático com 1 refresh ao 401).
//
// Contrato (programado contra ele; o BFF da S5 o implementa em paralelo —
// o backend já existia em src/server quando este front foi ALINHADO a
// ele; as divergências em relação ao contrato inicial da tarefa estão
// marcadas com DIVERGÊNCIA e o cliente já segue o formato REAL):
//   GET /api/orders/{id}/timeline (JWT; dono do pedido)
//     → {orderId, number, status, fulfillment, etaMinutes, etaLabel,
//          trackingCode?, partner?, timeline: [{status, at, label}]}
//   Hub SignalR /hubs/orders (JWT via query ?access_token=; grupo
//     order:{id}; evento do servidor OrderStatusChanged
//     {orderId, status, at}). O cliente entra no grupo por ?orderId=
//     na conexão e por invoke('JoinOrder', orderId) — os dois existem
//     no BFF real (OrdersHub).
//   GET /api/orders/{id}/delivery (S4) passa a incluir `events` e a
//     prova de entrega — formato REAL (DispatchDto, ver src/lib/s4.ts):
//     {orderId, partner, trackingCode, status, requestedAt, updatedAt,
//      deliveredAt?, proofType?, proofDetail?,
//      events: [{event: "collected"|"delivered", at, proofType?,
//      proofDetail?}]}
//     DIVERGÊNCIA: eventos são {event, at, proofType, proofDetail} (não
//     {status, label, detail}) e a prova é plana no dispatch
//     (proofType/proofDetail/deliveredAt, não proofOfDelivery aninhado).
//   GET /api/push/vapid-public-key (público) → {publicKey}
//   POST /api/push/subscriptions (JWT)
//     {endpoint, p256dh, auth} → 201 {id, endpoint}
//     DIVERGÊNCIA: chaves PLANAS no corpo (não `keys: {p256dh, auth}`).
//   DELETE /api/push/subscriptions (JWT) {endpoint} → 204
//   GET /api/push/deliveries (JWT) → [{id, orderId, status, title,
//     body, sentAt}]
//   GET /api/orders/{id}/notifications (JWT; dono)
//     → [{id, channel, kind, recipient, content, sentAt}]
//   POST /api/checkout/coupons/validate (JWT) {code}
//     → {valid, code, discountType?, discountValue?, reason?}; motivos
//     reais: "coupon_not_found" | "coupon_expired" | "coupon_inactive" |
//     "coupon_limit_reached" | "coupon_cpf_limit_reached".
//   Checkout: CheckoutRequest aceita `couponCode`; preview/create
//     devolvem `promotionDiscount`, `couponDiscount`, `discountTotal` e
//     `discounts: [{kind, name, code?, amount}]` — ver src/lib/checkout.ts.
//   Menu: GET /api/stores/{id}/menu inclui por item `originalPrice`,
//     `promotionalPrice` (null sem promoção) e `promotionName` — ver
//     src/data/menu.ts. `price` continua sendo o preço base.
//   GET /api/loyalty/me (JWT)
//     → {stamps, goal: 10, remaining, progressLabel: "6/10",
//          stampsList: [{orderNumber, earnedAt}]}
//   GET /api/loyalty/statement (JWT)
//     → {stamps: [{orderId, orderNumber, earnedAt, source}], total}
//
// Regras (D1/D2): o front SÓ EXIBE preços e selos — não calcula preço
// de pizza nem regra de selo. Resgate de selo NÃO existe (é S6/US-903);
// nenhum botão ou endpoint de resgate é criado aqui.
// Push/e-mail/WhatsApp são dev: o servidor só REGISTRA/LOGa — nenhum
// push real é enviado em Development.

import { ApiError } from './api'
import { clearTokens, getAccessToken, tryRefresh } from './auth'

// ---------------------------------------------------------------------------
// Tipos
// ---------------------------------------------------------------------------

export interface TimelineEvent {
  status: string
  /** ISO 8601 da mudança de status. */
  at: string
  label: string
}

/** Linha do tempo do pedido (US-701). */
export interface OrderTimeline {
  orderId: string
  number: string | number
  status: string
  fulfillment: 'delivery' | 'pickup' | string
  etaMinutes: number | null
  etaLabel?: string | null
  trackingCode?: string | null
  partner?: string | null
  timeline: TimelineEvent[]
}

/** Evento do parceiro de entrega (US-702): "collected" | "delivered",
 * com a prova (tipo + detalhe) quando houver. */
export interface PartnerDeliveryEvent {
  event: string
  at: string
  proofType?: string | null
  proofDetail?: string | null
}

/** Rótulo em pt-BR para o evento do parceiro (US-702). */
export function deliveryEventLabel(event: string): string {
  switch (event) {
    case 'collected':
      return 'Pedido coletado'
    case 'delivered':
      return 'Pedido entregue'
    default:
      return event
  }
}

/** Notificação transacional registrada pelo servidor (US-704). */
export interface OrderNotification {
  channel: string
  kind: string
  content?: string | null
  sentAt: string
}

/** Validação de cupom (US-802). */
export interface CouponValidation {
  valid: boolean
  code: string
  discountType?: 'percent' | 'fixed' | string | null
  discountValue?: number | null
  /** Código/motivo do servidor quando inválido (ex.: "expired"). */
  reason?: string | null
}

/** Uma linha de desconto do preview/create (US-801/802). */
export interface DiscountLine {
  /** "promotion" | "coupon". */
  kind: string
  name: string
  code?: string | null
  amount: number
}

/** Progresso de fidelidade (US-901). */
export interface LoyaltyProgress {
  stamps: number
  goal: number
  remaining: number
  /** Ex.: "6/10". */
  progressLabel: string
  stampsList?: LoyaltyStamp[] | null
}

/** Um selo ganho (US-902). */
export interface LoyaltyStamp {
  orderId?: string | null
  orderNumber?: string | number | null
  earnedAt: string
  source?: string | null
}

/** Extrato de selos (US-902). */
export interface LoyaltyStatement {
  stamps: LoyaltyStamp[]
  total: number
}

/** Inscrição Web Push a enviar ao servidor (US-703). Formato REAL do
 * BFF (POST /api/push/subscriptions): chaves PLANAS — {endpoint,
 * p256dh, auth} — e não aninhadas em `keys` (o contrato inicial da
 * tarefa dizia `keys: {p256dh, auth}`; o BFF real diverge — ver
 * S5-STATUS.md). */
export interface PushSubscriptionPayload {
  endpoint: string
  p256dh: string
  auth: string
}

/** Um push registrado no servidor (GET /api/push/deliveries). */
export interface PushDelivery {
  id?: string | null
  orderId?: string | null
  status?: string | null
  title?: string | null
  body?: string | null
  sentAt?: string | null
}

/** Evento do hub SignalR (US-701). */
export interface OrderStatusEvent {
  orderId: string
  status: string
  at: string
}

// ---------------------------------------------------------------------------
// Rótulos e formatação (pt-BR)
// ---------------------------------------------------------------------------

/** "2026-12-05T20:10:00.000Z" → "20:10" (hora local, pt-BR). */
export function formatTimelineTime(at: string): string {
  const date = new Date(at)
  if (Number.isNaN(date.getTime())) return ''
  return date.toLocaleTimeString('pt-BR', { hour: '2-digit', minute: '2-digit' })
}

/** "2026-12-05T20:10:00.000Z" → "05/12/2026". */
export function formatShortDate(at: string): string {
  const date = new Date(at)
  if (Number.isNaN(date.getTime())) return ''
  return date.toLocaleDateString('pt-BR')
}

/** Rótulo em pt-BR para o canal da notificação (US-704). */
export function notificationChannelLabel(channel: string): string {
  switch (channel) {
    case 'push':
      return 'Push'
    case 'email':
      return 'E-mail'
    case 'whatsapp':
      return 'WhatsApp'
    case 'sms':
      return 'SMS'
    default:
      return channel
  }
}

/** Rótulo em pt-BR para o tipo da notificação (US-704); desconhecido volta cru. */
export function notificationKindLabel(kind: string): string {
  switch (kind) {
    case 'order_confirmed':
      return 'Pedido confirmado'
    case 'order_preparing':
      return 'Pedido em preparo'
    case 'order_ready':
      return 'Pedido pronto'
    case 'order_out_for_delivery':
      return 'Pedido saiu para entrega'
    case 'pickup_ready':
      return 'Pronto para retirar'
    case 'order_delivered':
      return 'Pedido entregue'
    case 'order_picked_up':
      return 'Pedido retirado'
    case 'order_cancelled':
      return 'Pedido cancelado'
    case 'payment_approved':
      return 'Pagamento aprovado'
    case 'payment_pending':
      return 'Pagamento pendente'
    case 'loyalty_stamp':
      return 'Selo de fidelidade'
    default:
      return kind
  }
}

/**
 * Mensagem amigável para o motivo de cupom inválido (US-802). Os
 * códigos REAIS do BFF são "coupon_not_found" | "coupon_expired" |
 * "coupon_inactive" | "coupon_limit_reached" |
 * "coupon_cpf_limit_reached" (CouponService); os códigos curtos sem
 * prefixo são tolerados. Um motivo já legível do servidor é devolvido
 * como veio.
 */
export function couponReasonMessage(reason?: string | null): string {
  if (!reason) return 'Cupom inválido. Confira o código e tente novamente.'
  switch (reason) {
    case 'coupon_expired':
    case 'expired':
      return 'Este cupom expirou.'
    case 'coupon_not_found':
    case 'not_found':
    case 'invalid':
    case 'invalid_code':
      return 'Cupom inválido. Confira o código e tente novamente.'
    case 'coupon_inactive':
    case 'inactive':
      return 'Este cupom não está mais ativo.'
    case 'coupon_limit_reached':
    case 'usage_limit_reached':
    case 'limit_reached':
    case 'exhausted':
      return 'Este cupom atingiu o limite de uso.'
    case 'coupon_cpf_limit_reached':
      return 'Este cupom já foi usado o máximo de vezes permitido.'
    case 'min_order_not_met':
    case 'below_min_order':
      return 'Este cupom exige um valor mínimo de pedido maior.'
    case 'not_started':
    case 'not_yet_valid':
      return 'Este cupom ainda não está válido.'
    default:
      return reason
  }
}

/** Rótulo da linha de desconto no resumo do checkout (US-801/802). */
export function discountLineLabel(discount: DiscountLine): string {
  if (discount.kind === 'coupon') {
    return discount.code
      ? `Cupom ${discount.code}`
      : `Cupom (${discount.name})`
  }
  return `Promoção: ${discount.name}`
}

/** Suporte a Web Push neste navegador (US-703). */
export function pushSupported(): boolean {
  return (
    typeof window !== 'undefined' &&
    'Notification' in window &&
    'serviceWorker' in navigator &&
    'PushManager' in window
  )
}

/**
 * Converte uma chave VAPID base64url para o Uint8Array que o
 * pushManager.subscribe exige (US-703).
 */
export function urlBase64ToUint8Array(base64: string): Uint8Array<ArrayBuffer> {
  const padding = '='.repeat((4 - (base64.length % 4)) % 4)
  const normalized = (base64 + padding).replace(/-/g, '+').replace(/_/g, '/')
  const raw = window.atob(normalized)
  const output = new Uint8Array(raw.length)
  for (let i = 0; i < raw.length; i += 1) {
    output[i] = raw.charCodeAt(i)
  }
  return output
}

function arrayBufferToBase64Url(buffer: ArrayBufferLike | null): string {
  if (!buffer) return ''
  const bytes = new Uint8Array(buffer)
  let binary = ''
  for (let i = 0; i < bytes.length; i += 1) {
    binary += String.fromCharCode(bytes[i])
  }
  return window
    .btoa(binary)
    .replace(/\+/g, '-')
    .replace(/\//g, '_')
    .replace(/=+$/, '')
}

/** Extrai {endpoint, p256dh, auth} de uma PushSubscription do navegador
 * (US-703). O BFF espera as chaves PLANAS no corpo do POST. */
export function pushSubscriptionPayload(subscription: PushSubscription): PushSubscriptionPayload {
  return {
    endpoint: subscription.endpoint,
    p256dh: arrayBufferToBase64Url(subscription.getKey('p256dh')),
    auth: arrayBufferToBase64Url(subscription.getKey('auth')),
  }
}

// ---------------------------------------------------------------------------
// Cliente HTTP (mesmo padrão de checkout.ts / s4.ts)
// ---------------------------------------------------------------------------

const DEFAULT_MESSAGES: Record<number, string> = {
  400: 'Dados inválidos. Verifique os campos e tente novamente.',
  401: 'Sua sessão expirou. Faça login novamente.',
  403: 'Você não tem permissão para esta ação.',
  404: 'Não encontrado.',
}

interface RequestOptions {
  method?: string
  body?: unknown
  fetchFn?: typeof fetch
  _retried?: boolean
}

async function toApiError(res: Response, url: string): Promise<ApiError> {
  let detail: string | undefined
  try {
    const body = (await res.json()) as {
      message?: unknown
      error?: unknown
      code?: unknown
      detail?: unknown
    }
    const raw = body.message ?? body.detail ?? body.error
    if (typeof raw === 'string' && raw.trim() !== '') detail = raw
    if (typeof body.code === 'string' && body.code.trim() !== '') {
      detail = detail ? `${body.code}: ${detail}` : body.code
    }
  } catch {
    // Corpo sem JSON: usa a mensagem padrão do status.
  }
  return new ApiError(
    res.status,
    detail ?? DEFAULT_MESSAGES[res.status] ?? `A API respondeu ${res.status} em ${url}`,
  )
}

async function request<T>(url: string, options: RequestOptions = {}): Promise<T> {
  const fetchFn = options.fetchFn ?? fetch
  const headers: Record<string, string> = { 'Content-Type': 'application/json' }
  const token = getAccessToken()
  if (token) headers.Authorization = `Bearer ${token}`
  let res: Response
  try {
    res = await fetchFn(url, {
      method: options.method ?? 'GET',
      headers,
      body: options.body !== undefined ? JSON.stringify(options.body) : undefined,
    })
  } catch (error) {
    throw new ApiError(0, `Falha de rede ao acessar ${url}: ${(error as Error).message}`)
  }
  if (res.status === 401 && !options._retried) {
    if (await tryRefresh(fetchFn)) {
      return request<T>(url, { ...options, _retried: true })
    }
    clearTokens()
    throw new ApiError(401, 'Sua sessão expirou. Faça login novamente.')
  }
  if (!res.ok) throw await toApiError(res, url)
  if (res.status === 204) return undefined as T
  return (await res.json()) as T
}

/** Mensagem amigável (pt-BR) para erros das telas da S5. */
export function friendlyS5Error(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.status === 0) {
      return 'Sem conexão com o servidor. Verifique sua internet e tente novamente.'
    }
    if (error.status === 401) return 'Sua sessão expirou. Faça login novamente.'
    if (error.status === 403) {
      return 'Você não tem permissão para esta ação. Fale com o administrador da loja.'
    }
    if (error.status === 404) return 'Não encontrado. Pode ter sido removido.'
    return error.message
  }
  if (error instanceof Error) return error.message
  return 'Não foi possível completar a ação. Tente novamente.'
}

// ---------------------------------------------------------------------------
// US-701 — Linha do tempo do pedido
// ---------------------------------------------------------------------------

/** Linha do tempo do pedido (status com horário, ETA, rastreio). */
export async function fetchOrderTimeline(
  orderId: string,
  fetchFn: typeof fetch = fetch,
): Promise<OrderTimeline> {
  const timeline = await request<OrderTimeline>(
    `/api/orders/${encodeURIComponent(orderId)}/timeline`,
    { fetchFn },
  )
  if (!timeline || !Array.isArray(timeline.timeline)) {
    throw new ApiError(0, 'Resposta inválida de /api/orders/{id}/timeline')
  }
  return timeline
}

// ---------------------------------------------------------------------------
// US-704 — Notificações transacionais (só exibição do log do servidor)
// ---------------------------------------------------------------------------

/**
 * Notificações enviadas sobre o pedido. Sem notificações (ou endpoint
 * ainda sem registro) o BFF pode responder 404 — aqui vira lista vazia,
 * para a seção simplesmente mostrar "nenhuma notificação enviada".
 */
export async function fetchOrderNotifications(
  orderId: string,
  fetchFn: typeof fetch = fetch,
): Promise<OrderNotification[]> {
  try {
    const list = await request<OrderNotification[]>(
      `/api/orders/${encodeURIComponent(orderId)}/notifications`,
      { fetchFn },
    )
    if (!Array.isArray(list)) {
      throw new ApiError(0, 'Resposta inválida de /api/orders/{id}/notifications')
    }
    return list
  } catch (error) {
    if (error instanceof ApiError && error.status === 404) return []
    throw error
  }
}

// ---------------------------------------------------------------------------
// US-703 — Web Push
// ---------------------------------------------------------------------------

/** Chave pública VAPID do servidor, para o pushManager.subscribe. */
export async function fetchVapidPublicKey(
  fetchFn: typeof fetch = fetch,
): Promise<string> {
  const body = await request<{ publicKey: string }>('/api/push/vapid-public-key', { fetchFn })
  if (!body.publicKey) {
    throw new ApiError(0, 'Resposta inválida de /api/push/vapid-public-key')
  }
  return body.publicKey
}

/** Registra a inscrição de push do navegador no servidor. */
export async function registerPushSubscription(
  payload: PushSubscriptionPayload,
  fetchFn: typeof fetch = fetch,
): Promise<void> {
  await request<unknown>('/api/push/subscriptions', {
    method: 'POST',
    body: payload,
    fetchFn,
  })
}

/** Remove a inscrição de push do servidor. */
export async function deletePushSubscription(
  endpoint: string,
  fetchFn: typeof fetch = fetch,
): Promise<void> {
  await request<unknown>('/api/push/subscriptions', {
    method: 'DELETE',
    body: { endpoint },
    fetchFn,
  })
}

/** Pushes registrados no servidor (log de demonstração, sem envio real). */
export async function listPushDeliveries(
  fetchFn: typeof fetch = fetch,
): Promise<PushDelivery[]> {
  const list = await request<PushDelivery[]>('/api/push/deliveries', { fetchFn })
  if (!Array.isArray(list)) {
    throw new ApiError(0, 'Resposta inválida de /api/push/deliveries')
  }
  return list
}

// ---------------------------------------------------------------------------
// US-802 — Cupom
// ---------------------------------------------------------------------------

/** Valida um cupom antes de aplicar no checkout. */
export async function validateCoupon(
  code: string,
  fetchFn: typeof fetch = fetch,
): Promise<CouponValidation> {
  const trimmed = code.trim()
  if (!trimmed) throw new Error('Informe o código do cupom.')
  return request<CouponValidation>('/api/checkout/coupons/validate', {
    method: 'POST',
    body: { code: trimmed },
    fetchFn,
  })
}

// ---------------------------------------------------------------------------
// US-901/US-902 — Fidelidade (só exibição; resgate é S6 e NÃO existe aqui)
// ---------------------------------------------------------------------------

/** Progresso de selos da conta logada (ex.: "6/10"). */
export async function fetchLoyalty(
  fetchFn: typeof fetch = fetch,
): Promise<LoyaltyProgress> {
  const progress = await request<LoyaltyProgress>('/api/loyalty/me', { fetchFn })
  if (typeof progress.stamps !== 'number' || typeof progress.goal !== 'number') {
    throw new ApiError(0, 'Resposta inválida de /api/loyalty/me')
  }
  return progress
}

/** Extrato de selos: pedido + data de cada selo ganho. */
export async function fetchLoyaltyStatement(
  fetchFn: typeof fetch = fetch,
): Promise<LoyaltyStatement> {
  const statement = await request<LoyaltyStatement>('/api/loyalty/statement', { fetchFn })
  if (!Array.isArray(statement.stamps)) {
    throw new ApiError(0, 'Resposta inválida de /api/loyalty/statement')
  }
  return statement
}

// ---------------------------------------------------------------------------
// US-701 — Hub SignalR /hubs/orders
// ---------------------------------------------------------------------------

export interface OrderHubConnection {
  /** Encerra a conexão (best effort, nunca rejeita). */
  stop: () => Promise<void>
}

/**
 * Conecta no hub SignalR do pedido (grupo order:{id}).
 *
 * Import dinâmico de @microsoft/signalr (instalado na S5, v11): se o
 * pacote ou a conexão falhar, a promise rejeita e o chamador DEVE cair
 * para o polling de GET /api/orders/{id}/timeline a cada 15 s.
 * O JWT vai na query (?access_token=), como no contrato.
 * Evento do servidor: OrderStatusChanged {orderId, status, at} — só
 * eventos do próprio pedido chegam ao callback.
 */
export async function connectOrderHub(
  orderId: string,
  onStatusChanged: (event: OrderStatusEvent) => void,
): Promise<OrderHubConnection> {
  const { HubConnectionBuilder } = await import('@microsoft/signalr')
  const token = getAccessToken()
  // O hub entra no grupo order:{id} pelo ?orderId= na conexão OU pelo
  // JoinOrder(orderId) após o start (os dois existem no BFF real) — o
  // invoke abaixo é o reforço caso a query não entre no grupo.
  const params = new URLSearchParams()
  if (token) params.set('access_token', token)
  params.set('orderId', orderId)
  const url = `/hubs/orders?${params.toString()}`
  const connection = new HubConnectionBuilder()
    .withUrl(url)
    .withAutomaticReconnect()
    .build()
  connection.on('OrderStatusChanged', (event: OrderStatusEvent) => {
    if (event && event.orderId === orderId) onStatusChanged(event)
  })
  await connection.start()
  // Entrada no grupo order:{id} — o BFF real aceita ?orderId= na
  // conexão e o método JoinOrder(orderId); a falha aqui é ignorada e o
  // polling continua cobrindo as atualizações.
  try {
    await connection.invoke('JoinOrder', orderId)
  } catch {
    // Sem grupo explícito: segue conectado; o polling cobre o resto.
  }
  return {
    stop: async () => {
      try {
        await connection.stop()
      } catch {
        // Encerramento é best effort.
      }
    },
  }
}
