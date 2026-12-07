import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import App from '../App'
import { DEMO_MENU, type MenuItem, type Store } from '../data/menu'
import type { Address, User } from '../lib/auth'

const BFF_STORE: Store = {
  id: 'centro',
  name: 'Pizzaria Digital — Centro',
  address: 'Rua das Pizzas, 100 — Centro',
  hours: 'Ter–Dom, 18h às 23h',
  status: 'Aberta',
  latitude: -23.55,
  longitude: -46.63,
  distanceKm: 3.4,
}

const BFF_MENU: MenuItem[] = [...DEMO_MENU]

let currentUser: User
let addresses: Address[]

function resetAccountState() {
  currentUser = {
    id: 'u-1',
    name: 'Miguel Silva',
    email: 'miguel@exemplo.com',
    phone: '(11) 98765-4321',
    createdAt: '2026-12-05T10:00:00Z',
  }
  addresses = [
    {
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
    },
    {
      id: 'a-2',
      label: 'Trabalho',
      street: 'Av. do Forno',
      number: '450',
      complement: 'Sala 3',
      neighborhood: 'Bairro Alto',
      city: 'São Paulo',
      state: 'SP',
      zipCode: '02000-000',
      latitude: null,
      longitude: null,
      isDefault: false,
      createdAt: '2026-12-05T10:00:00Z',
    },
  ]
}

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

/** Mock do fetch roteando loja/catálogo (S1) + conta (US-101/102/103). */
function mockBffFetch() {
  return vi.fn(async (url: string, init?: RequestInit) => {
    const method = init?.method ?? 'GET'
    const body = init?.body ? (JSON.parse(String(init.body)) as Record<string, unknown>) : {}
    if (url === '/api/stores') return jsonResponse([BFF_STORE])
    const homeMatch = url.match(/^\/api\/stores\/([^/]+)\/home$/)
    if (homeMatch) {
      return jsonResponse({
        store: BFF_STORE,
        promotions: [],
        categories: ['salgada', 'doce', 'vegetariana'],
        stamps: { current: 0, goal: 10 },
        lastOrder: null,
      })
    }
    const menuMatch = url.match(/^\/api\/stores\/([^/]+)\/menu/)
    if (menuMatch) return jsonResponse(BFF_MENU)
    if (url === '/api/account/register' && method === 'POST') {
      if (body.email === 'duplicado@exemplo.com') {
        return jsonResponse({ message: 'Já existe uma conta com este e-mail.' }, 409)
      }
      currentUser = {
        id: 'u-2',
        name: String(body.name ?? ''),
        email: String(body.email ?? ''),
        phone: (body.phone as string | undefined) ?? null,
        createdAt: '2026-12-05T10:00:00Z',
      }
      return jsonResponse(
        { user: currentUser, accessToken: 'access-1', refreshToken: 'refresh-1', accessExpiresAt: 'x' },
        201,
      )
    }
    if (url === '/auth/login' && method === 'POST') {
      if (body.password !== 'senha1234') {
        return jsonResponse({ message: 'E-mail, celular ou senha inválidos.' }, 401)
      }
      return jsonResponse({ accessToken: 'access-1', refreshToken: 'refresh-1', accessExpiresAt: 'x' })
    }
    if (url === '/api/account/me' && method === 'GET') return jsonResponse(currentUser)
    if (url === '/api/account/me' && method === 'PUT') {
      currentUser = {
        ...currentUser,
        name: String(body.name ?? currentUser.name),
        phone: String(body.phone ?? currentUser.phone ?? ''),
      }
      return jsonResponse(currentUser)
    }
    if (url === '/api/account/password-change' && method === 'POST') {
      if (body.currentPassword !== 'senha1234') {
        return jsonResponse({ message: 'Senha atual incorreta.' }, 400)
      }
      return jsonResponse({})
    }
    if (url === '/api/account/password-reset/request' && method === 'POST') {
      return jsonResponse({ message: 'Código enviado.', devResetToken: 'DEV-123456' })
    }
    if (url === '/api/account/password-reset/confirm' && method === 'POST') {
      if (body.token !== 'DEV-123456') {
        return jsonResponse({ message: 'Código inválido ou expirado.' }, 400)
      }
      return jsonResponse({})
    }
    if (url === '/api/account/addresses' && method === 'GET') return jsonResponse(addresses)
    if (url === '/api/account/addresses' && method === 'POST') {
      const created: Address = {
        id: `a-${addresses.length + 1}`,
        label: String(body.label ?? ''),
        street: String(body.street ?? ''),
        number: String(body.number ?? ''),
        complement: (body.complement as string | null) ?? null,
        neighborhood: String(body.neighborhood ?? ''),
        city: String(body.city ?? ''),
        state: String(body.state ?? ''),
        zipCode: String(body.zipCode ?? ''),
        latitude: (body.latitude as number | null) ?? null,
        longitude: (body.longitude as number | null) ?? null,
        isDefault: false,
        createdAt: '2026-12-05T10:00:00Z',
      }
      addresses.push(created)
      return jsonResponse(created, 201)
    }
    const addressMatch = url.match(/^\/api\/account\/addresses\/([^/]+)$/)
    if (addressMatch && method === 'PUT') {
      const found = addresses.find((a) => a.id === addressMatch[1])
      if (!found) return jsonResponse({ message: 'Não encontrado.' }, 404)
      Object.assign(found, body)
      return jsonResponse(found)
    }
    if (addressMatch && method === 'DELETE') {
      addresses = addresses.filter((a) => a.id !== addressMatch[1])
      return new Response(null, { status: 204 })
    }
    const defaultMatch = url.match(/^\/api\/account\/addresses\/([^/]+)\/default$/)
    if (defaultMatch && method === 'POST') {
      const found = addresses.find((a) => a.id === defaultMatch[1])
      if (!found) return jsonResponse({ message: 'Não encontrado.' }, 404)
      addresses = addresses.map((a) => ({ ...a, isDefault: a.id === found.id }))
      return jsonResponse({ ...found, isDefault: true })
    }
    if (url === '/auth/logout' && method === 'POST') {
      return new Response(null, { status: 204 })
    }
    throw new Error(`URL não mockada: ${method} ${url}`)
  }) as unknown as typeof fetch
}

