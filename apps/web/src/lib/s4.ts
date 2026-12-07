// Cliente tipado da operação da loja (Sprint S4 — US-505/601/602/603/1001/1002/1003).
//
// Segue o padrão de src/lib/checkout.ts (ApiError, fetch injetável para
// testes, Bearer automático com 1 refresh ao 401) e de src/lib/api.ts.
//
// Contrato REAL do BFF da S4 (lido em src/server — o backend da S4 já
// existia quando este front foi alinhado a ele; as divergências em relação
// ao contrato esperado na tarefa estão marcadas com DIVERGÊNCIA):
//   POST /api/orders/{id}/cancel (JWT; dono ou admin)
//     → 200 {order: OrderDto, refund: {id, method, amount, status} | null}
//     DIVERGÊNCIA: resposta aninhada {order, refund} (não plana), e pedido
//     pago online volta com status "refunded" (não "cancelled"); estorno
//     aprovado → refund.status "approved" (ou "failed").
//     Regra de status (servidor): o CLIENTE só cancela awaiting_payment e
//     confirmed; preparing/ready/out_for_delivery só o admin cancela.
//   GET /api/stores/{id}/delivery-zones (público)
//     → [{id, storeId, minKm, maxKm, fee, active}]
//     DIVERGÊNCIA: sem `name` nem `minOrder`; `maxKm` é sempre número
//     (não há faixa sem teto).
//   GET /api/orders/{id}/delivery (JWT; dono ou admin da loja)
//     → {orderId, partner, trackingCode, status, requestedAt, updatedAt};
//     sem acionamento → 404 delivery_not_found.
//     DIVERGÊNCIA: entrega NÃO vem embutida no detalhe do pedido — é um
//     endpoint separado e NÃO há trackingUrl.
//   GET /api/stores/{id}/kds/queue (JWT; admin da loja)
//     → [{orderId, number, status, fulfillment, total, createdAt,
//          elapsedMinutes, addressSnapshot, pickupCode,
//          items:[{cartItemId, description, quantity, unitPrice, total}],
//          paymentMethod, paymentStatus}] — mais antigos primeiro.
//     DIVERGÊNCIA: base /kds/queue (não /kitchen-queue).
//   POST /api/stores/{id}/kds/orders/{orderId}/accept (JWT; admin)
//     → KdsOrderDto (confirmed → preparing).
//   POST /api/stores/{id}/kds/orders/{orderId}/reject {reason} (JWT; admin)
//     → KdsOrderDto (confirmed → cancelled).
//   POST /api/stores/{id}/kds/orders/{orderId}/advance (JWT; admin)
//     → {order: KdsOrderDto, dispatch: {partner, trackingCode, status} | null}
//     DIVERGÊNCIA: resposta é o envelope {order, dispatch} (não o pedido direto).
//   POST /api/stores/{id}/kds/orders/{orderId}/confirm-pickup {code} (JWT; admin)
//     → KdsOrderDto (ready → picked_up).
//     DIVERGÊNCIA: rota sob /kds (não POST /api/orders/{id}/pickup-confirm).
//   GET /api/stores/{id}/kds/orders/{orderId}/ticket (JWT; admin)
//     → {number, storeId, status, fulfillment, createdAt, elapsedMinutes,
//          addressSnapshot, pickupCode, items, total, paymentMethod}
//     DIVERGÊNCIA: rota sob /kds e SEM orderId no corpo.
//   GET /api/admin/stores/{id}/menu (JWT; admin) — inclui itens pausados.
//   POST /api/admin/stores/{id}/menu {name, description, price, category, ingredients?, available?}
//     → 201 item criado.
//   PUT /api/admin/stores/{id}/menu/{itemId} {name?, description?, price?, category?, ...}
//     → 200 item atualizado.
//   POST /api/stores/{id}/menu/{itemId}/toggle-availability (JWT; admin/KDS)
//     → 200 item atualizado (inverte Available; SEM body).
//     DIVERGÊNCIA: o endpoint da S1 (.../availability {available}) foi
//     FECHADO pelo backend; o toggle é o novo mecanismo de 1 clique.
//   GET /api/admin/stores/{id}/promotions (JWT; admin)
//     → [{id, storeId, name, description, discountType, discountValue,
//          validFrom, validTo, active}]
//   POST /api/admin/stores/{id}/promotions (JWT; admin) → 201 criada.
//   PUT /api/admin/stores/{id}/promotions/{promotionId} (JWT; admin) → 200.
//     DIVERGÊNCIA: campos `name` (não `title`), `discountType` ("percent" |
//     "fixed") + `discountValue` (não `discountPercent`), `validTo` (não
//     `validUntil`).
//
// Papéis (US-1002): GET /api/account/me devolve `role` ("customer" |
// "store_admin" | "network_admin") e `storeId` (loja do admin da loja).
// O front lê esses campos e, sem eles, mostra o seletor de lojas — o
// servidor continua sendo a fonte de verdade da autorização.

