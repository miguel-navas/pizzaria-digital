// Cliente tipado da Sprint S6 — US-903 (resgate de fidelidade), US-104
// (LGPD), US-1004 (horário da loja) e US-1005 (relatórios).
//
// Segue o padrão de src/lib/s5.ts (ApiError, fetch injetável para testes,
// Bearer automático com 1 refresh ao 401).
//
// Contrato (programado contra ele; o BFF da S6 o implementa em paralelo):
//   GET /api/loyalty/redeemable?storeId=...
//     → {storeId, flavors: [{menuItemId, name, category, price}]}
//   GET /api/loyalty/redemptions (JWT)
//     → [{id, orderNumber, flavorName, storeId, redeemedAt}]
//   GET /api/loyalty/me (JWT, já existe na S5 — ver src/lib/s5.ts)
//     → {stamps, goal: 10, remaining, progressLabel, stampsList}
//   Checkout preview/create aceitam `RedeemLoyalty=true` (ver
//     src/lib/checkout.ts); o preview devolve `loyaltyDiscount` e pode
//     bloquear com `loyalty_not_enough_stamps` / `loyalty_cart_invalid`.
//   GET /api/account/me/export (JWT) → JSON com os dados da conta.
//   DELETE /api/account/me (JWT) {password} → 204 (conta anonimizada).
//     (O contrato da tarefa não nomeia o endpoint de exclusão; DELETE
//     /api/account/me com a senha no corpo é a rota REST da conta — se o
//     BFF real usar outra rota, ajustar aqui e em deleteAccount.)
//   GET /api/admin/stores/{id}/hours (JWT; admin)
//     → {storeId, isOpen, isPaused, hoursText, hoursJson}
//   PUT /api/admin/stores/{id}/hours (JWT; admin)
//     {isOpen, isPaused, hoursText, hoursJson} → 200 horas salvas.
//   GET /api/admin/reports/summary?storeId&from&to (JWT; admin)
//     → {orders, revenue, averageTicket, avgPrepMinutes,
//          avgDeliveryMinutes, period: {from, to}}
//   GET /api/admin/reports/sales?storeId&from&to (JWT; admin)
//     → {byDay: [{date, orders, revenue}],
//          byFlavor: [{flavor, orders, revenue}],
//          byHour: [{hour, orders}],
//          byStore: [{storeId, orders, revenue}]}
//
// Regras (D1/D2): o front SÓ EXIBE preços e selos — não calcula preço
// nem regra de selo. A elegibilidade do resgate no carrinho é só uma
// pré-checagem de exibição do toggle; quem decide é o BFF (preview
// bloqueia ou o create devolve 400).

import { ApiError } from './api'
import { clearTokens, getAccessToken, tryRefresh } from './auth'
import type { Cart } from './cart'

// Re-exporta o progresso/extrato de fidelidade da S5: a S6 usa os
// mesmos endpoints (GET /api/loyalty/me e /api/loyalty/statement).
export { fetchLoyalty, fetchLoyaltyStatement } from './s5'
export type { LoyaltyProgress, LoyaltyStatement, LoyaltyStamp } from './s5'

// ---------------------------------------------------------------------------
// Tipos — US-903 (resgate)
// ---------------------------------------------------------------------------

/** Um sabor resgatável com selos na loja (tamanho G, em promoção). */
export interface RedeemableFlavor {
  menuItemId: string
  name: string
  category: string
  price: number
}

/** Sabores que podem ser resgatados com 10 selos na loja. */
export interface RedeemableFlavors {
  storeId: string
  flavors: RedeemableFlavor[]
}

/** Uma cortesia já resgatada (histórico). */
export interface LoyaltyRedemption {
  id?: string | null
  orderNumber?: string | number | null
  flavorName?: string | null
  storeId?: string | null
  redeemedAt: string
}

// ---------------------------------------------------------------------------
// Tipos — US-1004 (horário da loja)
// ---------------------------------------------------------------------------

