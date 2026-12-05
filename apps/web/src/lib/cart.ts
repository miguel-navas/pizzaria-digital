// Cliente tipado do carrinho e do montador (Sprint S2 — US-301/302/303/304/401).
//
// Segue o padrão de src/lib/api.ts e src/lib/auth.ts (ApiError, fetch
// injetável para testes, Bearer automático com 1 refresh ao 401).
//
// Contrato (programado contra ele; o BFF da S2 o implementa em paralelo):
//   GET  /api/stores/{storeId}/builder — público
//     → {storeId, sizes:[{id:"P"|"M"|"G", slices, serves, factor}],
//          doughs:["tradicional","fina","integral"],
//          crusts:[{id, name, surchargeBySize:{P,M,G}}],
//          extras:[{id, name, price}],
//          products:[{id, name, description, price, kind, available}]}
//     Sabores e preços base (preço M) vêm de GET /api/stores/{id}/menu.
//   GET    /api/cart — JWT → {storeId|null, items:[CartItem], subtotal, total}
//   POST   /api/cart/items — JWT, 201. Pizza: {storeId, kind:"pizza",
//     flavorIds, size, dough?, crust?, extraIds?, removedIngredients?,
//     notes?, quantity?}; produto: {storeId, kind:"product", productId,
//     quantity?}. Erros: 400 item_unavailable / store_mismatch / validação,
//     401 sem JWT, 404 loja inexistente.
//   PUT    /api/cart/items/{itemId} — JWT, {quantity} (1–20)
//   DELETE /api/cart/items/{itemId} — JWT
//   DELETE /api/cart — JWT (204)
//   POST   /api/cart/sync — JWT, {storeId, items:[...sem preços...]}
//     → {cart, skipped:[{index, reason}]}
//   POST   /api/cart/validate — JWT
//     → {subtotal, total, items, divergences:[]}
//
// Preço exibido no montador é ESTIMATIVA local (mesma fórmula do servidor,
// só para exibição ao vivo); o preço que vale é o devolvido pelo servidor
// ao adicionar — o carrinho SEMPRE exibe os totais do servidor, nunca o
// cálculo local. Meio a meio = maior valor entre os sabores (D1).

import { ApiError } from './api'
import { clearTokens, getAccessToken, tryRefresh } from './auth'

export type PizzaSizeId = 'P' | 'M' | 'G'

export interface PizzaSize {
  id: PizzaSizeId
  slices: number
  serves: string
  factor: number
}

export interface CrustOption {
  id: string
  name: string
  surchargeBySize: Record<string, number>
}

export interface ExtraOption {
  id: string
  name: string
  price: number
}

export interface BuilderProduct {
  id: string
  name: string
  description: string
  price: number
  kind: string
  available: boolean
}

export interface BuilderOptions {
  storeId: string
  sizes: PizzaSize[]
  doughs: string[]
  crusts: CrustOption[]
  extras: ExtraOption[]
  products: BuilderProduct[]
}

export type CartItem =
  | {
      id: string
      kind: 'pizza'
      quantity: number
      unitPrice: number
      lineTotal: number
      flavorIds: string[]
      flavorNames: string[]
      size: string
      dough?: string | null
      crust?: string | null
      crustName?: string | null
      extraIds: string[]
      removedIngredients: string[]
      notes?: string | null
    }
  | {
      id: string
      kind: 'product'
      quantity: number
      unitPrice: number
      lineTotal: number
      productId: string
      productName: string
    }

export interface Cart {
  storeId: string | null
  items: CartItem[]
  subtotal: number
  total: number
}

export interface CartValidation {
  subtotal: number
  total: number
  items: CartItem[]
  divergences: unknown[]
}

export interface SyncResult {
  cart: Cart
  skipped: { index: number; reason: string }[]
}

export interface AddPizzaInput {
  kind: 'pizza'
  storeId: string
  flavorIds: string[]
  size: string
  dough?: string
  crust?: string
  extraIds?: string[]
  removedIngredients?: string[]
  notes?: string
  quantity?: number
}

export interface AddProductInput {
  kind: 'product'
  storeId: string
  productId: string
  quantity?: number
}

const DEFAULT_MESSAGES: Record<number, string> = {
  400: 'Dados inválidos. Verifique os campos e tente novamente.',
  401: 'Sua sessão expirou. Faça login novamente.',
  403: 'Você não tem permissão para esta ação.',
  404: 'Loja não encontrada.',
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
    // O código de erro do contrato (ex.: store_mismatch, item_unavailable)
    // vai junto da mensagem para o front decidir a mensagem amigável.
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
  /** Envia o access token e tenta um refresh automático ao receber 401. */
  auth?: boolean
  fetchFn?: typeof fetch
  _retried?: boolean
}

