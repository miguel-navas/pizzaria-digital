// Cliente tipado da conta do cliente (Sprint S1 — US-101/102/103).
//
// Segue o padrão de src/lib/api.ts (ApiError, fetch injetável para testes).
// Tokens (access + refresh) ficam em localStorage; toda chamada com
// auth=true envia `Authorization: Bearer <accessToken>` e, ao receber 401,
// tenta UM refresh automático antes de desistir.
//
// Contrato (programado contra ele; o BFF da S1 o implementa em paralelo):
//   POST /api/account/register {name, email, phone?, password}
//     → 201 {user, accessToken, refreshToken, accessExpiresAt}; e-mail
//     duplicado → 409. Validação: nome ≥ 2, e-mail válido, senha ≥ 8.
//   POST /auth/login {email, password} → 200 {accessToken, refreshToken,
//     accessExpiresAt}; o campo `email` aceita e-mail OU celular;
//     inválido → 401. (Rota S0, sem prefixo /api.)
//   POST /auth/refresh {refreshToken} → 200 novos tokens.
//   POST /auth/logout {refreshToken} (JWT) → 204.
//   GET  /api/account/me (JWT) → {id, name, email, phone, createdAt}
//   PUT  /api/account/me (JWT) {name?, phone?} → usuário atualizado.
//   POST /api/account/password-change (JWT) {currentPassword, newPassword}
//     → 200; senha atual errada → 400.
//   POST /api/account/password-reset/request {email}
//     → sempre 200 {message}; em Development a resposta inclui
//     `devResetToken` (código de demonstração, nunca fingir envio de e-mail).
//   POST /api/account/password-reset/confirm {email, token, newPassword}
//     → 200; inválido/expirado → 400.
//   Endereços (JWT): GET /api/account/addresses → [...];
//     POST → 201; PUT /api/account/addresses/{id} → 200; DELETE → 204;
//     POST /api/account/addresses/{id}/default → 200.
//   Google login: NÃO existe e NÃO é oferecido aqui.

import { ApiError } from './api'

export interface User {
  id: string
  name: string
  email: string
  phone: string | null
  createdAt: string
  /**
   * CPF do titular (US-102; o BFF o devolve em /api/account/me quando
   * informado). O checkout usa-o como identificação do pagador na
   * tokenização do cartão (MercadoPago.js) — sem ele o token é criado
   * só com o nome do titular.
   */
  cpf?: string | null
  /**
   * Papel (S4 — US-1002), quando o BFF o devolver em /api/account/me:
   * "network_admin" (admin da rede, vê todas as lojas) ou "store_admin"
   * (admin de uma loja, com `storeId`). O BFF da S1 não devolve estes
   * campos — sem eles, o front mostra o seletor de lojas e o servidor
   * continua sendo a fonte de verdade da autorização.
   */
  role?: string | null
  /** Loja do admin da loja (só quando role === "store_admin"). */
  storeId?: string | null
}

export interface AuthTokens {
  accessToken: string
  refreshToken: string
  accessExpiresAt: string
}

export interface RegisterResponse extends AuthTokens {
  user: User
}

export interface Address {
  id: string
  label: string
  street: string
  number: string
  complement: string | null
  neighborhood: string
  city: string
  state: string
  zipCode: string
  latitude: number | null
  longitude: number | null
  isDefault: boolean
  createdAt: string
}

export interface AddressInput {
  label: string
  street: string
  number: string
  complement?: string
  neighborhood: string
  city: string
  state: string
  zipCode: string
  latitude?: number | null
  longitude?: number | null
}

export interface PasswordResetRequestResponse {
  message: string
  devResetToken?: string
}

export const ACCESS_TOKEN_KEY = 'pizzaria-digital:auth:access-token'
export const REFRESH_TOKEN_KEY = 'pizzaria-digital:auth:refresh-token'

export function getAccessToken(): string | null {
  try {
    return localStorage.getItem(ACCESS_TOKEN_KEY)
  } catch {
    return null
  }
}

export function getRefreshToken(): string | null {
  try {
    return localStorage.getItem(REFRESH_TOKEN_KEY)
  } catch {
    return null
  }
}

export function saveTokens(tokens: AuthTokens): void {
  try {
    localStorage.setItem(ACCESS_TOKEN_KEY, tokens.accessToken)
    localStorage.setItem(REFRESH_TOKEN_KEY, tokens.refreshToken)
  } catch {
    // Armazenamento indisponível: a sessão vale só até recarregar a página.
  }
}

export function clearTokens(): void {
  try {
    localStorage.removeItem(ACCESS_TOKEN_KEY)
    localStorage.removeItem(REFRESH_TOKEN_KEY)
  } catch {
    // Nada a fazer se o armazenamento estiver indisponível.
  }
}

export function isLoggedIn(): boolean {
  return getAccessToken() !== null
}