import { ApiError } from './api'
import { clearTokens, getAccessToken, tryRefresh } from './auth'
import { formatPrice, type MenuCategory } from '../data/menu'

// ---------------------------------------------------------------------------
// Tipos
// ---------------------------------------------------------------------------

export interface DeliveryZone {
  id: string
  storeId?: string
  /** Distância mínima (km, inclusiva) da faixa. */
  minKm: number
  /** Distância máxima (km, inclusiva) da faixa. */
  maxKm: number
  fee: number
  active?: boolean
}

export interface KitchenOrderItem {
  cartItemId?: string
  description: string
  quantity: number
  unitPrice?: number
  total?: number
}

export interface KitchenOrder {
  orderId: string
  number: string | number
  status: string
  fulfillment: 'delivery' | 'pickup' | string
  createdAt: string
  /** Tempo decorrido em minutos, calculado pelo BFF. */
  elapsedMinutes?: number
  addressSnapshot?: string | null
  items: KitchenOrderItem[]
  total: number
  paymentMethod?: string
  paymentStatus?: string
  pickupCode?: string | null
}

export interface OrderTicket {
  orderId?: string
  number: string | number
  storeId?: string
  createdAt: string
  status: string
  fulfillment: 'delivery' | 'pickup' | string
  elapsedMinutes?: number
  items: KitchenOrderItem[]
  total: number
  paymentMethod?: string
  pickupCode?: string | null
  addressSnapshot?: string | null
}

/** Entrega terceirizada (US-602), de GET /api/orders/{id}/delivery. */
export interface OrderDelivery {
  orderId: string
  partner: string
  trackingCode: string
  status: string
  requestedAt?: string
  updatedAt?: string
  /**
   * Eventos do parceiro (S5 — US-702; formato REAL do BFF, DispatchDto):
   * "collected" | "delivered", com a prova (tipo + detalhe) quando
   * houver. O contrato inicial da tarefa previa {status, label, detail}
   * — o BFF real diverge (ver S5-STATUS.md).
   */
  events?: Array<{
    event: string
    at: string
    proofType?: string | null
    proofDetail?: string | null
  }>
  /**
   * Prova de entrega (S5 — US-702): campos PLANOS no dispatch (não
   * aninhados): tipo (ex.: "foto", "assinatura"), detalhe e a hora da
   * entrega. Só existem depois da entrega.
   */
  deliveredAt?: string | null
  proofType?: string | null
  proofDetail?: string | null
}

export interface RefundInfo {
  /** Método do estorno (ex.: "pix", "card"). */
  method: string
  /** "approved" | "failed". */
  status: string
  amount?: number | null
}

export interface CancelResult {
  orderId: string
  number: string | number
  /** "cancelled" (sem estorno) ou "refunded" (estorno aprovado). */
  status: string
  refund?: RefundInfo | null
  cancelledAt?: string | null
}

export interface AdminMenuItem {
  id: string
  name: string
  description: string
  price: number
  category: MenuCategory
  available: boolean
  ingredients?: string[]
}

