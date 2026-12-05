import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  server: {
    proxy: {
      // Em dev, /api vai para o BFF (mesmo papel do proxy do nginx em produção).
      '/api': 'http://localhost:5276',
      // /auth (login/refresh/logout, rotas S0 sem prefixo /api) também.
      '/auth': 'http://localhost:5276',
    },
  },
})