const DEFAULT_MESSAGES: Record<number, string> = {
  400: 'Dados inválidos. Verifique os campos e tente novamente.',
  401: 'E-mail, celular ou senha inválidos.',
  403: 'Você não tem permissão para esta ação.',
  404: 'Não encontrado.',
  409: 'Já existe uma conta com este e-mail.',
}

async function toApiError(res: Response, url: string): Promise<ApiError> {
  let detail: string | undefined
  try {
    const body = (await res.json()) as { message?: unknown; error?: unknown; detail?: unknown }
    const raw = body.message ?? body.error ?? body.detail
    if (typeof raw === 'string' && raw.trim() !== '') detail = raw
  } catch {
    // Corpo sem JSON: usa a mensagem padrão do status.
  }
  return new ApiError(
    res.status,
    detail ?? DEFAULT_MESSAGES[res.status] ?? `A API respondeu ${res.status} em ${url}`,
  )
}

interface RequestOptions {
  method?: string
  body?: unknown
  /** Envia o access token e tenta um refresh automático ao receber 401. */
  auth?: boolean
  fetchFn?: typeof fetch
  _retried?: boolean
}

async function request<T>(url: string, options: RequestOptions = {}): Promise<T> {
  const fetchFn = options.fetchFn ?? fetch
  const headers: Record<string, string> = { 'Content-Type': 'application/json' }
  if (options.auth) {
    const token = getAccessToken()
    if (token) headers.Authorization = `Bearer ${token}`
  }
  let res: Response
  try {
    res = await fetchFn(url, {
      method: options.method ?? 'GET',
      headers,
      body: options.body !== undefined ? JSON.stringify(options.body) : undefined,
    })
  } catch (error) {
    throw new ApiError(0, `Falha de rede ao acessar ${url}: ${(error as Error).message}`)
  }
  if (res.status === 401 && options.auth && !options._retried) {
    // Uma tentativa de refresh; se falhar, a sessão acabou.
    if (await tryRefresh(fetchFn)) {
      return request<T>(url, { ...options, _retried: true })
    }
    clearTokens()
    throw new ApiError(401, 'Sua sessão expirou. Faça login novamente.')
  }
  if (!res.ok) throw await toApiError(res, url)
  if (res.status === 204) return undefined as T
  return (await res.json()) as T
}

/** Troca o refresh token por tokens novos; false se o refresh falhou. */
export async function tryRefresh(fetchFn: typeof fetch): Promise<boolean> {
  const refreshToken = getRefreshToken()
  if (!refreshToken) return false
  try {
    const res = await fetchFn('/auth/refresh', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ refreshToken }),
    })
    if (!res.ok) return false
    const tokens = (await res.json()) as AuthTokens
    if (!tokens.accessToken || !tokens.refreshToken) return false
    saveTokens(tokens)
    return true
  } catch {
    return false
  }
}

export function isValidEmail(email: string): boolean {
  return /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email.trim())
}

export interface RegisterInput {
  name: string
  email: string
  phone?: string
  password: string
  /** Consentimento LGPD (S6 — US-104): obrigatório no cadastro. */
  consent?: boolean
}

/** Cadastro (US-101). Valida no cliente e salva os tokens da resposta. */
export async function register(
  input: RegisterInput,
  fetchFn: typeof fetch = fetch,
): Promise<User> {
  const name = input.name.trim()
  const email = input.email.trim()
  if (name.length < 2) throw new Error('Informe seu nome (mínimo de 2 letras).')
  if (!isValidEmail(email)) throw new Error('Informe um e-mail válido.')
  if (input.password.length < 8) throw new Error('A senha precisa ter no mínimo 8 caracteres.')
  const body: Record<string, string | boolean> = { name, email, password: input.password }
  const phone = input.phone?.trim()
  if (phone) body.phone = phone
  // LGPD (S6 — US-104): o consentimento vai no cadastro; sem ele o BFF
  // devolve 400 consent_required.
  if (input.consent !== undefined) body.consent = input.consent
  const result = await request<RegisterResponse>('/api/account/register', {
    method: 'POST',
    body,
    fetchFn,
  })
  saveTokens(result)
  return result.user
}

/**
 * Login (US-101). O campo `email` aceita e-mail OU celular, como no
 * contrato do BFF. Devolve o usuário (buscado em /api/account/me).
 */
export async function login(
  emailOrPhone: string,
  password: string,
  fetchFn: typeof fetch = fetch,
): Promise<User> {
  const login = emailOrPhone.trim()
  if (!login) throw new Error('Informe seu e-mail ou celular.')
  if (!password) throw new Error('Informe sua senha.')
  const tokens = await request<AuthTokens>('/auth/login', {
    method: 'POST',
    body: { email: login, password },
    fetchFn,
  })
  saveTokens(tokens)
  try {
    return await fetchMe(fetchFn)
  } catch {
    // Login válido, mas /me falhou: mantém os tokens e devolve o mínimo.
    return { id: '', name: '', email: login, phone: null, createdAt: '' }
  }
}

