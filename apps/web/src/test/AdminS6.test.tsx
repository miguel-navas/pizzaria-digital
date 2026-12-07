// Admin — horário da loja e relatórios (S6 — US-1004/US-1005).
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
  storeId: 'centro',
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
]

const PROMOS: Promotion[] = []

const SUMMARY = {
  orders: 120,
  revenue: 6543.2,
  averageTicket: 54.53,
  avgPrepMinutes: 18,
  avgDeliveryMinutes: 32,
  period: { from: '2026-11-07', to: '2026-12-06' },
}

const SALES = {
  byDay: [
    { date: '2026-12-05', orders: 8, revenue: 439.2 },
    { date: '2026-12-06', orders: 10, revenue: 549 },
  ],
  byFlavor: [
    { flavor: 'Calabresa', orders: 6, revenue: 329.4 },
    { flavor: 'Margherita', orders: 4, revenue: 199.6 },
  ],
  byHour: [
    { hour: 18, orders: 3 },
    { hour: 19, orders: 7 },
  ],
  byStore: [
    { storeId: 'centro', orders: 10, revenue: 549 },
    { storeId: 'bairro', orders: 8, revenue: 439.2 },
  ],
}

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

function setupFetch() {
  const calls: [string, RequestInit | undefined][] = []
  const fetchFn = vi.fn((url: string, init?: RequestInit) => {
    calls.push([url, init])
    if (url === '/api/admin/stores/centro/menu' && (!init || init.method === 'GET')) {
      return Promise.resolve(jsonResponse(MENU))
    }
    if (url === '/api/admin/stores/centro/promotions' && (!init || init.method === 'GET')) {
      return Promise.resolve(jsonResponse(PROMOS))
    }
    if (url === '/api/admin/stores/centro/hours' && (!init || init.method === 'GET')) {
      return Promise.resolve(
        jsonResponse({
          storeId: 'centro',
          isOpen: true,
          isPaused: false,
          hoursText: 'Ter–Dom, 18h às 23h',
          hoursJson: { terca: { open: '18:00', close: '23:00' } },
        }),
      )
    }
    if (url === '/api/admin/stores/centro/hours' && init?.method === 'PUT') {
      const body = JSON.parse(String(init.body ?? '{}')) as Record<string, unknown>
      return Promise.resolve(jsonResponse({ storeId: 'centro', ...body }))
    }
    if (url.startsWith('/api/admin/reports/summary')) {
      return Promise.resolve(jsonResponse(SUMMARY))
    }
    if (url.startsWith('/api/admin/reports/sales')) {
      return Promise.resolve(jsonResponse(SALES))
    }
    throw new Error(`URL não mockada: ${url} ${init?.method ?? 'GET'}`)
  }) as unknown as typeof fetch
  vi.stubGlobal('fetch', fetchFn)
  return { calls }
}

beforeEach(() => {
  localStorage.clear()
  localStorage.setItem(ACCESS_TOKEN_KEY, 'access-1')
})

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('Horário da loja no admin (US-1004)', () => {
  it('abre o editor com o horário atual, pausa a loja e salva via PUT', async () => {
    const user = userEvent.setup()
    const { calls } = setupFetch()
    render(<AdminView user={NETWORK_ADMIN} stores={STORES} />)
    await screen.findByText('Margherita')

    await user.click(screen.getByRole('button', { name: 'Horário da loja' }))
    expect(await screen.findByText(/Horário da loja — Pizzaria Digital — Centro/)).toBeInTheDocument()
    expect(screen.getByDisplayValue('Ter–Dom, 18h às 23h')).toBeInTheDocument()
    expect(screen.getByLabelText('Loja aberta (dentro do horário de funcionamento)')).toBeChecked()
    expect(screen.getByLabelText('Terça-feira')).toBeChecked()
    expect(screen.getByLabelText('Terça-feira — abertura')).toHaveValue('18:00')

    await user.click(screen.getByLabelText(/Loja pausada \(não aceita pedidos no momento\)/))
    await user.click(screen.getByRole('button', { name: 'Salvar horário' }))
    expect(await screen.findByText(/Horário da loja salvo/)).toBeInTheDocument()

    const putCall = calls.find(
      ([url, init]) => url === '/api/admin/stores/centro/hours' && init?.method === 'PUT',
    )
    expect(putCall).toBeDefined()
    const body = JSON.parse(String(putCall?.[1]?.body ?? '{}')) as Record<string, unknown>
    expect(body.isPaused).toBe(true)
    expect(body.isOpen).toBe(true)
    expect(body.hoursText).toBe('Ter–Dom, 18h às 23h')
    expect(body.hoursJson).toEqual({ terca: { open: '18:00', close: '23:00' } })
  })

  it('desmarcar um dia o fecha no horário', async () => {
    const user = userEvent.setup()
    const { calls } = setupFetch()
    render(<AdminView user={NETWORK_ADMIN} stores={STORES} />)
    await user.click(screen.getByRole('button', { name: 'Horário da loja' }))
    await screen.findByText(/Horário da loja — Pizzaria Digital — Centro/)

    await user.click(screen.getByLabelText('Terça-feira'))
    expect(screen.queryByLabelText('Terça-feira — abertura')).not.toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Salvar horário' }))
    await screen.findByText(/Horário da loja salvo/)

    const putCall = calls.find(
      ([url, init]) => url === '/api/admin/stores/centro/hours' && init?.method === 'PUT',
    )
    const body = JSON.parse(String(putCall?.[1]?.body ?? '{}')) as Record<string, unknown>
    expect((body.hoursJson as Record<string, unknown>).terca).toBeNull()
  })
})