async function loginAs(user: ReturnType<typeof userEvent.setup>) {
  await user.click(screen.getByRole('button', { name: 'Entrar' }))
  const loginSection = screen.getByLabelText('Entrar na conta')
  await user.type(within(loginSection).getByLabelText('E-mail ou celular'), 'miguel@exemplo.com')
  await user.type(within(loginSection).getByLabelText('Senha'), 'senha1234')
  await user.click(within(loginSection).getByRole('button', { name: 'Entrar' }))
  await screen.findByTestId('user-greeting')
}

beforeEach(() => {
  localStorage.clear()
  resetAccountState()
  vi.stubGlobal('fetch', mockBffFetch())
})

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('Conta — S1 (US-101/102/103)', () => {
  it('sem login, o fluxo de loja/catálogo continua funcionando', async () => {
    render(<App />)

    expect(screen.getByRole('button', { name: 'Entrar' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Criar conta' })).toBeInTheDocument()
    await screen.findByTestId('store-info')
    expect(screen.getByTestId('store-info')).toHaveTextContent(BFF_STORE.address)
    expect(await screen.findByRole('heading', { name: 'Margherita' })).toBeInTheDocument()
  })

  it('login com e-mail e senha mostra o nome no header', async () => {
    const user = userEvent.setup()
    render(<App />)
    await screen.findByTestId('store-info')

    await user.click(screen.getByRole('button', { name: 'Entrar' }))
    const loginSection = screen.getByLabelText('Entrar na conta')
    await user.type(within(loginSection).getByLabelText('E-mail ou celular'), 'miguel@exemplo.com')
    await user.type(within(loginSection).getByLabelText('Senha'), 'senha1234')
    await user.click(within(loginSection).getByRole('button', { name: 'Entrar' }))

    expect(await screen.findByTestId('user-greeting')).toHaveTextContent('Olá, Miguel')
    expect(screen.getByRole('button', { name: 'Minha conta' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Meus endereços' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Sair' })).toBeInTheDocument()
    // Voltou ao cardápio.
    expect(screen.getByRole('heading', { name: 'Cardápio' })).toBeInTheDocument()
  })

  it('login inválido mostra erro em português e não loga', async () => {
    const user = userEvent.setup()
    render(<App />)
    await screen.findByTestId('store-info')

    await user.click(screen.getByRole('button', { name: 'Entrar' }))
    const loginSection = screen.getByLabelText('Entrar na conta')
    await user.type(within(loginSection).getByLabelText('E-mail ou celular'), 'miguel@exemplo.com')
    await user.type(within(loginSection).getByLabelText('Senha'), 'senha-errada')
    await user.click(within(loginSection).getByRole('button', { name: 'Entrar' }))

    expect(await screen.findByRole('alert')).toHaveTextContent(
      /e-mail, celular ou senha inválidos/i,
    )
    expect(screen.queryByTestId('user-greeting')).not.toBeInTheDocument()
  })

  it('cadastro cria a conta e loga; e-mail duplicado mostra erro', async () => {
    const user = userEvent.setup()
    render(<App />)
    await screen.findByTestId('store-info')

    await user.click(screen.getByRole('button', { name: 'Criar conta' }))
    const registerSection = screen.getByLabelText('Criar conta')
    await user.type(within(registerSection).getByLabelText('Nome completo'), 'Ana Souza')
    await user.type(within(registerSection).getByLabelText('E-mail'), 'ana@exemplo.com')
    await user.type(within(registerSection).getByLabelText('Celular (opcional)'), '(11) 99999-0000')
    await user.type(
      within(registerSection).getByLabelText('Senha (mínimo de 8 caracteres)'),
      'senha1234',
    )
    await user.type(within(registerSection).getByLabelText('Confirmar senha'), 'senha1234')
    // S6 — US-104: o cadastro exige o consentimento LGPD.
    await user.click(
      within(registerSection).getByLabelText(
        'Concordo com o tratamento dos meus dados pessoais conforme a LGPD.',
      ),
    )
    await user.click(within(registerSection).getByRole('button', { name: 'Criar conta' }))

    expect(await screen.findByTestId('user-greeting')).toHaveTextContent('Olá, Ana')

    // Sair e tentar o mesmo e-mail de novo (mock devolve 409 para duplicado).
    await user.click(screen.getByRole('button', { name: 'Sair' }))
    await screen.findByRole('button', { name: 'Criar conta' })
    await user.click(screen.getByRole('button', { name: 'Criar conta' }))
    const registerSection2 = screen.getByLabelText('Criar conta')
    await user.type(within(registerSection2).getByLabelText('Nome completo'), 'Ana Souza')
    await user.type(within(registerSection2).getByLabelText('E-mail'), 'duplicado@exemplo.com')
    await user.type(
      within(registerSection2).getByLabelText('Senha (mínimo de 8 caracteres)'),
      'senha1234',
    )
    await user.type(within(registerSection2).getByLabelText('Confirmar senha'), 'senha1234')
    await user.click(
      within(registerSection2).getByLabelText(
        'Concordo com o tratamento dos meus dados pessoais conforme a LGPD.',
      ),
    )
    await user.click(within(registerSection2).getByRole('button', { name: 'Criar conta' }))

    expect(await screen.findByRole('alert')).toHaveTextContent(/já existe uma conta/i)
  })

  it('cadastro com senhas diferentes mostra erro sem chamar a API', async () => {
    const user = userEvent.setup()
    render(<App />)
    await screen.findByTestId('store-info')

    await user.click(screen.getByRole('button', { name: 'Criar conta' }))
    const registerSection = screen.getByLabelText('Criar conta')
    await user.type(within(registerSection).getByLabelText('Nome completo'), 'Ana Souza')
    await user.type(within(registerSection).getByLabelText('E-mail'), 'ana@exemplo.com')
    await user.type(
      within(registerSection).getByLabelText('Senha (mínimo de 8 caracteres)'),
      'senha1234',
    )
    await user.type(within(registerSection).getByLabelText('Confirmar senha'), 'outra-senha')
    await user.click(within(registerSection).getByRole('button', { name: 'Criar conta' }))

    expect(await screen.findByRole('alert')).toHaveTextContent(/senhas não conferem/i)
    expect(screen.queryByTestId('user-greeting')).not.toBeInTheDocument()
  })

  it('esqueci a senha: pede e-mail, mostra o código de demonstração e confirma a troca', async () => {
    const user = userEvent.setup()
    render(<App />)
    await screen.findByTestId('store-info')

    await user.click(screen.getByRole('button', { name: 'Entrar' }))
    await user.click(screen.getByRole('button', { name: 'Esqueci a senha' }))
    await user.type(screen.getByLabelText('E-mail'), 'miguel@exemplo.com')
    await user.click(screen.getByRole('button', { name: 'Enviar código' }))

    expect(await screen.findByText(/código de demonstração/i)).toHaveTextContent('DEV-123456')
    await user.type(screen.getByLabelText('Código de recuperação'), 'DEV-123456')
    await user.type(
      screen.getByLabelText('Nova senha (mínimo de 8 caracteres)'),
      'novaSenha9',
    )
    await user.type(screen.getByLabelText('Confirmar nova senha'), 'novaSenha9')
    await user.click(screen.getByRole('button', { name: 'Alterar senha' }))

    expect(await screen.findByText(/senha alterada com sucesso/i)).toBeInTheDocument()
  })

  it('perfil: mostra dados, edita nome/celular e troca a senha', async () => {
    const user = userEvent.setup()
    render(<App />)
    await screen.findByTestId('store-info')
    await loginAs(user)

    await user.click(screen.getByRole('button', { name: 'Minha conta' }))
    expect(await screen.findByRole('heading', { name: 'Meu perfil' })).toBeInTheDocument()
    expect(screen.getByText(/miguel@exemplo\.com/)).toBeInTheDocument()

    const nameInput = screen.getByLabelText('Nome')
    await user.clear(nameInput)
    await user.type(nameInput, 'Miguel Santos')
    await user.click(screen.getByRole('button', { name: 'Salvar dados' }))
    expect(await screen.findByText(/dados atualizados/i)).toBeInTheDocument()
    expect(screen.getByTestId('user-greeting')).toHaveTextContent('Olá, Miguel')

    await user.type(screen.getByLabelText('Senha atual'), 'senha1234')
    await user.type(screen.getByLabelText('Nova senha (mínimo de 8 caracteres)'), 'novaSenha9')
    await user.type(screen.getByLabelText('Confirmar nova senha'), 'novaSenha9')
    await user.click(screen.getByRole('button', { name: 'Alterar senha' }))
    expect(await screen.findByText(/senha alterada com sucesso/i)).toBeInTheDocument()
  })

  it('perfil: senha atual errada mostra erro', async () => {
    const user = userEvent.setup()
    render(<App />)
    await screen.findByTestId('store-info')
    await loginAs(user)

    await user.click(screen.getByRole('button', { name: 'Minha conta' }))
    await screen.findByRole('heading', { name: 'Meu perfil' })
    await user.type(screen.getByLabelText('Senha atual'), 'senha-errada')
    await user.type(screen.getByLabelText('Nova senha (mínimo de 8 caracteres)'), 'novaSenha9')
    await user.type(screen.getByLabelText('Confirmar nova senha'), 'novaSenha9')
    await user.click(screen.getByRole('button', { name: 'Alterar senha' }))

    expect(await screen.findByRole('alert')).toHaveTextContent(/senha atual incorreta/i)
  })

  it('endereços: lista com selo Padrão, define outro como padrão e exclui', async () => {
    const user = userEvent.setup()
    render(<App />)
    await screen.findByTestId('store-info')
    await loginAs(user)

    await user.click(screen.getByRole('button', { name: 'Meus endereços' }))
    expect(await screen.findByRole('heading', { name: 'Meus endereços' })).toBeInTheDocument()
    expect(await screen.findByText('Casa')).toBeInTheDocument()
    expect(screen.getByText('Padrão')).toBeInTheDocument()
    expect(screen.getByText('Trabalho')).toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Definir como padrão' }))
    await waitFor(() => {
      const cards = screen.getAllByText('Padrão')
      expect(cards).toHaveLength(1)
    })
    // O selo Padrão agora está no card de Trabalho.
    const trabalhoCard = screen.getByText('Trabalho').closest('li')
    expect(trabalhoCard).toHaveTextContent('Padrão')

    // Excluir Casa: primeiro clique pede confirmação, segundo exclui.
    const casaCard = screen.getByText('Casa').closest('li')
    const deleteButton = casaCard?.querySelector('button:last-child')
    expect(deleteButton).toBeInTheDocument()
    await user.click(deleteButton as HTMLElement)
    expect(await screen.findByRole('button', { name: 'Confirmar exclusão?' })).toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Confirmar exclusão?' }))
    await waitFor(() => {
      expect(screen.queryByText('Casa')).not.toBeInTheDocument()
    })
    expect(screen.getByText('Trabalho')).toBeInTheDocument()
  })

  it('endereços: criar com "Usar minha localização" preenche latitude/longitude', async () => {
    const user = userEvent.setup()
    const getCurrentPosition = vi.fn((success: PositionCallback) => {
      success({
        coords: {
          latitude: -23.56,
          longitude: -46.66,
          accuracy: 10,
          altitude: null,
          altitudeAccuracy: null,
          heading: null,
          speed: null,
        },
        timestamp: Date.now(),
      } as GeolocationPosition)
    })
    Object.defineProperty(window.navigator, 'geolocation', {
      value: { getCurrentPosition },
      configurable: true,
    })
    render(<App />)
    await screen.findByTestId('store-info')
    await loginAs(user)

    await user.click(screen.getByRole('button', { name: 'Meus endereços' }))
    await screen.findByRole('heading', { name: 'Meus endereços' })
    await user.click(screen.getByRole('button', { name: 'Adicionar endereço' }))
    await user.click(screen.getByRole('button', { name: 'Usar minha localização' }))

    expect(await screen.findByText(/localização preenchida/i)).toBeInTheDocument()
    expect(screen.getByLabelText('Latitude (opcional)')).toHaveValue(-23.56)
    expect(screen.getByLabelText('Longitude (opcional)')).toHaveValue(-46.66)

    await user.type(screen.getByLabelText('Nome do endereço (ex.: Casa, Trabalho)'), 'Praia')
    await user.type(screen.getByLabelText('Rua / Avenida'), 'Av. Beira-Mar')
    await user.type(screen.getByLabelText('Número'), '500')
    await user.type(screen.getByLabelText('Bairro'), 'Praia Grande')
    await user.type(screen.getByLabelText('Cidade'), 'Santos')
    await user.type(screen.getByLabelText('Estado (UF)'), 'SP')
    await user.type(screen.getByLabelText('CEP'), '11000-000')
    await user.click(screen.getByRole('button', { name: 'Salvar endereço' }))

    expect(await screen.findByText('Praia')).toBeInTheDocument()
    expect(screen.getByText(/endereço salvo com sucesso/i)).toBeInTheDocument()
  })

  it('endereços: localização negada mostra mensagem amigável e o formulário segue', async () => {
    const user = userEvent.setup()
    const getCurrentPosition = vi.fn((_ok: PositionCallback, error: PositionErrorCallback) => {
      error({ code: 1, message: 'denied', PERMISSION_DENIED: 1 } as GeolocationPositionError)
    })
    Object.defineProperty(window.navigator, 'geolocation', {
      value: { getCurrentPosition },
      configurable: true,
    })
    render(<App />)
    await screen.findByTestId('store-info')
    await loginAs(user)

    await user.click(screen.getByRole('button', { name: 'Meus endereços' }))
    await screen.findByRole('heading', { name: 'Meus endereços' })
    await user.click(screen.getByRole('button', { name: 'Adicionar endereço' }))
    await user.click(screen.getByRole('button', { name: 'Usar minha localização' }))

    expect(await screen.findByText(/não foi possível usar sua localização/i)).toBeInTheDocument()
    expect(screen.getByLabelText('Latitude (opcional)')).toHaveValue(null)
  })

  it('sair limpa a sessão e volta a mostrar Entrar/Criar conta', async () => {
    const user = userEvent.setup()
    render(<App />)
    await screen.findByTestId('store-info')
    await loginAs(user)

    await user.click(screen.getByRole('button', { name: 'Sair' }))

    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'Entrar' })).toBeInTheDocument()
    })
    expect(screen.queryByTestId('user-greeting')).not.toBeInTheDocument()
    expect(localStorage.getItem('pizzaria-digital:auth:access-token')).toBeNull()
  })
})