/** Encerra a sessão no servidor (best effort) e limpa os tokens locais. */
export async function logout(fetchFn: typeof fetch = fetch): Promise<void> {
  const refreshToken = getRefreshToken()
  try {
    if (refreshToken) {
      await request<void>('/auth/logout', {
        method: 'POST',
        body: { refreshToken },
        auth: true,
        fetchFn,
      })
    }
  } catch {
    // Logout local vale mesmo que o servidor não responda.
  } finally {
    clearTokens()
  }
}

/** Dados da conta logada (US-102). */
export async function fetchMe(fetchFn: typeof fetch = fetch): Promise<User> {
  return request<User>('/api/account/me', { auth: true, fetchFn })
}

/** Atualiza nome e/ou celular do perfil (US-102). */
export async function updateProfile(
  input: { name?: string; phone?: string },
  fetchFn: typeof fetch = fetch,
): Promise<User> {
  const body: Record<string, string> = {}
  if (input.name !== undefined) {
    const name = input.name.trim()
    if (name.length < 2) throw new Error('Informe seu nome (mínimo de 2 letras).')
    body.name = name
  }
  if (input.phone !== undefined) body.phone = input.phone.trim()
  return request<User>('/api/account/me', { method: 'PUT', body, auth: true, fetchFn })
}

/** Troca a senha da conta logada (US-102). */
export async function changePassword(
  currentPassword: string,
  newPassword: string,
  fetchFn: typeof fetch = fetch,
): Promise<void> {
  if (!currentPassword) throw new Error('Informe sua senha atual.')
  if (newPassword.length < 8) throw new Error('A nova senha precisa ter no mínimo 8 caracteres.')
  await request<void>('/api/account/password-change', {
    method: 'POST',
    body: { currentPassword, newPassword },
    auth: true,
    fetchFn,
  })
}

/**
 * Pede a recuperação de senha (US-102). Sempre 200 no servidor — a
 * resposta nunca revela se o e-mail existe. Em Development pode vir
 * `devResetToken` (código de demonstração).
 */
export async function requestPasswordReset(
  email: string,
  fetchFn: typeof fetch = fetch,
): Promise<PasswordResetRequestResponse> {
  const trimmed = email.trim()
  if (!isValidEmail(trimmed)) throw new Error('Informe um e-mail válido.')
  return request<PasswordResetRequestResponse>('/api/account/password-reset/request', {
    method: 'POST',
    body: { email: trimmed },
    fetchFn,
  })
}

/** Confirma a recuperação com o token e a nova senha (US-102). */
export async function confirmPasswordReset(
  email: string,
  token: string,
  newPassword: string,
  fetchFn: typeof fetch = fetch,
): Promise<void> {
  if (!isValidEmail(email.trim())) throw new Error('Informe um e-mail válido.')
  if (!token.trim()) throw new Error('Informe o código recebido.')
  if (newPassword.length < 8) throw new Error('A nova senha precisa ter no mínimo 8 caracteres.')
  await request<void>('/api/account/password-reset/confirm', {
    method: 'POST',
    body: { email: email.trim(), token: token.trim(), newPassword },
    fetchFn,
  })
}

/** Lista os endereços da conta (US-103). */
export async function listAddresses(fetchFn: typeof fetch = fetch): Promise<Address[]> {
  const addresses = await request<Address[]>('/api/account/addresses', { auth: true, fetchFn })
  if (!Array.isArray(addresses)) throw new ApiError(0, 'Resposta inválida de /api/account/addresses')
  return addresses
}

/** Cria um endereço (US-103). */
export async function createAddress(
  input: AddressInput,
  fetchFn: typeof fetch = fetch,
): Promise<Address> {
  return request<Address>('/api/account/addresses', {
    method: 'POST',
    body: input,
    auth: true,
    fetchFn,
  })
}

/** Atualiza um endereço (US-103). */
export async function updateAddress(
  id: string,
  input: AddressInput,
  fetchFn: typeof fetch = fetch,
): Promise<Address> {
  return request<Address>(`/api/account/addresses/${encodeURIComponent(id)}`, {
    method: 'PUT',
    body: input,
    auth: true,
    fetchFn,
  })
}

/** Exclui um endereço (US-103). */
export async function deleteAddress(id: string, fetchFn: typeof fetch = fetch): Promise<void> {
  await request<void>(`/api/account/addresses/${encodeURIComponent(id)}`, {
    method: 'DELETE',
    auth: true,
    fetchFn,
  })
}

/** Define o endereço padrão (US-103). */
export async function setDefaultAddress(id: string, fetchFn: typeof fetch = fetch): Promise<Address> {
  return request<Address>(`/api/account/addresses/${encodeURIComponent(id)}/default`, {
    method: 'POST',
    auth: true,
    fetchFn,
  })
}