/** Horário de um dia da semana: abertura e fechamento ("18:00"). */
export interface WeekdayHours {
  open: string
  close: string
}

/**
 * Horários por dia da semana. Chaves: "domingo".."sábado"; null = loja
 * fechada naquele dia.
 */
export type StoreHoursJson = Record<string, WeekdayHours | null>

/** Horário da loja (leitura do admin). */
export interface StoreHours {
  storeId?: string | null
  /** Loja aberta (horário de funcionamento) — false = fechada. */
  isOpen?: boolean | null
  /** Loja pausada manualmente pelo admin. */
  isPaused?: boolean | null
  /** Texto de exibição do horário (ex.: "Ter–Dom, 18h às 23h"). */
  hoursText?: string | null
  hoursJson?: StoreHoursJson | null
}

/** Corpo do PUT /api/admin/stores/{id}/hours. */
export interface StoreHoursInput {
  isOpen: boolean
  isPaused: boolean
  hoursText: string
  hoursJson: StoreHoursJson
}

// ---------------------------------------------------------------------------
// Tipos — US-1005 (relatórios)
// ---------------------------------------------------------------------------

export type ReportParams = {
  storeId?: string
  /** Data inicial "YYYY-MM-DD". */
  from?: string
  /** Data final "YYYY-MM-DD". */
  to?: string
}

export interface SalesByDay {
  date: string
  orders: number
  revenue: number
}

export interface SalesByFlavor {
  flavor: string
  orders: number
  revenue: number
}

export interface SalesByHour {
  hour: number
  orders: number
}

export interface SalesByStore {
  storeId: string
  orders: number
  revenue: number
}

export interface SalesReport {
  byDay: SalesByDay[]
  byFlavor: SalesByFlavor[]
  byHour: SalesByHour[]
  byStore: SalesByStore[]
}

export interface ReportsSummary {
  orders: number
  revenue: number
  averageTicket: number
  avgPrepMinutes: number | null
  avgDeliveryMinutes: number | null
  period: { from: string; to: string }
}

// ---------------------------------------------------------------------------
// Rótulos e regras de exibição (pt-BR)
// ---------------------------------------------------------------------------

export const LOYALTY_GOAL = 10

/** Dias da semana na ordem do calendário (domingo a sábado). */
export const WEEKDAYS: { key: string; label: string }[] = [
  { key: 'domingo', label: 'Domingo' },
  { key: 'segunda', label: 'Segunda-feira' },
  { key: 'terca', label: 'Terça-feira' },
  { key: 'quarta', label: 'Quarta-feira' },
  { key: 'quinta', label: 'Quinta-feira' },
  { key: 'sexta', label: 'Sexta-feira' },
  { key: 'sabado', label: 'Sábado' },
]

/** Horário vazio (todos os dias fechados) para inicializar o editor. */
export function emptyHoursJson(): StoreHoursJson {
  const result: StoreHoursJson = {}
  for (const day of WEEKDAYS) result[day.key] = null
  return result
}

/**
 * Pré-checagem de exibição do toggle de resgate (US-903): o carrinho
 * precisa ter EXATAMENTE 1 pizza, tamanho G, 1 único sabor e borda de
 * requeijão. Quem decide o resgate é o BFF — o preview bloqueia
 * (loyalty_cart_invalid) se o carrinho não cumprir a regra.
 */
export function isRedeemEligibleCart(cart: Cart | null | undefined): boolean {
  if (!cart || cart.items.length !== 1) return false
  const item = cart.items[0]
  if (item.kind !== 'pizza') return false
  if (item.quantity !== 1) return false
  if (item.size !== 'G') return false
  if (item.flavorIds.length !== 1) return false
  const crustId = (item.crust ?? '').toLocaleLowerCase('pt-BR')
  const crustName = (item.crustName ?? '').toLocaleLowerCase('pt-BR')
  return crustId === 'requeijao' || crustName.includes('requeij')
}

