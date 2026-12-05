// Cache do cardápio (stale-while-revalidate) em localStorage, por loja (S1).
//
// Estratégia (espelha a do service worker em public/sw.js, que faz o mesmo
// para /api/stores/*/menu no nível de rede):
//   1. Se há cache fresco (dentro do TTL), devolve o cache e revalida em
//      segundo plano.
//   2. Se há cache vencido, devolve o cache marcado como stale e revalida.
//   3. Se não há cache, busca na rede; em caso de falha, usa o cardápio demo
//      como fallback offline.
//
// Na S1 o endpoint é /api/stores/{storeId}/menu (somente itens disponíveis;
// item pausado não vem na resposta). Cada loja tem sua própria chave de
// cache, para trocar de loja não mostrar o cardápio da outra.

import { DEMO_MENU, type MenuItem } from '../data/menu'

export const MENU_CACHE_KEY = 'pizzaria-digital:menu:v1'
export const MENU_CACHE_TTL_MS = 10 * 60 * 1000 // 10 minutos

export type MenuSource = 'network' | 'cache' | 'fallback'

export interface MenuResult {
  items: MenuItem[]
  source: MenuSource
  stale: boolean
}

interface CachedMenu {
  items: MenuItem[]
  savedAt: number
}

export function menuCacheKey(storeId: string): string {
  return `${MENU_CACHE_KEY}:${storeId}`
}

export function readMenuCache(storeId: string): CachedMenu | null {
  try {
    const raw = localStorage.getItem(menuCacheKey(storeId))
    if (!raw) return null
    const parsed = JSON.parse(raw) as CachedMenu
    if (!Array.isArray(parsed.items) || typeof parsed.savedAt !== 'number') {
      return null
    }
    return parsed
  } catch {
    return null
  }
}

export function writeMenuCache(storeId: string, items: MenuItem[], now = Date.now()): void {
  try {
    const payload: CachedMenu = { items, savedAt: now }
    localStorage.setItem(menuCacheKey(storeId), JSON.stringify(payload))
  } catch {
    // Armazenamento indisponível (ex.: modo privado): segue sem cache.
  }
}

export function isCacheStale(cached: CachedMenu, now = Date.now()): boolean {
  return now - cached.savedAt > MENU_CACHE_TTL_MS
}

export async function getMenu(
  storeId: string,
  fetchFn: typeof fetch = fetch,
  now = Date.now(),
): Promise<MenuResult> {
  const cached = readMenuCache(storeId)

  const revalidate = async (): Promise<void> => {
    try {
      const res = await fetchFn(`/api/stores/${encodeURIComponent(storeId)}/menu`)
      if (!res.ok) return
      const items = (await res.json()) as MenuItem[]
      if (Array.isArray(items)) {
        writeMenuCache(storeId, items.filter((item) => item.available !== false))
      }
    } catch {
      // Offline: o cache existente continua valendo.
    }
  }

  if (cached) {
    const stale = isCacheStale(cached, now)
    // Revalida em segundo plano; não bloqueia a resposta.
    void revalidate()
    return { items: cached.items, source: 'cache', stale }
  }

  try {
    const res = await fetchFn(`/api/stores/${encodeURIComponent(storeId)}/menu`)
    if (!res.ok) throw new Error(`HTTP ${res.status}`)
    const items = (await res.json()) as MenuItem[]
    if (!Array.isArray(items)) throw new Error('Resposta inválida do cardápio')
    const available = items.filter((item) => item.available !== false)
    writeMenuCache(storeId, available, now)
    return { items: available, source: 'network', stale: false }
  } catch {
    return { items: DEMO_MENU, source: 'fallback', stale: true }
  }
}
