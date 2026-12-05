// Admin da loja (Sprint S4 — US-1002/US-1003): papéis, cardápio, promoções, pausa.
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import AdminView from '../components/AdminView'
import { STORES } from '../data/menu'
import { ACCESS_TOKEN_KEY, type User } from '../lib/auth'
import type { AdminMenuItem, Promotion } from '../lib/s4'

const NETWORK_ADMIN: User = {
  id: 'u-admin',
  name: 'Admin da Rede',
  email: 'admin@exemplo.com',
  phone: null,
  createdAt: '2026-12-05T00:00:00.000Z',
  role: 'network_admin',
}

const STORE_ADMIN: User = {
  ...NETWORK_ADMIN,
  name: 'Admin da Loja',
  role: 'store_admin',
  storeId: 'bairro',
}

const MENU: AdminMenuItem[] = [
  {
    id: 'margherita',
    name: 'Margherita',
    description: 'Molho, mussarela e manjericão.',
    price: 49.9,
    category: 'vegetariana',
    available: true,
  },
  {
    id: 'calabresa',
    name: 'Calabresa',
    description: 'Calabresa e cebola.',
    price: 54.9,
    category: 'salgada',
    available: false,
  },
]

const PROMOS: Promotion[] = [
  {
    id: 'p1',
    storeId: 'centro',
    name: 'Terça em dobro',
    description: 'Na terça, a segunda pizza sai pela metade.',
    discountType: 'percent',
    discountValue: 50,
    validFrom: '2026-12-01',
    validTo: '2026-12-31',
    active: true,
  },
]

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

function setupFetch() {
  const fetchMock = vi.fn((url: string, init?: RequestInit) => {
    if (url === '/api/admin/stores/centro/menu' && (!init || init.method === 'GET')) {
      return Promise.resolve(jsonResponse(MENU))
    }
    if (url === '/api/admin/stores/bairro/menu' && (!init || init.method === 'GET')) {
      return Promise.resolve(jsonResponse([]))
    }
    if (url === '/api/admin/stores/centro/promotions' && (!init || init.method === 'GET')) {
      return Promise.resolve(jsonResponse(PROMOS))
    }
    if (url === '/api/admin/stores/bairro/promotions' && (!init || init.method === 'GET')) {
      return Promise.resolve(jsonResponse([]))
    }
    if (url === '/api/stores/centro/menu/margherita/toggle-availability') {
      expect(init?.method).toBe('POST')
      expect(init?.body).toBeUndefined()
      return Promise.resolve(jsonResponse({ ...MENU[0], available: false }))
    }
    if (url === '/api/stores/centro/menu/calabresa/toggle-availability') {
      expect(init?.method).toBe('POST')
      expect(init?.body).toBeUndefined()
      return Promise.resolve(jsonResponse({ ...MENU[1], available: true }))
    }
    if (url === '/api/admin/stores/centro/menu' && init?.method === 'POST') {
      const body = JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown>
      return Promise.resolve(
        jsonResponse({ id: 'nova', available: true, ...body }, 201),
      )
    }
    if (url === '/api/admin/stores/centro/menu/calabresa' && init?.method === 'PUT') {
      const body = JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown>
      return Promise.resolve(jsonResponse({ ...MENU[1], ...body }))
    }
    if (url === '/api/admin/stores/centro/promotions' && init?.method === 'POST') {
      const body = JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown>
      return Promise.resolve(jsonResponse({ id: 'p2', active: true, ...body }, 201))
    }
    throw new Error(`URL não mockada: ${url} ${init?.method ?? 'GET'}`)
  })
  const fetchFn = fetchMock as unknown as typeof fetch
  vi.stubGlobal('fetch', fetchFn)
  return fetchMock
}

