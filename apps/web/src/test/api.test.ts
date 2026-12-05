import { afterEach, describe, expect, it, vi } from 'vitest'
import { ApiError, fetchMenu, fetchStoreHome, fetchStores } from '../lib/api'
import type { MenuItem, Store } from '../data/menu'

const STORES: Store[] = [
  {
    id: 'bairro',
    name: 'Pizzaria Digital — Bairro Alto',
    address: 'Av. do Forno, 450 — Bairro Alto',
    hours: 'Ter–Dom, 18h às 23h',
    status: 'Aberta',
    latitude: -23.56,
    longitude: -46.66,
    distanceKm: 1.2,
  },
  {
    id: 'centro',
    name: 'Pizzaria Digital — Centro',
    address: 'Rua das Pizzas, 100 — Centro',
    hours: 'Ter–Dom, 18h às 23h',
    status: 'Fechada',
    latitude: -23.55,
    longitude: -46.63,
    distanceKm: 3.4,
  },
]

const MENU: MenuItem[] = [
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

function mockFetchJson(body: unknown, status = 200) {
  return vi.fn().mockResolvedValue(
    new Response(JSON.stringify(body), {
      status,
      headers: { 'Content-Type': 'application/json' },
    }),
  ) as unknown as typeof fetch
}

afterEach(() => {
  vi.restoreAllMocks()
})

describe('cliente da API do BFF (S1)', () => {
  it('fetchStores lista as lojas, sem query quando não há localização', async () => {
    const fetchFn = mockFetchJson(STORES)

    const result = await fetchStores(undefined, undefined, fetchFn)

    expect(result).toEqual(STORES)
    expect(fetchFn).toHaveBeenCalledWith('/api/stores')
  })

  it('fetchStores ordena por distância quando lat/lng são informados', async () => {
    const fetchFn = mockFetchJson(STORES)

    const result = await fetchStores(-23.56, -46.66, fetchFn)

    expect(result[0].id).toBe('bairro')
    expect(result[0].distanceKm).toBe(1.2)
    const url = (fetchFn as unknown as ReturnType<typeof vi.fn>).mock.calls[0][0] as string
    expect(url).toContain('/api/stores?')
    expect(url).toContain('lat=-23.56')
    expect(url).toContain('lng=-46.66')
  })

  it('fetchStoreHome devolve promoções, categorias, selos e último pedido', async () => {
    const home = {
      store: STORES[0],
      promotions: [],
      categories: ['salgada', 'doce', 'vegetariana'],
      stamps: { current: 0, goal: 10 },
      lastOrder: null,
    }
    const fetchFn = mockFetchJson(home)

    const result = await fetchStoreHome('bairro', fetchFn)

    expect(fetchFn).toHaveBeenCalledWith('/api/stores/bairro/home')
    expect(result.promotions).toEqual([])
    expect(result.categories).toEqual(['salgada', 'doce', 'vegetariana'])
    expect(result.stamps).toEqual({ current: 0, goal: 10 })
    expect(result.lastOrder).toBeNull()
  })

  it('fetchMenu passa categoria e busca como query e devolve só itens disponíveis', async () => {
    const withPaused: MenuItem[] = [
      ...MENU,
      {
        id: 'pausada',
        name: 'Pausada',
        description: 'Item pausado (86).',
        price: 10,
        category: 'salgada',
        available: false,
      },
    ]
    const fetchFn = mockFetchJson(withPaused)

    const result = await fetchMenu('centro', { category: 'doce', q: 'morango' }, fetchFn)

    const url = (fetchFn as unknown as ReturnType<typeof vi.fn>).mock.calls[0][0] as string
    expect(url).toBe('/api/stores/centro/menu?category=doce&q=morango')
    // O item pausado nunca chega ao cardápio, mesmo que venha na resposta.
    expect(result.map((item) => item.id)).not.toContain('pausada')
    expect(result).toHaveLength(3)
  })

  it('fetchMenu sem filtros chama o endpoint base do cardápio da loja', async () => {
    const fetchFn = mockFetchJson(MENU)

    const result = await fetchMenu('centro', {}, fetchFn)

    expect(fetchFn).toHaveBeenCalledWith('/api/stores/centro/menu')
    expect(result).toEqual(MENU)
  })

  it('erro HTTP vira ApiError com o status', async () => {
    const fetchFn = mockFetchJson({ error: 'não encontrado' }, 404)

    await expect(fetchStores(undefined, undefined, fetchFn)).rejects.toMatchObject({
      status: 404,
    })
    await expect(fetchStores(undefined, undefined, fetchFn)).rejects.toBeInstanceOf(ApiError)
  })

  it('erro de rede vira ApiError', async () => {
    const fetchFn = vi.fn().mockRejectedValue(new Error('offline')) as unknown as typeof fetch

    await expect(fetchStores(undefined, undefined, fetchFn)).rejects.toBeInstanceOf(ApiError)
    await expect(fetchMenu('centro', {}, fetchFn)).rejects.toBeInstanceOf(ApiError)
    await expect(fetchStoreHome('centro', fetchFn)).rejects.toBeInstanceOf(ApiError)
  })
})