async function request<T>(url: string, options: RequestOptions = {}): Promise<T> {
  const fetchFn = options.fetchFn ?? fetch
  const headers: Record<string, string> = { 'Content-Type': 'application/json' }
  if (options.auth) {
    const token = getAccessToken()
    if (token) headers.Authorization = `Bearer ${token}`
  }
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
  if (res.status === 401 && options.auth && !options._retried) {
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

/**
 * Mensagem amigável para erros do carrinho, a partir do código do contrato
 * (store_mismatch / item_unavailable) ou do status HTTP.
 */
export function friendlyCartError(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.message.includes('store_mismatch')) {
      return 'Seu carrinho pertence a outra loja. Esvazie o carrinho ou volte para a loja do carrinho para adicionar este item.'
    }
    if (error.message.includes('item_unavailable')) {
      return 'Este item não está disponível no momento.'
    }
    if (error.status === 401) return 'Sua sessão expirou. Faça login novamente.'
    if (error.status === 404) return 'Loja não encontrada.'
    if (error.status === 0) return 'Sem conexão com o servidor. Verifique sua internet e tente novamente.'
    return error.message
  }
  if (error instanceof Error) return error.message
  return 'Não foi possível completar a ação. Tente novamente.'
}

/** Opções do montador da loja (tamanhos, massas, bordas, adicionais, produtos). */
export async function fetchBuilderOptions(
  storeId: string,
  fetchFn: typeof fetch = fetch,
): Promise<BuilderOptions> {
  const options = await request<BuilderOptions>(
    `/api/stores/${encodeURIComponent(storeId)}/builder`,
    { fetchFn },
  )
  if (!Array.isArray(options.sizes) || !Array.isArray(options.crusts)) {
    throw new ApiError(0, 'Resposta inválida do montador')
  }
  return options
}

/**
 * Fallback offline do montador, com os dados do contrato da S2.
 * Usado só quando o BFF não responde (o cardápio demo segue o mesmo
 * padrão da S1). Os adicionais das bordas (P 6 / M 8 / G 10, iguais para
 * as 4 bordas) foram confirmados no código do backend da S2
 * (PizzaPricing.Crusts, lido sem alterar); a API continua sendo a fonte
 * da verdade quando está no ar, e o preço final sempre vem do servidor.
 */
export function fallbackBuilderOptions(storeId: string): BuilderOptions {
  const crust = (id: string, name: string): CrustOption => ({
    id,
    name,
    surchargeBySize: { P: 6, M: 8, G: 10 },
  })
  return {
    storeId,
    sizes: [
      { id: 'P', slices: 4, serves: '1–2 pessoas', factor: 0.8 },
      { id: 'M', slices: 6, serves: '2–3 pessoas', factor: 1.0 },
      { id: 'G', slices: 8, serves: '3–5 pessoas', factor: 1.25 },
    ],
    doughs: ['tradicional', 'fina', 'integral'],
    crusts: [
      crust('requeijao', 'Requeijão'),
      crust('catupiry', 'Catupiry'),
      crust('cheddar', 'Cheddar'),
      crust('chocolate', 'Chocolate'),
    ],
    extras: [
      { id: 'mussarela-extra', name: 'Mussarela extra', price: 8 },
      { id: 'calabresa-extra', name: 'Calabresa extra', price: 8 },
      { id: 'bacon', name: 'Bacon', price: 9 },
      { id: 'cebola', name: 'Cebola', price: 3 },
      { id: 'milho', name: 'Milho', price: 4 },
      { id: 'azeitona', name: 'Azeitona', price: 5 },
    ],
    products: [
      { id: 'refrigerante-lata', name: 'Refrigerante lata', description: '', price: 6, kind: 'bebida', available: true },
      { id: 'refrigerante-600ml', name: 'Refrigerante 600 ml', description: '', price: 8, kind: 'bebida', available: true },
      { id: 'refrigerante-1-5l', name: 'Refrigerante 1,5 L', description: '', price: 12, kind: 'bebida', available: true },
      { id: 'refrigerante-2l', name: 'Refrigerante 2 L', description: '', price: 14, kind: 'bebida', available: true },
      { id: 'suco-natural', name: 'Suco natural', description: '', price: 9, kind: 'bebida', available: true },
      { id: 'agua', name: 'Água', description: '', price: 4, kind: 'bebida', available: true },
      { id: 'cerveja', name: 'Cerveja', description: '', price: 8, kind: 'bebida', available: true },
      { id: 'bruschetta', name: 'Bruschetta', description: '', price: 15, kind: 'entrada', available: true },
      { id: 'petit-gateau', name: 'Petit gâteau', description: '', price: 16, kind: 'sobremesa', available: true },
    ],
  }
}

/**
 * Arredonda para o múltiplo de R$ 0,50 mais próximo (meio vai p/ cima) —
 * mesma regra do servidor (PizzaPricing.RoundToNearestHalf).
 */
