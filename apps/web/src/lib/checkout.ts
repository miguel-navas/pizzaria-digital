// Cliente tipado do checkout e dos pedidos (Sprint S3 — US-402/501/502/503/504).
//
// Segue o padrão de src/lib/api.ts, src/lib/auth.ts e src/lib/cart.ts
// (ApiError, fetch injetável para testes, Bearer automático com 1 refresh
// ao 401).
//
// Contrato (programado contra ele; o BFF da S3 o implementa em paralelo):
//   POST /api/checkout/preview (JWT)
//     body {fulfillment:"delivery"|"pickup", addressId?, paymentMethod:
//     "pix"|"card"|"cash_on_delivery"|"card_on_delivery", changeFor?}
//     → 200 {storeId, items:[{cartItemId, description, quantity,
//       unitPrice, total}], subtotal, deliveryFee, total, minOrder,
//       minOrderMet, etaMinutes, etaLabel, blocked:[{code, detail}],
//       canCheckout} — 200 mesmo bloqueado (canCheckout:false).
//   POST /api/checkout/orders (JWT) — mesmo body + {cardToken?}
//     → 201 {orderId, number, status, storeId, fulfillment, subtotal,
//       deliveryFee, total, etaMinutes, etaLabel, addressSnapshot,
//       createdAt, items:[{cartItemId, description, quantity, unitPrice,
//       total}], payment:{method, status, paymentId?, pixQrCode?,
//       pixCopyPaste?, pixExpiresAt?, changeFor?, cardLastFour?}}
//     Bloqueado → 400 {error, detail, blocked:[{code, detail}]}.
//   GET /api/orders (JWT) → resumo (OrderSummaryDto): {orderId, number,
//     status, storeId, fulfillment, total, etaMinutes, paymentMethod,
//     paymentStatus, createdAt}.
//   GET /api/orders/{id} (JWT) → pedido completo (OrderDto).
//   Status: "awaiting_payment" (pix/cartão online) ou "confirmed"
//     (pagamento na entrega/retirada).
//   Códigos de bloqueio do preview: "item_unavailable" (86),
//     "price_changed", "out_of_delivery_area", "below_min_order",
//     "address_without_coordinates".

import { ApiError } from './api'
import { clearTokens, getAccessToken, tryRefresh } from './auth'

/** Uma linha de desconto do preview/create (S5 — US-801/802). */
export interface DiscountLine {
  /** "promotion" | "coupon". */
  kind: string
  name: string
  code?: string | null
  amount: number
}

export type Fulfillment = 'delivery' | 'pickup'

export type PaymentMethod = 'pix' | 'card' | 'cash_on_delivery' | 'card_on_delivery'

export type OrderStatus =
  | 'awaiting_payment'
  | 'confirmed'
  | 'preparing'
  | 'ready'
  | 'out_for_delivery'
  | 'delivered'
  | 'picked_up'
  | 'cancelled'
  | string

/** Entrega terceirizada (S4 — US-602): vem de GET /api/orders/{id}/delivery. */
export interface DeliveryInfo {
  partner?: string | null
  trackingCode?: string | null
  status?: string | null
  requestedAt?: string | null
  updatedAt?: string | null
}

export interface CheckoutBlock {
  code: string
  detail?: string
}

export interface PreviewItem {
  cartItemId?: string
  description?: string
  quantity?: number
  unitPrice?: number
  total?: number
}

export interface CheckoutPreview {
  storeId: string
  items: PreviewItem[]
  subtotal: number
  deliveryFee: number
  total: number
  minOrder: number
  minOrderMet: boolean
  etaMinutes: number | null
  etaLabel: string | null
  blocked: CheckoutBlock[]
  canCheckout: boolean
  /**
   * Descontos (S5 — US-801/802): o BFF devolve as linhas aplicadas
   * (promoção e cupom) e os totais. Sem desconto, os campos podem vir
   * zerados/ausentes — o front trata ausência como zero.
   */
  promotionDiscount?: number | null
  couponDiscount?: number | null
  discountTotal?: number | null
  discounts?: DiscountLine[] | null
  /**
   * Resgate de fidelidade (S6 — US-903): valor da pizza grátis, zerado
   * quando não há resgate. O frete continua sendo cobrado.
   */
  loyaltyDiscount?: number | null
}

export interface OrderPayment {
  method: PaymentMethod | string
  status: string
  pixQrCode?: string | null
  pixCopyPaste?: string | null
  pixExpiresAt?: string | null
  changeFor?: number | null
}

