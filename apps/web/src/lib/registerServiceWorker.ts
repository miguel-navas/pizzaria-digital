// Registra o service worker do PWA (public/sw.js).
// Em dev (vite dev server) o SW não é registrado: o Vite serve os arquivos
// de src/ via HMR e o SW em public/ não cobre o app shell. O registro só
// acontece em build de produção (npm run build + npm run preview, ou o
// container web), onde o SW é servido da raiz.
export function registerServiceWorker(): void {
  if (!('serviceWorker' in navigator)) return
  if (import.meta.env.DEV) return

  window.addEventListener('load', () => {
    navigator.serviceWorker
      .register('/sw.js')
      .catch((error: unknown) => {
        console.error('Falha ao registrar o service worker:', error)
      })
  })
}
