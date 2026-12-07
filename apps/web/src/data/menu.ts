// Dados de demonstração da Sprint S0, mantidos na S1 como fallback offline.
// O cardápio e as lojas reais vêm da API do BFF (/api/stores/*) a partir da
// S1; estes dados só alimentam a home quando a rede falha (ver src/lib/api.ts
// e src/lib/menuCache.ts).
//
// NÃO inventar sabores/preços: só as 3 pizzas abaixo, com os preços do PRD.

export type StoreStatus = 'Aberta' | 'Fechada'
export type MenuCategory = 'salgada' | 'doce' | 'vegetariana'

export interface Store {
  id: string
  name: string
  address: string
  hours: string
  status?: StoreStatus
  latitude?: number
  longitude?: number
  /** Distância em km até o usuário; null quando a localização não foi informada. */
  distanceKm?: number | null
  /**
   * Horário da loja (S6 — US-1004): pausada manualmente, aberta agora,
   * horários por dia da semana, tamanho da fila e pico de movimento.
   * Ausentes, o front usa `status`/`hours` como antes.
   */
  isPaused?: boolean | null
  openNow?: boolean | null
  hoursJson?: Record<string, { open: string; close: string } | null> | null
  queueLength?: number | null
  peak?: boolean | null
}

export interface MenuItem {
  id: string
  name: string
  description: string
  price: number
  category: MenuCategory
  ingredients?: string[]
  /** Item pausado ("86") não vem na resposta do BFF; false aqui é defesa extra. */
  available?: boolean
  /**
   * Promoção ativa (S5 — US-801): preço original, preço promocional
   * (null sem promoção) e o nome da promoção. `price` continua sendo o
   * preço vigente — quando há promoção, é o promocional.
   */
  originalPrice?: number | null
  promotionalPrice?: number | null
  promotionName?: string | null
}

export const STORES: Store[] = [
  {
    id: 'centro',
    name: 'Pizzaria Digital — Centro',
    address: 'Rua das Pizzas, 100 — Centro',
    hours: 'Ter–Dom, 18h às 23h',
    status: 'Aberta',
  },
  {
    id: 'bairro',
    name: 'Pizzaria Digital — Bairro Alto',
    address: 'Av. do Forno, 450 — Bairro Alto',
    hours: 'Ter–Dom, 18h às 23h',
    status: 'Aberta',
  },
]

export const DEMO_MENU: MenuItem[] = [
  {
    id: 'margherita',
    name: 'Margherita',
    description: 'Molho de tomate, mussarela, manjericão fresco e azeite.',
    price: 49.9,
    category: 'vegetariana',
    ingredients: ['molho de tomate', 'mussarela', 'manjericão', 'azeite'],
    available: true,
  },
  {
    id: 'calabresa',
    name: 'Calabresa',
    description: 'Calabresa, cebola, mussarela e orégano.',
    price: 54.9,
    category: 'salgada',
    ingredients: ['calabresa', 'cebola', 'mussarela', 'orégano'],
    available: true,
  },
  {
    id: 'chocolate-morango',
    name: 'Chocolate com Morango',
    description: 'Chocolate ao leite, morangos frescos e granulado.',
    price: 59.9,
    category: 'doce',
    ingredients: ['chocolate ao leite', 'morango', 'granulado'],
    available: true,
  },
]

export const MENU_CATEGORIES: MenuCategory[] = ['salgada', 'doce', 'vegetariana']

export function formatPrice(value: number): string {
  return value.toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' })
}

export function formatDistance(distanceKm: number | null | undefined): string | null {
  if (distanceKm === null || distanceKm === undefined) return null
  return `${distanceKm.toLocaleString('pt-BR', { maximumFractionDigits: 1 })} km`
}