export interface Order {
  orderId: string
  number: string | number
  status: OrderStatus
  storeId: string
  fulfillment: Fulfillment
  subtotal: number
  deliveryFee: number
  total: number
  etaMinutes: number | null
  etaLabel?: string | null
  payment: OrderPayment
  items?: PreviewItem[]
  createdAt?: string
  addressId?: string | null
  addressSnapshot?: string | null
  /** Desconto da pizza grátis resgatada (S6 — US-903). */
  loyaltyDiscount?: number | null
  /** Código de retirada de 4 dígitos (S4 — US-603; só p/ retirada). */
  pickupCode?: string | null
  /** Entrega terceirizada (S4 — US-602). */
  delivery?: DeliveryInfo | null
  /** Estorno, quando o pedido foi cancelado (S4 — US-505). */
  refund?: {
    method: string
    status: string
    amount?: number | null
  } | null
  cancelledAt?: string | null
}

/**
 * Resumo da lista (GET /api/orders): o BFF devolve OrderSummaryDto, sem
 * subtotal/frete/itens — o detalhe vem de GET /api/orders/{id}.
 */
export interface OrderSummary {
  orderId: string
  number: string | number
  status: OrderStatus
  storeId: string
  fulfillment: Fulfillment
  total: number
  etaMinutes: number | null
  paymentMethod: string
  paymentStatus: string
  createdAt?: string
}

export interface CheckoutInput {
  fulfillment: Fulfillment
  addressId?: string
  paymentMethod: PaymentMethod
  /** Troco para quanto (dinheiro na entrega), em reais. */
  changeFor?: number
  /** Token do cartão (nunca o número/CVV) — só no create, não no preview. */
  cardToken?: string
  /** Cupom de desconto validado (S5 — US-802). Vai no preview e no create. */
  couponCode?: string
  /**
   * Resgate de fidelidade (S6 — US-903): true usa 10 selos para deixar
   * a pizza grátis. Vai no preview e no create. O BFF bloqueia com
   * `loyalty_not_enough_stamps` / `loyalty_cart_invalid` quando a regra
   * não é cumprida.
   */
  redeemLoyalty?: boolean
}

const DEFAULT_MESSAGES: Record<number, string> = {
  400: 'Dados inválidos. Verifique os campos e tente novamente.',
  401: 'Sua sessão expirou. Faça login novamente.',
  403: 'Você não tem permissão para esta ação.',
  404: 'Pedido não encontrado.',
}

/** Mensagem amigável para cada código de bloqueio do preview (contrato S3). */
export function blockMessage(block: CheckoutBlock): string {
  const detail = block.detail ? ` ${block.detail}` : ''
  switch (block.code) {
    case 'item_unavailable':
      return `Um item do carrinho não está mais disponível.${detail}`
    case 'price_changed':
      return `O preço de um item mudou. Confira o novo total antes de confirmar.${detail}`
    case 'out_of_delivery_area':
      return `O endereço está fora da área de entrega desta loja.${detail}`
    case 'below_min_order':
      return `O pedido está abaixo do valor mínimo.${detail}`
    case 'address_without_coordinates':
      return `O endereço não tem coordenadas para calcular a entrega. Atualize o endereço em "Minha conta".${detail}`
    case 'loyalty_not_enough_stamps':
      return `Você ainda não tem 10 selos para resgatar a pizza grátis.${detail}`
    case 'loyalty_cart_invalid':
      return `O resgate vale para 1 pizza grande (G), de 1 sabor só, com borda de requeijão.${detail}`
    case 'loyalty_coupon_conflict':
    case 'coupon_loyalty_conflict':
      return `O cupom não pode ser combinado com o resgate da pizza grátis. Remova o cupom para usar seus selos.${detail}`
    case 'empty_cart':
      return 'Seu carrinho está vazio.'
    case 'address_required':
      return `Escolha um endereço de entrega.${detail}`
    default:
      return `Não foi possível concluir o checkout (${block.code}).${detail}`
  }
}

/** Rótulo em pt-BR para o status do pedido. */
export function orderStatusLabel(status: OrderStatus): string {
  switch (status) {
    case 'awaiting_payment':
      return 'Aguardando pagamento'
    case 'confirmed':
      return 'Confirmado'
    case 'preparing':
      return 'Em preparo'
    case 'ready':
      return 'Pronto para retirar'
    case 'out_for_delivery':
      return 'Saiu para entrega'
    case 'delivered':
      return 'Entregue'
    case 'picked_up':
      return 'Retirado'
    case 'cancelled':
      return 'Cancelado'
    case 'refunded':
      return 'Cancelado (estornado)'
    default:
      return status
  }
}

