import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  MENU_CACHE_KEY,
  MENU_CACHE_TTL_MS,
  getMenu,
  menuCacheKey,
  readMenuCache,
  writeMenuCache,
} from '../lib/menuCache'
import { DEMO_MENU, type MenuItem } from '../data/menu'

const NETWORK_MENU: MenuItem[] = [
  {
    id: 'quatro-queijos',
    name: 'Quatro Queijos',
    description: 'Mussarela, gorgonzola, parmesão e provolone.',
    price: 64.9,
    category: 'salgada',
  },
]

function mockFetchOk(items: MenuItem[]) {
  return vi.fn().mockResolvedValue(
    new Response(JSON.stringify(items), {
      status: 200,
      headers: { 'Content-Type': 'application/json' },
    }),
  )
}

function mockFetchFail() {
  return vi.fn().mockRejectedValue(new Error('offline'))
}

afterEach(() => {
  localStorage.clear()
  vi.restoreAllMocks()
})

describe('cache do cardápio por loja (stale-while-revalidate)', () => {
  it('busca na rede quando não há cache e salva o resultado na chave da loja', async () => {
    const fetchFn = mockFetchOk(NETWORK_MENU)

    const result = await getMenu('centro', fetchFn as unknown as typeof fetch)

    expect(result.source).toBe('network')
    expect(result.stale).toBe(false)
    expect(result.items).toEqual(NETWORK_MENU)
    expect(fetchFn).toHaveBeenCalledWith('/api/stores/centro/menu')
    expect(readMenuCache('centro')?.items).toEqual(NETWORK_MENU)
    expect(menuCacheKey('centro')).toBe(`${MENU_CACHE_KEY}:centro`)
  })

  it('isola o cache por loja: o cardápio de uma loja não vaza para a outra', async () => {
    const fetchFn = mockFetchOk(NETWORK_MENU)

    await getMenu('centro', fetchFn as unknown as typeof fetch)

    expect(readMenuCache('centro')?.items).toEqual(NETWORK_MENU)
    expect(readMenuCache('bairro')).toBeNull()
  })

  it('devolve o cache quando offline, sem quebrar a home', async () => {
    writeMenuCache('centro', NETWORK_MENU, Date.now())
    const fetchFn = mockFetchFail()

    const result = await getMenu('centro', fetchFn as unknown as typeof fetch)

    expect(result.source).toBe('cache')
    expect(result.items).toEqual(NETWORK_MENU)
  })

  it('marca o cache como stale quando passou do TTL e revalida em segundo plano', async () => {
    const oldSavedAt = Date.now() - MENU_CACHE_TTL_MS - 1000
    writeMenuCache('centro', NETWORK_MENU, oldSavedAt)
    const fetchFn = mockFetchOk(DEMO_MENU)

    const result = await getMenu('centro', fetchFn as unknown as typeof fetch)

    expect(result.source).toBe('cache')
    expect(result.stale).toBe(true)
    expect(result.items).toEqual(NETWORK_MENU)
    // A revalidação em segundo plano atualiza o cache com o cardápio novo.
    await vi.waitFor(() => {
      expect(readMenuCache('centro')?.items).toEqual(DEMO_MENU)
    })
  })

  it('usa o cardápio demo como fallback quando não há cache nem rede', async () => {
    const fetchFn = mockFetchFail()

    const result = await getMenu('centro', fetchFn as unknown as typeof fetch)

    expect(result.source).toBe('fallback')
    expect(result.items).toEqual(DEMO_MENU)
    expect(result.stale).toBe(true)
  })

  it('ignora cache corrompido e busca na rede', async () => {
    localStorage.setItem(menuCacheKey('centro'), 'não é json')
    const fetchFn = mockFetchOk(NETWORK_MENU)

    const result = await getMenu('centro', fetchFn as unknown as typeof fetch)

    expect(result.source).toBe('network')
    expect(result.items).toEqual(NETWORK_MENU)
  })

  it('nunca devolve item pausado (available: false) vindo da rede', async () => {
    const withPaused: MenuItem[] = [
      ...NETWORK_MENU,
      { ...DEMO_MENU[0], available: false },
    ]
    const fetchFn = mockFetchOk(withPaused)

    const result = await getMenu('centro', fetchFn as unknown as typeof fetch)

    expect(result.items).toEqual(NETWORK_MENU)
    expect(readMenuCache('centro')?.items).toEqual(NETWORK_MENU)
  })
})