export function roundToNearestHalf(value: number): number {
  return Math.round(value * 2) / 2
}

/**
 * Estimativa local do preço de uma pizza (só exibição ao vivo).
 * Espelha a fórmula do servidor: cada sabor no tamanho (preço M × fator;
 * M é exato — o Price do cardápio JÁ é o preço M — e só P/G são arredondados
 * p/ R$ 0,50), meio a meio = maior valor entre os sabores (D1); soma o
 * adicional da borda (por tamanho) e os adicionais; multiplica pela
 * quantidade. O preço que vale é o do servidor ao adicionar.
 */
export function estimatePizzaPrice(
  flavorPrices: number[],
  size: PizzaSize,
  options: { crust?: CrustOption | null; extras?: ExtraOption[]; quantity?: number } = {},
): number {
  if (flavorPrices.length === 0) return 0
  const base = Math.max(
    ...flavorPrices.map((price) =>
      size.factor === 1 ? price : roundToNearestHalf(price * size.factor),
    ),
  )
  const crustSurcharge = options.crust?.surchargeBySize[size.id] ?? 0
  const extrasTotal = (options.extras ?? []).reduce((sum, extra) => sum + extra.price, 0)
  const unit = base + crustSurcharge + extrasTotal
  const total = unit * (options.quantity ?? 1)
  return Math.round(total * 100) / 100
}

/** Carrinho do servidor (JWT). */
export async function getCart(fetchFn: typeof fetch = fetch): Promise<Cart> {
  const cart = await request<Cart>('/api/cart', { auth: true, fetchFn })
  if (!Array.isArray(cart.items)) throw new ApiError(0, 'Resposta inválida de /api/cart')
  return cart
}

/** Adiciona uma pizza ou um produto ao carrinho do servidor (JWT). */
export async function addItem(
  input: AddPizzaInput | AddProductInput,
  fetchFn: typeof fetch = fetch,
): Promise<Cart> {
  if (input.kind === 'pizza' && input.flavorIds.length === 0) {
    throw new Error('Escolha ao menos um sabor.')
  }
  if (input.kind === 'pizza' && input.flavorIds.length > 2) {
    throw new Error('Escolha no máximo dois sabores (meio a meio).')
  }
  const body: Record<string, unknown> = { ...input }
  if (input.kind === 'pizza') {
    if (!input.dough) delete body.dough
    if (!input.crust) delete body.crust
    if (!input.extraIds?.length) delete body.extraIds
    if (!input.removedIngredients?.length) delete body.removedIngredients
    if (!input.notes?.trim()) delete body.notes
    if (!input.quantity || input.quantity < 1) delete body.quantity
  } else if (!input.quantity || input.quantity < 1) {
    delete body.quantity
  }
  return request<Cart>('/api/cart/items', { method: 'POST', body, auth: true, fetchFn })
}

/** Altera a quantidade de um item do carrinho (1–20). */
export async function updateQuantity(
  itemId: string,
  quantity: number,
  fetchFn: typeof fetch = fetch,
): Promise<Cart> {
  if (!Number.isInteger(quantity) || quantity < 1 || quantity > 20) {
    throw new Error('A quantidade precisa estar entre 1 e 20.')
  }
  return request<Cart>(`/api/cart/items/${encodeURIComponent(itemId)}`, {
    method: 'PUT',
    body: { quantity },
    auth: true,
    fetchFn,
  })
}

/** Remove um item do carrinho. */
export async function removeItem(
  itemId: string,
  fetchFn: typeof fetch = fetch,
): Promise<Cart> {
  return request<Cart>(`/api/cart/items/${encodeURIComponent(itemId)}`, {
    method: 'DELETE',
    auth: true,
    fetchFn,
  })
}

/** Esvazia o carrinho do servidor. */
export async function clearCart(fetchFn: typeof fetch = fetch): Promise<void> {
  await request<void>('/api/cart', { method: 'DELETE', auth: true, fetchFn })
}

/**
 * Sincroniza o carrinho de convidado com o servidor (JWT).
 * Os itens vão SEM preços — só a configuração. Itens pulados voltam em
 * `skipped` com o motivo.
 */
export async function syncCart(
  storeId: string,
  items: GuestCartItem[],
  fetchFn: typeof fetch = fetch,
): Promise<SyncResult> {
  const result = await request<SyncResult>('/api/cart/sync', {
    method: 'POST',
    body: { storeId, items },
    auth: true,
    fetchFn,
  })
  if (!result.cart || !Array.isArray(result.cart.items) || !Array.isArray(result.skipped)) {
    throw new ApiError(0, 'Resposta inválida de /api/cart/sync')
  }
  return result
}