/** Mensagem amigável para o bloqueio de resgate do BFF (US-903). */
export function loyaltyBlockMessage(code?: string | null, detail?: string | null): string {
  const extra = detail ? ` ${detail}` : ''
  switch (code) {
    case 'loyalty_not_enough_stamps':
      return `Você ainda não tem 10 selos para resgatar a pizza grátis.${extra}`
    case 'loyalty_cart_invalid':
      return `O resgate vale para 1 pizza grande (G), de 1 sabor só, com borda de requeijão.${extra}`
    case 'loyalty_coupon_conflict':
    case 'coupon_loyalty_conflict':
      return `O cupom não pode ser combinado com o resgate da pizza grátis. Remova o cupom para usar seus selos.${extra}`
    default:
      return code
        ? `Não foi possível resgatar a pizza grátis (${code}).${extra}`
        : 'Não foi possível resgatar a pizza grátis.'
  }
}

/** "2026-12-05T20:10:00.000Z" → "05/12/2026". */
export function formatShortDate(at: string): string {
  const date = new Date(at)
  if (Number.isNaN(date.getTime())) return ''
  return date.toLocaleDateString('pt-BR')
}

/**
 * Período padrão dos relatórios: últimos 30 dias (hoje inclusive),
 * em "YYYY-MM-DD" local.
 */
export function defaultReportRange(): { from: string; to: string } {
  const to = new Date()
  const from = new Date(to)
  from.setDate(from.getDate() - 29)
  const format = (date: Date) =>
    `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, '0')}-${String(date.getDate()).padStart(2, '0')}`
  return { from: format(from), to: format(to) }
}

// ---------------------------------------------------------------------------
// Cliente HTTP (mesmo padrão de s5.ts / checkout.ts)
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

/** Mensagem amigável (pt-BR) para erros das telas da S6. */
export function friendlyS6Error(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.message.includes('consent_required')) {
      return 'É necessário concordar com o tratamento dos seus dados pessoais conforme a LGPD.'
    }
    if (error.message.includes('loyalty_not_enough_stamps')) {
      return loyaltyBlockMessage('loyalty_not_enough_stamps')
    }
    if (error.message.includes('loyalty_cart_invalid')) {
      return loyaltyBlockMessage('loyalty_cart_invalid')
    }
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

function buildUrl(path: string, params?: Record<string, string | undefined>): string {
  const search = new URLSearchParams()
  for (const [key, value] of Object.entries(params ?? {})) {
    if (value !== undefined && value !== '') search.set(key, value)
  }
  const query = search.toString()
  return query ? `${path}?${query}` : path
}

// ---------------------------------------------------------------------------
// US-903 — Resgate de fidelidade
// ---------------------------------------------------------------------------

/** Sabores resgatáveis com 10 selos na loja (pizza G em promoção). */
export async function fetchRedeemable(
  storeId: string,
  fetchFn: typeof fetch = fetch,
): Promise<RedeemableFlavors> {
  const result = await request<RedeemableFlavors>(
    buildUrl('/api/loyalty/redeemable', { storeId }),
    { fetchFn },
  )
  if (!Array.isArray(result.flavors)) {
    throw new ApiError(0, 'Resposta inválida de /api/loyalty/redeemable')
  }
  return result
}

/** Cortesias já resgatadas pela conta (mais recentes primeiro). */
export async function fetchRedemptions(
  fetchFn: typeof fetch = fetch,
): Promise<LoyaltyRedemption[]> {
  const list = await request<LoyaltyRedemption[]>('/api/loyalty/redemptions', { fetchFn })
  if (!Array.isArray(list)) {
    throw new ApiError(0, 'Resposta inválida de /api/loyalty/redemptions')
  }
  return list
}

// ---------------------------------------------------------------------------
// US-104 — LGPD
// ---------------------------------------------------------------------------

