// Service worker do PWA — Pizzaria Digital (Sprint S0, atualizado na S1).
//
// Estratégias de cache:
//   - App shell (/, /index.html e assets estáticos): cache-first.
//     Na instalação, o shell é pré-cacheado; nas requisições, serve do
//     cache e atualiza o cache em segundo plano.
//   - Cardápio (/api/menu, legado da S0, e /api/stores/*/menu da S1):
//     stale-while-revalidate. Responde imediatamente com o cache (se
//     existir) e revalida na rede; sem cache e sem rede, responde 503 e a
//     aplicação usa o cardápio demo de fallback (src/lib/menuCache.ts).
//   - Demais requisições: network-first com fallback ao cache.
//
// Versionar CACHE_NAME a cada mudança de shell força a atualização.

const CACHE_NAME = 'pizzaria-digital-v2'
const APP_SHELL = ['/', '/index.html', '/manifest.webmanifest', '/favicon.svg']

self.addEventListener('install', (event) => {
  event.waitUntil(
    caches
      .open(CACHE_NAME)
      .then((cache) => cache.addAll(APP_SHELL))
      .then(() => self.skipWaiting()),
  )
})

self.addEventListener('activate', (event) => {
  event.waitUntil(
    caches
      .keys()
      .then((keys) =>
        Promise.all(
          keys.filter((key) => key !== CACHE_NAME).map((key) => caches.delete(key)),
        ),
      )
      .then(() => self.clients.claim()),
  )
})

function isMenuRequest(url) {
  // S0: /api/menu (legado) · S1: /api/stores/{id}/menu (por loja).
  return url.pathname === '/api/menu' || /^\/api\/stores\/[^/]+\/menu$/.test(url.pathname)
}

function isAppShellRequest(request, url) {
  return (
    request.mode === 'navigate' ||
    APP_SHELL.includes(url.pathname) ||
    url.pathname.startsWith('/assets/')
  )
}

self.addEventListener('fetch', (event) => {
  const { request } = event
  if (request.method !== 'GET') return

  const url = new URL(request.url)
  if (url.origin !== self.location.origin) return

  // Cardápio: stale-while-revalidate.
  if (isMenuRequest(url)) {
    event.respondWith(
      caches.open(CACHE_NAME).then(async (cache) => {
        const cached = await cache.match(request)
        const network = fetch(request)
          .then((response) => {
            if (response.ok) cache.put(request, response.clone())
            return response
          })
          .catch(() => undefined)
        if (cached) {
          // Responde do cache e revalida em segundo plano.
          event.waitUntil(network)
          return cached
        }
        const response = await network
        return response ?? new Response('Cardápio indisponível offline', { status: 503 })
      }),
    )
    return
  }

  // App shell: cache-first.
  if (isAppShellRequest(request, url)) {
    event.respondWith(
      caches.match(request).then((cached) => {
        const network = fetch(request).then((response) => {
          if (response.ok) {
            caches.open(CACHE_NAME).then((cache) => cache.put(request, response.clone()))
          }
          return response
        })
        return cached ?? network
      }),
    )
    return
  }

  // Demais: network-first com fallback ao cache.
  event.respondWith(
    fetch(request)
      .then((response) => {
        if (response.ok) {
          const copy = response.clone()
          caches.open(CACHE_NAME).then((cache) => cache.put(request, copy))
        }
        return response
      })
      .catch(() => caches.match(request)),
  )
})
