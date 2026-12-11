import react from '@vitejs/plugin-react'  
import { defineConfig } from 'vite'  
  
// https://vite.dev/config/  
export default defineConfig({  
  plugins: [react()],  
  server: {  
    // Tunel localtunnel do frontend (dev): libera *.loca.lt, senao o Vite  
    // devolve 403 'Blocked request' para o host publico do tunel.  
    allowedHosts: ['.loca.lt'],  
    proxy: {  
      // Em dev, /api vai para o BFF (mesmo papel do proxy do nginx em producao).  
      '/api': 'http://bff:5000',  
      // /auth (login/refresh/logout, rotas S0 sem prefixo /api) tambem.  
      '/auth': 'http://bff:5000',  
    },  
  },  
})  