/** Rótulo em pt-BR para o método de pagamento. */
export function paymentMethodLabel(method: string): string {
  switch (method) {
    case 'pix':
      return 'Pix'
    case 'card':
      return 'Cartão online'
    case 'cash_on_delivery':
      return 'Dinheiro na entrega'
    case 'card_on_delivery':
      return 'Cartão na maquininha'
    default:
      return method
  }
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
    const raw = body.message ?? body.error ?? body.detail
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

interface RequestOptions {
  method?: string
  body?: unknown
  fetchFn?: typeof fetch
  _retried?: boolean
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
    // Uma tentativa de refresh; se falhar, a sessão acabou.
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

/** Mensagem amigável para erros do checkout, a partir do código ou do status. */
export function friendlyCheckoutError(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.message.includes('item_unavailable')) {
      return 'Um item do carrinho não está mais disponível.'
    }
    if (error.message.includes('below_min_order')) {
      return 'O pedido está abaixo do valor mínimo da loja.'
    }
    if (error.message.includes('out_of_delivery_area')) {
      return 'O endereço está fora da área de entrega desta loja.'
    }
    if (error.message.includes('price_changed')) {
      return 'O preço de um item mudou. Confira o novo total antes de confirmar.'
    }
    if (error.message.includes('loyalty_not_enough_stamps')) {
      return 'Você ainda não tem 10 selos para resgatar a pizza grátis.'
    }
    if (error.message.includes('loyalty_cart_invalid')) {
      return 'O resgate vale para 1 pizza grande (G), de 1 sabor só, com borda de requeijão.'
    }
    if (error.status === 401) return 'Sua sessão expirou. Faça login novamente.'
    if (error.status === 404) return 'Pedido não encontrado.'
    if (error.status === 0) return 'Sem conexão com o servidor. Verifique sua internet e tente novamente.'
    return error.message
  }
  if (error instanceof Error) return error.message
  return 'Não foi possível completar a ação. Tente novamente.'
}

function previewBody(input: CheckoutInput): Record<string, unknown> {
  const body: Record<string, unknown> = {
    fulfillment: input.fulfillment,
    paymentMethod: input.paymentMethod,
  }
  if (input.fulfillment === 'delivery' && input.addressId) body.addressId = input.addressId
  if (input.paymentMethod === 'cash_on_delivery' && input.changeFor !== undefined) {
    body.changeFor = input.changeFor
  }
  // Cupom (S5 — US-802): só vai quando aplicado; sem cupom, nada muda.
  if (input.couponCode) body.couponCode = input.couponCode
  // Resgate de fidelidade (S6 — US-903): só vai quando ativado.
  if (input.redeemLoyalty) body.RedeemLoyalty = true
  return body
}

/** Prévia do checkout: frete, pedido mínimo, ETA e bloqueios (JWT). */
export async function fetchCheckoutPreview(
  input: CheckoutInput,
  fetchFn: typeof fetch = fetch,
): Promise<CheckoutPreview> {
  const preview = await request<CheckoutPreview>('/api/checkout/preview', {
    method: 'POST',
    body: previewBody(input),
    fetchFn,
  })
  if (!Array.isArray(preview.blocked)) {
    throw new ApiError(0, 'Resposta inválida de /api/checkout/preview')
  }
  return preview
}

/** Cria o pedido (JWT). Para cartão online, recebe só o token — nunca dados do cartão. */
export async function createOrder(
  input: CheckoutInput,
  fetchFn: typeof fetch = fetch,
): Promise<Order> {
  const body: Record<string, unknown> = previewBody(input)
  if (input.cardToken) body.cardToken = input.cardToken
  const order = await request<Order>('/api/checkout/orders', {
    method: 'POST',
    body,
    fetchFn,
  })
  if (!order.orderId) throw new ApiError(0, 'Resposta inválida de /api/checkout/orders')
  return order
}

/** Lista os pedidos do usuário (JWT) — resumo, mais recentes primeiro. */
export async function listOrders(fetchFn: typeof fetch = fetch): Promise<OrderSummary[]> {
  const orders = await request<OrderSummary[]>('/api/orders', { fetchFn })
  if (!Array.isArray(orders)) throw new ApiError(0, 'Resposta inválida de /api/orders')
  return orders
}

/** Pedido completo por id (JWT). Fonte de verdade do status do pagamento. */
export async function getOrder(
  orderId: string,
  fetchFn: typeof fetch = fetch,
): Promise<Order> {
  return request<Order>(`/api/orders/${encodeURIComponent(orderId)}`, { fetchFn })
}
