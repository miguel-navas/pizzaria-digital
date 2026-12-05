import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  ACCESS_TOKEN_KEY,
  changePassword,
  clearTokens,
  confirmPasswordReset,
  createAddress,
  deleteAddress,
  fetchMe,
  getAccessToken,
  getRefreshToken,
  listAddresses,
  login,
  logout,
  register,
  requestPasswordReset,
  setDefaultAddress,
  updateAddress,
  updateProfile,
  type Address,
  type User,
} from '../lib/auth'
import { ApiError } from '../lib/api'

const USER: User = {
  id: 'u-1',
  name: 'Miguel Silva',
  email: 'miguel@exemplo.com',
  phone: '(11) 98765-4321',
  createdAt: '2026-12-05T10:00:00Z',
}

const TOKENS = {
  accessToken: 'access-1',
  refreshToken: 'refresh-1',
  accessExpiresAt: '2026-12-05T11:00:00Z',
}

const TOKENS_2 = {
  accessToken: 'access-2',
  refreshToken: 'refresh-2',
  accessExpiresAt: '2026-12-05T12:00:00Z',
}

const ADDRESS: Address = {
  id: 'a-1',
  label: 'Casa',
  street: 'Rua das Pizzas',
  number: '100',
  complement: null,
  neighborhood: 'Centro',
  city: 'São Paulo',
  state: 'SP',
  zipCode: '01000-000',
  latitude: -23.55,
  longitude: -46.63,
  isDefault: true,
  createdAt: '2026-12-05T10:00:00Z',
}

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

function mockFetch(handler: (url: string, init?: RequestInit) => Response | Promise<Response>) {
  return vi.fn(
    (url: string, init?: RequestInit) => Promise.resolve(handler(url, init)),
  ) as unknown as typeof fetch
}

function bodyOf(call: unknown[]): Record<string, unknown> {
  return JSON.parse(String((call[1] as RequestInit | undefined)?.body ?? '{}')) as Record<
    string,
    unknown
  >
}

beforeEach(() => {
  localStorage.clear()
})

afterEach(() => {
  vi.restoreAllMocks()
})

