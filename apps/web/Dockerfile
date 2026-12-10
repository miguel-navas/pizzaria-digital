# syntax=docker/dockerfile:1

# ---- build ----
FROM node:24-alpine AS build
WORKDIR /app
COPY package.json package-lock.json ./
RUN npm ci
COPY . .
# Public key do Mercado Pago (Vite): embutida no bundle em build time.
# Sem ela o front roda em modo fake (token de demonstração). É pública
# por design — nunca coloque access token ou segredo aqui.
ARG VITE_MERCADOPAGO_PUBLIC_KEY
RUN npm run build

# ---- runtime ----
FROM nginx:1.27-alpine AS runtime
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /app/dist /usr/share/nginx/html
EXPOSE 80
CMD ["nginx", "-g", "daemon off;"]