export interface MenuItemInput {
  name: string
  description: string
  price: number
  category: MenuCategory
}

export type PromotionDiscountType = 'percent' | 'fixed'

export interface Promotion {
  id: string
  storeId?: string
  name: string
  description?: string | null
  discountType: PromotionDiscountType
  discountValue: number
  validFrom?: string | null
  validTo?: string | null
  active: boolean
}

export interface PromotionInput {
  name: string
  description?: string
  discountType: PromotionDiscountType
  discountValue: number
  validFrom?: string | null
  validTo?: string | null
  active?: boolean
}

// ---------------------------------------------------------------------------
// Regras de negócio exibidas no front (espelham o contrato do BFF)
// ---------------------------------------------------------------------------

/**
 * Status em que o CLIENTE pode cancelar o pedido (US-505). O BFF só
 * aceita awaiting_payment e confirmed para o dono; preparing em diante
 * só o admin cancela (com justificativa).
 */
export const CANCELLABLE_STATUSES = ['awaiting_payment', 'confirmed']

export function isCancellable(status: string): boolean {
  return CANCELLABLE_STATUSES.includes(status)
}

/**
 * Regra de estorno exibida antes de confirmar o cancelamento (US-505):
 * pagamento online (Pix/cartão) → estorno automático; pagamento na
 * entrega/retirada → nada foi cobrado, então não há estorno.
 */
export function cancelRefundRule(paymentMethod: string): string {
  if (paymentMethod === 'pix') {
    return 'O valor pago via Pix será estornado automaticamente para a conta de origem.'
  }
  if (paymentMethod === 'card') {
    return 'O valor pago no cartão será estornado automaticamente para a fatura do cartão.'
  }
  return 'Nenhum valor foi cobrado — o pagamento seria feito na entrega ou na retirada.'
}

/** Mensagem de resultado do cancelamento, a partir do retorno do BFF. */
export function cancelResultMessage(result: CancelResult): string {
  const refund = result.refund
  if (refund && refund.status === 'approved' && refund.amount !== undefined && refund.amount !== null) {
    return `Pedido cancelado. Estorno de ${formatPrice(refund.amount)} aprovado.`
  }
  if (refund && refund.status === 'failed') {
    return 'Pedido cancelado, mas o estorno falhou — fale com a loja para resolver.'
  }
  if (refund && refund.status === 'pending') {
    return 'Pedido cancelado. O estorno foi solicitado e será processado em até 5 dias úteis.'
  }
  return 'Pedido cancelado. Nenhum valor havia sido cobrado.'
}

/**
 * Tempo decorrido desde `createdAt` até `now` (padrão: agora), em pt-BR
 * ("agora mesmo", "5 min", "1 h 20 min"). Usado na fila do KDS (US-1001).
 */
export function formatElapsed(createdAt: string, now: Date = new Date()): string {
  const created = new Date(createdAt).getTime()
  if (Number.isNaN(created)) return ''
  const diffMs = Math.max(0, now.getTime() - created)
  const minutes = Math.floor(diffMs / 60_000)
  if (minutes < 1) return 'agora mesmo'
  if (minutes < 60) return `${minutes} min`
  const hours = Math.floor(minutes / 60)
  const rest = minutes % 60
  return rest === 0 ? `${hours} h` : `${hours} h ${rest} min`
}

/** Zona que cobre a distância informada, ou null quando fora de todas as faixas (US-601). */
export function zoneForDistance(zones: DeliveryZone[], distanceKm: number): DeliveryZone | null {
  return zones.find((z) => distanceKm >= z.minKm && distanceKm <= z.maxKm) ?? null
}

// ---------------------------------------------------------------------------
// Cliente HTTP (mesmo padrão de checkout.ts)
// ---------------------------------------------------------------------------