describe('cliente de conta (S1 — US-101/102/103)', () => {
  it('register cria a conta, salva os tokens e devolve o usuário', async () => {
    const fetchFn = mockFetch((url) => {
      if (url === '/api/account/register') return jsonResponse({ user: USER, ...TOKENS }, 201)
      throw new Error(`URL não mockada: ${url}`)
    })

    const user = await register(
      { name: 'Miguel Silva', email: 'miguel@exemplo.com', phone: '(11) 98765-4321', password: 'senha1234' },
      fetchFn,
    )

    expect(user).toEqual(USER)
    expect(getAccessToken()).toBe('access-1')
    expect(getRefreshToken()).toBe('refresh-1')
    const call = (fetchFn as unknown as ReturnType<typeof vi.fn>).mock.calls[0]
    expect(call[0]).toBe('/api/account/register')
    expect(bodyOf(call)).toEqual({
      name: 'Miguel Silva',
      email: 'miguel@exemplo.com',
      phone: '(11) 98765-4321',
      password: 'senha1234',
    })
  })

  it('register valida nome, e-mail e senha no cliente, sem chamar a API', async () => {
    const fetchFn = mockFetch(() => jsonResponse({}))

    await expect(register({ name: 'M', email: 'a@b.com', password: 'senha1234' }, fetchFn)).rejects.toThrow(/nome/i)
    await expect(
      register({ name: 'Miguel', email: 'nao-e-email', password: 'senha1234' }, fetchFn),
    ).rejects.toThrow(/e-mail válido/i)
    await expect(
      register({ name: 'Miguel', email: 'a@b.com', password: 'curta' }, fetchFn),
    ).rejects.toThrow(/8 caracteres/i)
    expect(fetchFn).not.toHaveBeenCalled()
  })

  it('register com e-mail duplicado vira ApiError 409 com mensagem amigável', async () => {
    const fetchFn = mockFetch(() => jsonResponse({ message: 'E-mail já cadastrado.' }, 409))

    await expect(
      register({ name: 'Miguel', email: 'miguel@exemplo.com', password: 'senha1234' }, fetchFn),
    ).rejects.toMatchObject({ status: 409 })
    await expect(
      register({ name: 'Miguel', email: 'miguel@exemplo.com', password: 'senha1234' }, fetchFn),
    ).rejects.toThrow(/e-mail já cadastrado/i)
    expect(getAccessToken()).toBeNull()
  })

  it('login aceita e-mail ou celular, salva tokens e busca o usuário em /me', async () => {
    const fetchFn = mockFetch((url) => {
      if (url === '/auth/login') return jsonResponse(TOKENS)
      if (url === '/api/account/me') return jsonResponse(USER)
      throw new Error(`URL não mockada: ${url}`)
    })

    const user = await login('miguel@exemplo.com', 'senha1234', fetchFn)

    expect(user).toEqual(USER)
    expect(getAccessToken()).toBe('access-1')
    const loginCall = (fetchFn as unknown as ReturnType<typeof vi.fn>).mock.calls[0]
    expect(loginCall[0]).toBe('/auth/login')
    expect(bodyOf(loginCall)).toEqual({ email: 'miguel@exemplo.com', password: 'senha1234' })
    const meCall = (fetchFn as unknown as ReturnType<typeof vi.fn>).mock.calls[1]
    expect(meCall[0]).toBe('/api/account/me')
    expect((meCall[1] as RequestInit).headers).toMatchObject({
      Authorization: 'Bearer access-1',
    })
  })

  it('login com celular usa o mesmo campo email do contrato', async () => {
    const fetchFn = mockFetch((url) => {
      if (url === '/auth/login') return jsonResponse(TOKENS)
      if (url === '/api/account/me') return jsonResponse(USER)
      throw new Error(`URL não mockada: ${url}`)
    })

    await login('(11) 98765-4321', 'senha1234', fetchFn)

    const loginCall = (fetchFn as unknown as ReturnType<typeof vi.fn>).mock.calls[0]
    expect(bodyOf(loginCall)).toEqual({ email: '(11) 98765-4321', password: 'senha1234' })
  })

  it('login inválido vira ApiError 401', async () => {
    const fetchFn = mockFetch(() => jsonResponse({ message: 'Credenciais inválidas.' }, 401))

    await expect(login('miguel@exemplo.com', 'errada', fetchFn)).rejects.toMatchObject({
      status: 401,
    })
    expect(getAccessToken()).toBeNull()
  })

  it('401 no /me tenta UM refresh e repete a chamada com o token novo', async () => {
    localStorage.setItem(ACCESS_TOKEN_KEY, 'access-expirado')
    localStorage.setItem('pizzaria-digital:auth:refresh-token', 'refresh-1')
    let meCalls = 0
    const fetchFn = mockFetch((url) => {
      if (url === '/api/account/me') {
        meCalls += 1
        return meCalls === 1
          ? jsonResponse({ message: 'Token expirado.' }, 401)
          : jsonResponse(USER)
      }
      if (url === '/auth/refresh') return jsonResponse(TOKENS_2)
      throw new Error(`URL não mockada: ${url}`)
    })

    const user = await fetchMe(fetchFn)

    expect(user).toEqual(USER)
    expect(getAccessToken()).toBe('access-2')
    expect(getRefreshToken()).toBe('refresh-2')
    expect(meCalls).toBe(2)
    const refreshCall = (fetchFn as unknown as ReturnType<typeof vi.fn>).mock.calls.find(
      (call) => call[0] === '/auth/refresh',
    )
    expect(bodyOf(refreshCall as unknown[])).toEqual({ refreshToken: 'refresh-1' })
  })

  it('refresh falho limpa os tokens e devolve 401 de sessão expirada', async () => {
    localStorage.setItem(ACCESS_TOKEN_KEY, 'access-expirado')
    localStorage.setItem('pizzaria-digital:auth:refresh-token', 'refresh-revogado')
    const fetchFn = mockFetch((url) => {
      if (url === '/api/account/me') return jsonResponse({ message: 'Token expirado.' }, 401)
      if (url === '/auth/refresh') return jsonResponse({ message: 'Refresh inválido.' }, 401)
      throw new Error(`URL não mockada: ${url}`)
    })

    await expect(fetchMe(fetchFn)).rejects.toMatchObject({ status: 401 })
    await expect(fetchMe(fetchFn)).rejects.toThrow(/sessão expirou/i)
    expect(getAccessToken()).toBeNull()
    expect(getRefreshToken()).toBeNull()
  })

  it('logout chama /auth/logout e limpa os tokens mesmo se o servidor falhar', async () => {
    localStorage.setItem(ACCESS_TOKEN_KEY, 'access-1')
    localStorage.setItem('pizzaria-digital:auth:refresh-token', 'refresh-1')
    const fetchFn = mockFetch(() => new Response(null, { status: 500 }))

    await logout(fetchFn)

    expect(getAccessToken()).toBeNull()
    expect(getRefreshToken()).toBeNull()
    const call = (fetchFn as unknown as ReturnType<typeof vi.fn>).mock.calls[0]
    expect(call[0]).toBe('/auth/logout')
    expect(bodyOf(call)).toEqual({ refreshToken: 'refresh-1' })
  })

  it('updateProfile envia só os campos informados e valida o nome', async () => {
    const updated = { ...USER, name: 'Miguel Santos' }
    const fetchFn = mockFetch(() => jsonResponse(updated))

    const result = await updateProfile({ name: 'Miguel Santos', phone: '(11) 99999-0000' }, fetchFn)

    expect(result).toEqual(updated)
    const call = (fetchFn as unknown as ReturnType<typeof vi.fn>).mock.calls[0]
    expect(call[0]).toBe('/api/account/me')
    expect((call[1] as RequestInit).method).toBe('PUT')
    expect(bodyOf(call)).toEqual({ name: 'Miguel Santos', phone: '(11) 99999-0000' })
    await expect(updateProfile({ name: 'M' }, fetchFn)).rejects.toThrow(/nome/i)
  })

  it('changePassword exige senha nova com 8+ caracteres e chama o endpoint', async () => {
    const fetchFn = mockFetch(() => jsonResponse({}))

    await changePassword('senha1234', 'novaSenha9', fetchFn)
    const call = (fetchFn as unknown as ReturnType<typeof vi.fn>).mock.calls[0]
    expect(call[0]).toBe('/api/account/password-change')
    expect(bodyOf(call)).toEqual({ currentPassword: 'senha1234', newPassword: 'novaSenha9' })
    await expect(changePassword('senha1234', 'curta', fetchFn)).rejects.toThrow(/8 caracteres/i)
  })

  it('requestPasswordReset devolve o devResetToken quando a API o inclui', async () => {
    const fetchFn = mockFetch(() =>
      jsonResponse({ message: 'Se existir uma conta...', devResetToken: 'ABC123' }),
    )

    const result = await requestPasswordReset('miguel@exemplo.com', fetchFn)

    expect(result.devResetToken).toBe('ABC123')
    const call = (fetchFn as unknown as ReturnType<typeof vi.fn>).mock.calls[0]
    expect(call[0]).toBe('/api/account/password-reset/request')
    expect(bodyOf(call)).toEqual({ email: 'miguel@exemplo.com' })
  })

  it('confirmPasswordReset valida token e senha e chama o endpoint', async () => {
    const fetchFn = mockFetch(() => jsonResponse({}))

    await confirmPasswordReset('miguel@exemplo.com', 'ABC123', 'novaSenha9', fetchFn)
    const call = (fetchFn as unknown as ReturnType<typeof vi.fn>).mock.calls[0]
    expect(call[0]).toBe('/api/account/password-reset/confirm')
    expect(bodyOf(call)).toEqual({
      email: 'miguel@exemplo.com',
      token: 'ABC123',
      newPassword: 'novaSenha9',
    })
    await expect(
      confirmPasswordReset('miguel@exemplo.com', '', 'novaSenha9', fetchFn),
    ).rejects.toThrow(/código/i)
  })

  it('endereços: lista, cria, atualiza, exclui e define padrão nas rotas do contrato', async () => {
    localStorage.setItem(ACCESS_TOKEN_KEY, 'access-1')
    const fetchFn = mockFetch((url, init) => {
      const method = init?.method ?? 'GET'
      if (url === '/api/account/addresses' && method === 'GET') return jsonResponse([ADDRESS])
      if (url === '/api/account/addresses' && method === 'POST') return jsonResponse(ADDRESS, 201)
      if (url === '/api/account/addresses/a-1' && method === 'PUT') return jsonResponse(ADDRESS)
      if (url === '/api/account/addresses/a-1' && method === 'DELETE')
        return new Response(null, { status: 204 })
      if (url === '/api/account/addresses/a-1/default' && method === 'POST')
        return jsonResponse(ADDRESS)
      throw new Error(`URL não mockada: ${url} ${method}`)
    })

    expect(await listAddresses(fetchFn)).toEqual([ADDRESS])
    const input = {
      label: 'Casa',
      street: 'Rua das Pizzas',
      number: '100',
      neighborhood: 'Centro',
      city: 'São Paulo',
      state: 'SP',
      zipCode: '01000-000',
      latitude: -23.55,
      longitude: -46.63,
    }
    expect(await createAddress(input, fetchFn)).toEqual(ADDRESS)
    expect(await updateAddress('a-1', input, fetchFn)).toEqual(ADDRESS)
    await deleteAddress('a-1', fetchFn)
    expect(await setDefaultAddress('a-1', fetchFn)).toEqual(ADDRESS)

    const calls = (fetchFn as unknown as ReturnType<typeof vi.fn>).mock.calls
    expect(calls.map((call) => `${(call[1] as RequestInit | undefined)?.method ?? 'GET'} ${call[0]}`)).toEqual([
      'GET /api/account/addresses',
      'POST /api/account/addresses',
      'PUT /api/account/addresses/a-1',
      'DELETE /api/account/addresses/a-1',
      'POST /api/account/addresses/a-1/default',
    ])
    // Todas as chamadas de endereço enviam o Bearer.
    for (const call of calls) {
      expect((call[1] as RequestInit).headers).toMatchObject({
        Authorization: expect.stringMatching(/^Bearer /),
      })
    }
  })

  it('erro de rede vira ApiError', async () => {
    const fetchFn = vi.fn().mockRejectedValue(new Error('offline')) as unknown as typeof fetch

    await expect(fetchMe(fetchFn)).rejects.toBeInstanceOf(ApiError)
    await expect(listAddresses(fetchFn)).rejects.toBeInstanceOf(ApiError)
  })

  it('clearTokens remove os dois tokens', () => {
    localStorage.setItem(ACCESS_TOKEN_KEY, 'a')
    localStorage.setItem('pizzaria-digital:auth:refresh-token', 'r')
    clearTokens()
    expect(getAccessToken()).toBeNull()
    expect(getRefreshToken()).toBeNull()
  })
})
