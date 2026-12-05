// Cliente tipado da API do BFF (Sprint S1 — loja e catálogo).
//
// Base '' (mesma origem): em produção o nginx faz proxy de /api/ para o
// bff; em dev o Vite faz proxy de /api para http://localhost:5276
// (ver vite.config.ts).
//
// Contrato (programado contra ele; o BFF da S1 o implementa em paralelo):
//   GET /api/stores?lat=&lng=
//     → [{id, name, address, hours, status ("Aberta"|"Fechada"),
//          latitude, longitude, distanceKm|null}]
//     Ordenado por distância quando lat/lng são informados.
//   GET /api/stores/{id}/home
//     → {store, promotions:[], categories:["salgada","doce","vegetariana"],
//          stamps:{current:0, goal:10}, lastOrder:null}
//   GET /api/stores/{id}/menu?category=&q=
//     → [{id, name, description, price, category, available:true,
//          ingredients:[...]}] — somente itens disponíveis; item pausado
//     ("86") NÃO vem na resposta.
//   POST /api/stores/{id}/menu/{itemId}/availability — mecanismo de pausa
//     do admin (S4); NÃO usado no front do cliente, por isso não há
//     função para ele aqui.

import type { MenuCategory, MenuItem, Store } from '../data/menu'

export interface Promotion {
  id: string
  title: string
  description?: string
}

export interface StoreHome {
  store: Store
  promotions: Promotion[]
  categories: MenuCategory[]
  stamps: { current: number; goal: number }
  lastOrder: unknown
}

export interface MenuFilters {
  category?: MenuCategory
  q?: string
}

export class ApiError extends Error {
  readonly status: number

  constructor(status: number, message: string) {
    super(message)
    this.name = 'ApiError'
    this.status = status
  }
}

async function fetchJson<T>(url: string, fetchFn: typeof fetch = fetch): Promise<T> {
  let res: Response
  try {
    res = await fetchFn(url)
  } catch (error) {
    throw new ApiError(0, `Falha de rede ao acessar ${url}: ${(error as Error).message}`)
  }
  if (!res.ok) {
    throw new ApiError(res.status, `A API respondeu ${res.status} em ${url}`)
  }
  return (await res.json()) as T
}

function buildUrl(path: string, params?: Record<string, string | undefined>): string {
  const search = new URLSearchParams()
  for (const [key, value] of Object.entries(params ?? {})) {
    if (value !== undefined && value !== '') search.set(key, value)
  }
  const query = search.toString()
  return query ? `${path}?${query}` : path
}

/** Lista as lojas da rede; com lat/lng, ordenada por distância. */
export async function fetchStores(
  lat?: number,
  lng?: number,
  fetchFn: typeof fetch = fetch,
): Promise<Store[]> {
  const url = buildUrl('/api/stores', {
    lat: lat !== undefined ? String(lat) : undefined,
    lng: lng !== undefined ? String(lng) : undefined,
  })
  const stores = await fetchJson<Store[]>(url, fetchFn)
  if (!Array.isArray(stores)) throw new ApiError(0, 'Resposta inválida de /api/stores')
  return stores
}

/** Home da loja: promoções, categorias, selos e último pedido, em uma chamada. */
export async function fetchStoreHome(
  storeId: string,
  fetchFn: typeof fetch = fetch,
): Promise<StoreHome> {
  return fetchJson<StoreHome>(`/api/stores/${encodeURIComponent(storeId)}/home`, fetchFn)
}

/**
 * Cardápio da loja, já filtrado pelo servidor (categoria e/ou busca).
 * Defesa extra: itens com available === false nunca são devolvidos, mesmo
 * que o backend um dia os inclua — item pausado ("86") some do cardápio.
 */
export async function fetchMenu(
  storeId: string,
  filters: MenuFilters = {},
  fetchFn: typeof fetch = fetch,
): Promise<MenuItem[]> {
  const url = buildUrl(`/api/stores/${encodeURIComponent(storeId)}/menu`, {
    category: filters.category,
    q: filters.q,
  })
  const items = await fetchJson<MenuItem[]>(url, fetchFn)
  if (!Array.isArray(items)) throw new ApiError(0, 'Resposta inválida do cardápio')
  return items.filter((item) => item.available !== false)
}