const DEFAULT_MESSAGES: Record<number, string> = {
  400: 'Não foi possível completar a ação. Verifique os dados e tente novamente.',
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
    // O BFF devolve {error: <código>, detail: <mensagem pt-BR>}: a
    // mensagem legível é o `detail`; o código só entra se vier separado.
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

/** Mensagem amigável (pt-BR) para erros das telas de operação. */
export function friendlyS4Error(error: unknown): string {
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
// US-505 — Cancelamento
// ---------------------------------------------------------------------------

interface CancelResponseBody {
  order?: {
    orderId: string
    number: string | number
    status: string
  }
  refund?: RefundInfo | null
  // Formato plano (contrato esperado antes do BFF existir) — tolerado.
  orderId?: string
  number?: string | number
  status?: string
}

/**
 * Cancela o pedido do cliente (JWT). O BFF devolve
 * {order: OrderDto, refund: RefundDto | null}; pedido pago online volta
 * com status "refunded".
 */
export async function cancelOrder(
  orderId: string,
  fetchFn: typeof fetch = fetch,
): Promise<CancelResult> {
  const body = await request<CancelResponseBody>(
    `/api/orders/${encodeURIComponent(orderId)}/cancel`,
    { method: 'POST', fetchFn },
  )
  if (body.order) {
    return {
      orderId: body.order.orderId,
      number: body.order.number,
      status: body.order.status,
      refund: body.refund ?? null,
    }
  }
  if (body.orderId) {
    return {
      orderId: body.orderId,
      number: body.number ?? '',
      status: body.status ?? 'cancelled',
      refund: body.refund ?? null,
    }
  }
  throw new ApiError(0, 'Resposta inválida de /api/orders/{id}/cancel')
}

// ---------------------------------------------------------------------------
// US-601 — Zonas de entrega
// ---------------------------------------------------------------------------

/** Zonas de entrega da loja, com a taxa de cada faixa de distância. */
export async function fetchDeliveryZones(
  storeId: string,
  fetchFn: typeof fetch = fetch,
): Promise<DeliveryZone[]> {
  const zones = await request<DeliveryZone[]>(
    `/api/stores/${encodeURIComponent(storeId)}/delivery-zones`,
    { fetchFn },
  )
  if (!Array.isArray(zones)) {
    throw new ApiError(0, 'Resposta inválida de /api/stores/{id}/delivery-zones')
  }
  return zones
}

// ---------------------------------------------------------------------------
// US-602 — Entrega terceirizada
// ---------------------------------------------------------------------------

/**
 * Entrega terceirizada do pedido (parceiro + rastreio). Sem acionamento
 * (pedido ainda não ficou ready) o BFF responde 404 — aqui vira null,
 * para a tela simplesmente não mostrar o bloco de rastreio.
 */
export async function fetchOrderDelivery(
  orderId: string,
  fetchFn: typeof fetch = fetch,
): Promise<OrderDelivery | null> {
  try {
    return await request<OrderDelivery>(`/api/orders/${encodeURIComponent(orderId)}/delivery`, {
      fetchFn,
    })
  } catch (error) {
    if (error instanceof ApiError && error.status === 404) return null
    throw error
  }
}

// ---------------------------------------------------------------------------
// US-1001 — KDS (fila da cozinha) — tudo sob /api/stores/{id}/kds
// ---------------------------------------------------------------------------

/** Fila de pedidos da loja, mais antigos primeiro (o BFF já ordena). */
export async function fetchKitchenQueue(
  storeId: string,
  fetchFn: typeof fetch = fetch,
): Promise<KitchenOrder[]> {
  const queue = await request<KitchenOrder[]>(
    `/api/stores/${encodeURIComponent(storeId)}/kds/queue`,
    { fetchFn },
  )
  if (!Array.isArray(queue)) {
    throw new ApiError(0, 'Resposta inválida de /api/stores/{id}/kds/queue')
  }
  return [...queue].sort(
    (a, b) => new Date(a.createdAt).getTime() - new Date(b.createdAt).getTime(),
  )
}

/** Aceita o pedido na cozinha (confirmed → preparing). */
export async function acceptKitchenOrder(
  storeId: string,
  orderId: string,
  fetchFn: typeof fetch = fetch,
): Promise<KitchenOrder> {
  return request<KitchenOrder>(
    `/api/stores/${encodeURIComponent(storeId)}/kds/orders/${encodeURIComponent(orderId)}/accept`,
    { method: 'POST', fetchFn },
  )
}

/** Recusa o pedido na cozinha, com motivo (→ cancelled). */
export async function rejectKitchenOrder(
  storeId: string,
  orderId: string,
  reason: string,
  fetchFn: typeof fetch = fetch,
): Promise<KitchenOrder> {
  const trimmed = reason.trim()
  if (!trimmed) throw new Error('Informe o motivo da recusa.')
  return request<KitchenOrder>(
    `/api/stores/${encodeURIComponent(storeId)}/kds/orders/${encodeURIComponent(orderId)}/reject`,
    { method: 'POST', body: { reason: trimmed }, fetchFn },
  )
}

/**
 * Avança o pedido (preparing → ready; ready+delivery → out_for_delivery).
 * O BFF devolve {order, dispatch} — aqui desembrulha e devolve o pedido.
 */
export async function advanceKitchenOrder(
  storeId: string,
  orderId: string,
  fetchFn: typeof fetch = fetch,
): Promise<KitchenOrder> {
  const body = await request<{ order?: KitchenOrder } & KitchenOrder>(
    `/api/stores/${encodeURIComponent(storeId)}/kds/orders/${encodeURIComponent(orderId)}/advance`,
    { method: 'POST', fetchFn },
  )
  if (body.order) return body.order
  if (body.orderId) return body as KitchenOrder
  throw new ApiError(0, 'Resposta inválida de /api/stores/{id}/kds/orders/{orderId}/advance')
}

/** Comanda do pedido, para impressão (US-1001). */
export async function fetchOrderTicket(
  storeId: string,
  orderId: string,
  fetchFn: typeof fetch = fetch,
): Promise<OrderTicket> {
  const ticket = await request<OrderTicket>(
    `/api/stores/${encodeURIComponent(storeId)}/kds/orders/${encodeURIComponent(orderId)}/ticket`,
    { fetchFn },
  )
  return { ...ticket, orderId }
}

// ---------------------------------------------------------------------------
// US-603 — Confirmação de retirada pelo atendente (sob /kds)
// ---------------------------------------------------------------------------

/** Confirma a retirada com o código de 4 dígitos (ready → picked_up). */
export async function confirmPickup(
  storeId: string,
  orderId: string,
  code: string,
  fetchFn: typeof fetch = fetch,
): Promise<KitchenOrder> {
  const trimmed = code.trim()
  if (!/^\d{4}$/.test(trimmed)) {
    throw new Error('Informe o código de retirada com 4 dígitos.')
  }
  return request<KitchenOrder>(
    `/api/stores/${encodeURIComponent(storeId)}/kds/orders/${encodeURIComponent(orderId)}/confirm-pickup`,
    { method: 'POST', body: { code: trimmed }, fetchFn },
  )
}

// ---------------------------------------------------------------------------
// US-1002/US-1003 — Admin: cardápio e promoções
// ---------------------------------------------------------------------------

/** Cardápio do admin: inclui itens pausados. */
export async function fetchAdminMenu(
  storeId: string,
  fetchFn: typeof fetch = fetch,
): Promise<AdminMenuItem[]> {
  const items = await request<AdminMenuItem[]>(
    `/api/admin/stores/${encodeURIComponent(storeId)}/menu`,
    { fetchFn },
  )
  if (!Array.isArray(items)) {
    throw new ApiError(0, 'Resposta inválida de /api/admin/stores/{id}/menu')
  }
  return items
}

/** Cria um item do cardápio. */
export async function createMenuItem(
  storeId: string,
  input: MenuItemInput,
  fetchFn: typeof fetch = fetch,
): Promise<AdminMenuItem> {
  const name = input.name.trim()
  if (name.length < 2) throw new Error('Informe o nome do item (mínimo de 2 letras).')
  if (!(input.price > 0)) throw new Error('Informe um preço maior que zero.')
  return request<AdminMenuItem>(`/api/admin/stores/${encodeURIComponent(storeId)}/menu`, {
    method: 'POST',
    body: { ...input, name, description: input.description.trim() },
    fetchFn,
  })
}

/** Edita um item do cardápio (nome, descrição, preço, categoria). */
export async function updateMenuItem(
  storeId: string,
  itemId: string,
  input: Partial<MenuItemInput>,
  fetchFn: typeof fetch = fetch,
): Promise<AdminMenuItem> {
  if (input.name !== undefined && input.name.trim().length < 2) {
    throw new Error('Informe o nome do item (mínimo de 2 letras).')
  }
  if (input.price !== undefined && !(input.price > 0)) {
    throw new Error('Informe um preço maior que zero.')
  }
  return request<AdminMenuItem>(
    `/api/admin/stores/${encodeURIComponent(storeId)}/menu/${encodeURIComponent(itemId)}`,
    { method: 'PUT', body: input, fetchFn },
  )
}

/**
 * Pausa/ativa um item do cardápio em 1 clique (US-1003).
 * POST /api/stores/{id}/menu/{itemId}/toggle-availability, SEM body —
 * o BFF inverte o Available e devolve o item atualizado. O endpoint da
 * S1 (.../availability {available}) foi fechado pelo backend.
 */
export async function toggleMenuItemAvailability(
  storeId: string,
  itemId: string,
  fetchFn: typeof fetch = fetch,
): Promise<AdminMenuItem> {
  return request<AdminMenuItem>(
    `/api/stores/${encodeURIComponent(storeId)}/menu/${encodeURIComponent(itemId)}/toggle-availability`,
    { method: 'POST', fetchFn },
  )
}

/** Promoções da loja. */
export async function listPromotions(
  storeId: string,
  fetchFn: typeof fetch = fetch,
): Promise<Promotion[]> {
  const promos = await request<Promotion[]>(
    `/api/admin/stores/${encodeURIComponent(storeId)}/promotions`,
    { fetchFn },
  )
  if (!Array.isArray(promos)) {
    throw new ApiError(0, 'Resposta inválida de /api/admin/stores/{id}/promotions')
  }
  return promos
}

/** Cria uma promoção (desconto e validade). */
export async function createPromotion(
  storeId: string,
  input: PromotionInput,
  fetchFn: typeof fetch = fetch,
): Promise<Promotion> {
  const name = input.name.trim()
  if (name.length < 2) throw new Error('Informe o nome da promoção (mínimo de 2 letras).')
  if (input.discountType === 'percent' && (!(input.discountValue > 0) || input.discountValue > 100)) {
    throw new Error('Informe um desconto entre 1% e 100%.')
  }
  if (input.discountType === 'fixed' && !(input.discountValue > 0)) {
    throw new Error('Informe um desconto maior que zero.')
  }
  return request<Promotion>(
    `/api/admin/stores/${encodeURIComponent(storeId)}/promotions`,
    { method: 'POST', body: { ...input, name }, fetchFn },
  )
}

/** Edita uma promoção (desconto e validade). */
export async function updatePromotion(
  storeId: string,
  promoId: string,
  input: Partial<PromotionInput>,
  fetchFn: typeof fetch = fetch,
): Promise<Promotion> {
  if (input.name !== undefined && input.name.trim().length < 2) {
    throw new Error('Informe o nome da promoção (mínimo de 2 letras).')
  }
  if (
    input.discountType === 'percent' &&
    input.discountValue !== undefined &&
    (!(input.discountValue > 0) || input.discountValue > 100)
  ) {
    throw new Error('Informe um desconto entre 1% e 100%.')
  }
  return request<Promotion>(
    `/api/admin/stores/${encodeURIComponent(storeId)}/promotions/${encodeURIComponent(promoId)}`,
    { method: 'PUT', body: input, fetchFn },
  )
}