beforeEach(() => {
  localStorage.clear()
  localStorage.setItem(ACCESS_TOKEN_KEY, 'access-1')
})

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('Admin da loja (US-1002/US-1003)', () => {
  it('admin da rede escolhe a loja no seletor', async () => {
    setupFetch()
    render(<AdminView user={NETWORK_ADMIN} stores={STORES} />)
    expect(await screen.findByText('Margherita')).toBeInTheDocument()
    expect(screen.getByText(/Calabresa \(pausado\)/)).toBeInTheDocument()
    expect(screen.getByLabelText('Loja')).toBeInTheDocument()
  })

  it('admin da loja só vê a própria loja (seletor travado)', async () => {
    setupFetch()
    render(<AdminView user={STORE_ADMIN} stores={STORES} />)
    expect(
      await screen.findByText(/Você administra a loja Pizzaria Digital — Bairro Alto/),
    ).toBeInTheDocument()
    expect(screen.queryByLabelText('Loja')).not.toBeInTheDocument()
    expect(screen.getByText(/Nenhum item no cardápio desta loja/)).toBeInTheDocument()
  })

  it('pausar item dá feedback imediato e chama a API', async () => {
    const fetchFn = setupFetch()
    const user = userEvent.setup()
    render(<AdminView user={NETWORK_ADMIN} stores={STORES} />)
    await user.click(await screen.findByRole('button', { name: 'Pausar' }))
    expect(await screen.findByText(/pausado — não aparece mais no cardápio/)).toBeInTheDocument()
    expect(screen.getByText(/Margherita \(pausado\)/)).toBeInTheDocument()
    expect(
      fetchFn.mock.calls.some((c) =>
        String(c[0]).includes('/menu/margherita/toggle-availability'),
      ),
    ).toBe(true)
  })

  it('ativar item pausado volta a exibi-lo no cardápio', async () => {
    setupFetch()
    const user = userEvent.setup()
    render(<AdminView user={NETWORK_ADMIN} stores={STORES} />)
    expect(await screen.findByText(/Calabresa \(pausado\)/)).toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Ativar' }))
    expect(await screen.findByText(/ativado — já aparece no cardápio do cliente/)).toBeInTheDocument()
    expect(screen.queryByText(/Calabresa \(pausado\)/)).not.toBeInTheDocument()
  })

  it('criar item do cardápio com preço em vírgula', async () => {
    setupFetch()
    const user = userEvent.setup()
    render(<AdminView user={NETWORK_ADMIN} stores={STORES} />)
    await screen.findByText('Margherita')
    await user.type(screen.getByLabelText('Nome'), 'Quatro Queijos')
    await user.type(screen.getByLabelText('Descrição'), 'Mussarela, gorgonzola, parmesão e catupiry.')
    await user.type(screen.getByLabelText('Preço (R$)'), '59,90')
    await user.click(screen.getByRole('button', { name: 'Criar item' }))
    expect(await screen.findByText(/Item "Quatro Queijos" criado/)).toBeInTheDocument()
    expect(screen.getByText('Quatro Queijos')).toBeInTheDocument()
  })

  it('editar o preço de um item existente', async () => {
    setupFetch()
    const user = userEvent.setup()
    render(<AdminView user={NETWORK_ADMIN} stores={STORES} />)
    const editButtons = await screen.findAllByRole('button', { name: 'Editar' })
    await user.click(editButtons[1]) // Calabresa
    const priceInput = screen.getByLabelText('Preço (R$)')
    await user.clear(priceInput)
    await user.type(priceInput, '59,90')
    await user.click(screen.getByRole('button', { name: 'Salvar alterações' }))
    expect(await screen.findByText(/Item atualizado/)).toBeInTheDocument()
    expect(screen.getByText(/R\$ 59,90/)).toBeInTheDocument()
  })

  it('criar promoção com desconto e validade', async () => {
    setupFetch()
    const user = userEvent.setup()
    render(<AdminView user={NETWORK_ADMIN} stores={STORES} />)
    await user.click(await screen.findByRole('button', { name: 'Promoções' }))
    expect(await screen.findByText(/Terça em dobro — 50% off/)).toBeInTheDocument()
    await user.type(screen.getByLabelText('Nome'), 'Fim de semana')
    await user.type(screen.getByLabelText('Desconto (%)'), '10')
    await user.click(screen.getByRole('button', { name: 'Criar promoção' }))
    expect(await screen.findByText(/Promoção "Fim de semana" criada/)).toBeInTheDocument()
  })
})
