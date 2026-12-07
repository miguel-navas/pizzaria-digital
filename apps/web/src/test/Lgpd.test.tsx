// LGPD — S6 (US-104): consentimento no cadastro, exportação e exclusão.
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { RegisterForm } from '../components/AuthForms'
import { ProfileScreen } from '../components/AccountScreens'
import { ACCESS_TOKEN_KEY, type User } from '../lib/auth'

const USER: User = {
  id: 'u-1',
  name: 'Miguel Silva',
  email: 'miguel@exemplo.com',
  phone: '(11) 98765-4321',
  createdAt: '2026-12-05T10:00:00Z',
}

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

beforeEach(() => {
  localStorage.clear()
  localStorage.setItem(ACCESS_TOKEN_KEY, 'access-1')
})

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('Consentimento LGPD no cadastro (US-104)', () => {
  function setupRegisterFetch() {
    const calls: [string, RequestInit | undefined][] = []
    const fetchFn = vi.fn((url: string, init?: RequestInit) => {
      calls.push([url, init])
      if (url === '/api/account/register' && init?.method === 'POST') {
        return Promise.resolve(
          jsonResponse(
            {
              user: USER,
              accessToken: 'access-1',
              refreshToken: 'refresh-1',
              accessExpiresAt: '2026-12-07T00:00:00Z',
            },
            201,
          ),
        )
      }
      throw new Error(`URL não mockada: ${url}`)
    }) as unknown as typeof fetch
    vi.stubGlobal('fetch', fetchFn)
    return { calls }
  }

  async function fillRegisterForm(user: ReturnType<typeof userEvent.setup>) {
    await user.type(screen.getByLabelText('Nome completo'), 'Miguel Silva')
    await user.type(screen.getByLabelText('E-mail'), 'miguel@exemplo.com')
    await user.type(screen.getByLabelText('Senha (mínimo de 8 caracteres)'), 'senha1234')
    await user.type(screen.getByLabelText('Confirmar senha'), 'senha1234')
  }

  it('mostra o checkbox com o texto da LGPD e não envia sem consentimento', async () => {
    const user = userEvent.setup()
    const { calls } = setupRegisterFetch()
    const onSuccess = vi.fn()
    render(<RegisterForm onSuccess={onSuccess} onGoLogin={() => undefined} />)

    expect(
      screen.getByLabelText(
        'Concordo com o tratamento dos meus dados pessoais conforme a LGPD.',
      ),
    ).toBeInTheDocument()

    await fillRegisterForm(user)
    await user.click(screen.getByRole('button', { name: 'Criar conta' }))

    expect(await screen.findByText(/concorde com o tratamento dos seus dados/i)).toBeInTheDocument()
    expect(onSuccess).not.toHaveBeenCalled()
    expect(calls).toHaveLength(0)
  })

  it('com consentimento, o cadastro envia consent: true', async () => {
    const user = userEvent.setup()
    const { calls } = setupRegisterFetch()
    const onSuccess = vi.fn()
    render(<RegisterForm onSuccess={onSuccess} onGoLogin={() => undefined} />)

    await fillRegisterForm(user)
    await user.click(
      screen.getByLabelText(
        'Concordo com o tratamento dos meus dados pessoais conforme a LGPD.',
      ),
    )
    await user.click(screen.getByRole('button', { name: 'Criar conta' }))

    await waitFor(() => expect(onSuccess).toHaveBeenCalledWith(USER))
    expect(calls).toHaveLength(1)
    const body = JSON.parse(String(calls[0][1]?.body ?? '{}')) as Record<string, unknown>
    expect(body.consent).toBe(true)
  })
})

describe('Meus dados (LGPD) no perfil (US-104)', () => {
  function setupProfileFetch() {
    const calls: [string, RequestInit | undefined][] = []
    const fetchFn = vi.fn((url: string, init?: RequestInit) => {
      calls.push([url, init])
      if (url === '/api/account/me/export') {
        return Promise.resolve(
          jsonResponse({ id: 'u-1', name: 'Miguel Silva', email: 'miguel@exemplo.com' }),
        )
      }
      if (url === '/api/account/me' && init?.method === 'DELETE') {
        return Promise.resolve(new Response(null, { status: 204 }))
      }
      throw new Error(`URL não mockada: ${url} ${init?.method ?? 'GET'}`)
    }) as unknown as typeof fetch
    vi.stubGlobal('fetch', fetchFn)
    return { calls }
  }

  function renderProfile(onLogout = vi.fn()) {
    render(
      <ProfileScreen
        user={USER}
        onUserChange={() => undefined}
        onLogout={onLogout}
        onGoAddresses={() => undefined}
      />,
    )
    return { onLogout }
  }

  it('exportar meus dados baixa o JSON da conta', async () => {
    const user = userEvent.setup()
    setupProfileFetch()
    const createObjectURL = vi
      .spyOn(URL, 'createObjectURL')
      .mockReturnValue('blob:fake-url')
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined)
    const anchorClick = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined)
    renderProfile()

    await user.click(screen.getByRole('button', { name: 'Exportar meus dados' }))
    expect(
      await screen.findByText(/Seus dados foram exportados e o download do arquivo JSON começou/i),
    ).toBeInTheDocument()
    expect(createObjectURL).toHaveBeenCalled()
    expect(anchorClick).toHaveBeenCalled()
  })

  it('excluir a conta pede senha e confirmação, com aviso de anonimização', async () => {
    const user = userEvent.setup()
    const { calls } = setupProfileFetch()
    const { onLogout } = renderProfile()

    await user.click(screen.getByRole('button', { name: 'Excluir minha conta' }))
    expect(
      screen.getByText(/seus dados serão anonimizados e esta ação não pode ser desfeita/i),
    ).toBeInTheDocument()
    expect(onLogout).not.toHaveBeenCalled()

    await user.type(screen.getByLabelText(/Senha atual \(para confirmar\)/i), 'senha1234')
    await user.click(screen.getByRole('button', { name: 'Confirmar exclusão da conta' }))

    expect(await screen.findByText(/Conta excluída com sucesso/i)).toBeInTheDocument()
    expect(screen.getByText(/Seus dados foram anonimizados/i)).toBeInTheDocument()

    const deleteCall = calls.find(
      ([url, init]) => url === '/api/account/me' && init?.method === 'DELETE',
    )
    expect(deleteCall).toBeDefined()
    const body = JSON.parse(String(deleteCall?.[1]?.body ?? '{}')) as Record<string, unknown>
    expect(body.password).toBe('senha1234')

    await waitFor(() => expect(onLogout).toHaveBeenCalled(), { timeout: 5000 })
  })

  it('excluir sem senha não chama a API', async () => {
    const user = userEvent.setup()
    const { calls } = setupProfileFetch()
    renderProfile()

    await user.click(screen.getByRole('button', { name: 'Excluir minha conta' }))
    expect(screen.getByRole('button', { name: 'Confirmar exclusão da conta' })).toBeDisabled()
    expect(calls).toHaveLength(0)
  })
})