/**
 * Exporta os dados da conta (GET /api/account/me/export). Devolve o
 * JSON como veio do servidor — o download do arquivo é feito por
 * `downloadJson` no componente.
 */
export async function exportMyData(
  fetchFn: typeof fetch = fetch,
): Promise<unknown> {
  return request<unknown>('/api/account/me/export', { fetchFn })
}

/**
 * Baixa um objeto como arquivo JSON no navegador (usado pela exportação
 * LGPD). Devolve o nome do arquivo criado.
 */
export function downloadJson(data: unknown, filename: string): string {
  const blob = new Blob([JSON.stringify(data, null, 2)], { type: 'application/json' })
  const url = URL.createObjectURL(blob)
  const anchor = document.createElement('a')
  anchor.href = url
  anchor.download = filename
  document.body.appendChild(anchor)
  anchor.click()
  document.body.removeChild(anchor)
  URL.revokeObjectURL(url)
  return filename
}

/**
 * Exclui a conta (LGPD): os dados são anonimizados e a ação não pode ser
 * desfeita. Exige a senha atual como confirmação.
 */
export async function deleteAccount(
  password: string,
  fetchFn: typeof fetch = fetch,
): Promise<void> {
  if (!password) throw new Error('Informe sua senha para confirmar a exclusão da conta.')
  await request<void>('/api/account/me', {
    method: 'DELETE',
    body: { password },
    fetchFn,
  })
}

// ---------------------------------------------------------------------------
// US-1004 — Horário da loja (admin)
// ---------------------------------------------------------------------------

/**
 * Horário atual da loja para o editor do admin. Sem horário cadastrado
 * o BFF pode responder 404 — aqui vira null e o editor usa o texto de
 * horário da loja como ponto de partida.
 */
export async function fetchStoreHours(
  storeId: string,
  fetchFn: typeof fetch = fetch,
): Promise<StoreHours | null> {
  try {
    return await request<StoreHours>(
      `/api/admin/stores/${encodeURIComponent(storeId)}/hours`,
      { fetchFn },
    )
  } catch (error) {
    if (error instanceof ApiError && error.status === 404) return null
    throw error
  }
}

/** Salva o horário da loja (aberto/fechado, pausa, texto e dias). */
export async function updateStoreHours(
  storeId: string,
  input: StoreHoursInput,
  fetchFn: typeof fetch = fetch,
): Promise<StoreHours> {
  return request<StoreHours>(
    `/api/admin/stores/${encodeURIComponent(storeId)}/hours`,
    { method: 'PUT', body: input, fetchFn },
  )
}

// ---------------------------------------------------------------------------
// US-1005 — Relatórios (admin)
// ---------------------------------------------------------------------------

/** Vendas agregadas por dia, sabor, hora e loja. */
export async function getSalesReport(
  params: ReportParams,
  fetchFn: typeof fetch = fetch,
): Promise<SalesReport> {
  const report = await request<SalesReport>(
    buildUrl('/api/admin/reports/sales', params),
    { fetchFn },
  )
  for (const key of ['byDay', 'byFlavor', 'byHour', 'byStore'] as const) {
    if (!Array.isArray(report[key])) {
      throw new ApiError(0, 'Resposta inválida de /api/admin/reports/sales')
    }
  }
  return report
}

/** Resumo do período: pedidos, receita, ticket médio e tempos médios. */
export async function getReportsSummary(
  params: ReportParams,
  fetchFn: typeof fetch = fetch,
): Promise<ReportsSummary> {
  const summary = await request<ReportsSummary>(
    buildUrl('/api/admin/reports/summary', params),
    { fetchFn },
  )
  if (typeof summary.orders !== 'number' || typeof summary.revenue !== 'number') {
    throw new ApiError(0, 'Resposta inválida de /api/admin/reports/summary')
  }
  return summary
}