/** Revalida os totais do carrinho no servidor. */
export async function validateCart(fetchFn: typeof fetch = fetch): Promise<CartValidation> {
  const result = await request<CartValidation>('/api/cart/validate', {
    method: 'POST',
    auth: true,
    fetchFn,
  })
  if (!Array.isArray(result.items) || !Array.isArray(result.divergences)) {
    throw new ApiError(0, 'Resposta inválida de /api/cart/validate')
  }
  return result
}

// ---------------------------------------------------------------------------
// Carrinho de convidado (localStorage) — S2
//
// Sem login, o carrinho vive no aparelho. Os itens guardam SÓ a
// configuração (sabores, tamanho, massa, borda, extras, remoções,
// observações, quantidade) — NUNCA preços. Ao logar, o App sincroniza
// via POST /api/cart/sync e esvazia o armazenamento local.
// ---------------------------------------------------------------------------

export const GUEST_CART_KEY = 'pizzaria-digital:cart:guest:v1'

/** Item de convidado: a configuração, sem preço. */
export type GuestCartItem =
  | {
      kind: 'pizza'
      storeId: string
      flavorIds: string[]
      size: string
      dough?: string
      crust?: string
      extraIds: string[]
      removedIngredients: string[]
      notes?: string
      quantity: number
    }
  | {
      kind: 'product'
      storeId: string
      productId: string
      quantity: number
    }

export function loadGuestCart(): GuestCartItem[] {
  try {
    const raw = localStorage.getItem(GUEST_CART_KEY)
    if (!raw) return []
    const parsed = JSON.parse(raw) as unknown
    if (!Array.isArray(parsed)) return []
    return parsed.filter(
      (item): item is GuestCartItem =>
        typeof item === 'object' &&
        item !== null &&
        (item as GuestCartItem).kind !== undefined &&
        typeof (item as GuestCartItem).storeId === 'string' &&
        typeof (item as GuestCartItem).quantity === 'number',
    )
  } catch {
    return []
  }
}

export function saveGuestCart(items: GuestCartItem[]): void {
  try {
    localStorage.setItem(GUEST_CART_KEY, JSON.stringify(items))
  } catch {
    // Armazenamento indisponível: o carrinho vale só até recarregar a página.
  }
}

export function clearGuestCart(): void {
  try {
    localStorage.removeItem(GUEST_CART_KEY)
  } catch {
    // Nada a fazer se o armazenamento estiver indisponível.
  }
}

export function guestCartItemCount(items: GuestCartItem[]): number {
  return items.reduce((sum, item) => sum + item.quantity, 0)
}

function sameGuestItem(a: GuestCartItem, b: GuestCartItem): boolean {
  if (a.kind !== b.kind) return false
  if (a.kind === 'product' && b.kind === 'product') return a.productId === b.productId
  if (a.kind === 'pizza' && b.kind === 'pizza') {
    return (
      a.flavorIds.join(',') === b.flavorIds.join(',') &&
      a.size === b.size &&
      (a.dough ?? '') === (b.dough ?? '') &&
      (a.crust ?? '') === (b.crust ?? '') &&
      a.extraIds.join(',') === b.extraIds.join(',') &&
      a.removedIngredients.join(',') === b.removedIngredients.join(',') &&
      (a.notes ?? '') === (b.notes ?? '')
    )
  }
  return false
}

/**
 * Adiciona um item ao carrinho de convidado (mescla com um item idêntico,
 * somando a quantidade). O carrinho de convidado é de UMA loja: adicionar
 * item de outra loja lança Error (o App mostra o aviso de loja).
 */
export function addGuestItem(item: GuestCartItem): GuestCartItem[] {
  const items = loadGuestCart()
  const otherStore = items.find((existing) => existing.storeId !== item.storeId)
  if (otherStore) {
    throw new Error(
      'Seu carrinho pertence a outra loja. Esvazie o carrinho ou volte para a loja do carrinho para adicionar este item.',
    )
  }
  const existing = items.find((candidate) => sameGuestItem(candidate, item))
  if (existing) {
    existing.quantity = Math.min(20, existing.quantity + item.quantity)
  } else {
    items.push(item)
  }
  saveGuestCart(items)
  return items
}

export function updateGuestQuantity(index: number, quantity: number): GuestCartItem[] {
  if (!Number.isInteger(quantity) || quantity < 1 || quantity > 20) {
    throw new Error('A quantidade precisa estar entre 1 e 20.')
  }
  const items = loadGuestCart()
  if (index < 0 || index >= items.length) throw new Error('Item não encontrado no carrinho.')
  items[index].quantity = quantity
  saveGuestCart(items)
  return items
}

export function removeGuestItem(index: number): GuestCartItem[] {
  const items = loadGuestCart()
  if (index < 0 || index >= items.length) throw new Error('Item não encontrado no carrinho.')
  items.splice(index, 1)
  saveGuestCart(items)
  return items
}