describe('Relatórios no admin (US-1005)', () => {
  it('mostra os cartões de resumo e as tabelas com os dados mockados', async () => {
    const user = userEvent.setup()
    setupFetch()
    render(<AdminView user={NETWORK_ADMIN} stores={STORES} />)
    await screen.findByText('Margherita')

    await user.click(screen.getByRole('button', { name: 'Relatórios' }))
    expect(await screen.findByTestId('report-orders')).toHaveTextContent('Pedidos: 120')
    expect(screen.getByTestId('report-revenue')).toHaveTextContent('R$ 6.543,20')
    expect(screen.getByTestId('report-average-ticket')).toHaveTextContent('R$ 54,53')
    expect(screen.getByTestId('report-avg-prep')).toHaveTextContent('18 min')
    expect(screen.getByTestId('report-avg-delivery')).toHaveTextContent('32 min')

    expect(screen.getByText('Vendas por dia')).toBeInTheDocument()
    expect(screen.getByText('2026-12-06')).toBeInTheDocument()
    expect(screen.getAllByTestId('sales-bar')).toHaveLength(2)
    expect(screen.getByText('Vendas por sabor')).toBeInTheDocument()
    expect(screen.getByText('Calabresa')).toBeInTheDocument()
    expect(screen.getByText('Vendas por hora')).toBeInTheDocument()
    expect(screen.getByText('19h')).toBeInTheDocument()
    expect(screen.getByText('Vendas por loja')).toBeInTheDocument()
    const storeCells = screen.getAllByText('Pizzaria Digital — Bairro Alto')
    expect(storeCells.some((element) => element.tagName === 'TD')).toBe(true)
  })

  it('filtros: seletor de loja só para o admin da rede e período padrão de 30 dias', async () => {
    const user = userEvent.setup()
    setupFetch()
    render(<AdminView user={NETWORK_ADMIN} stores={STORES} />)
    await screen.findByText('Margherita')

    await user.click(screen.getByRole('button', { name: 'Relatórios' }))
    await screen.findByTestId('report-orders')
    expect(screen.getByLabelText('Loja do relatório')).toBeInTheDocument()
    const from = screen.getByLabelText('Período — de') as HTMLInputElement
    const to = screen.getByLabelText('Período — até') as HTMLInputElement
    expect(from.value).toMatch(/^\d{4}-\d{2}-\d{2}$/)
    expect(to.value).toMatch(/^\d{4}-\d{2}-\d{2}$/)
    const days =
      (new Date(`${to.value}T12:00:00`).getTime() - new Date(`${from.value}T12:00:00`).getTime()) /
      (1000 * 60 * 60 * 24)
    expect(days).toBe(29)
  })

  it('admin da loja não vê o seletor de loja nos relatórios', async () => {
    const user = userEvent.setup()
    setupFetch()
    render(<AdminView user={STORE_ADMIN} stores={STORES} />)
    await screen.findByText('Margherita')

    await user.click(screen.getByRole('button', { name: 'Relatórios' }))
    expect(await screen.findByTestId('report-orders')).toBeInTheDocument()
    expect(screen.queryByLabelText('Loja do relatório')).not.toBeInTheDocument()
  })
})
