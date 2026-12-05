// KDS (Sprint S4 — US-1001): fila, aceitar/avançar/recusar, comanda.
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import KitchenView from '../components/KitchenView'
import { STORES } from '../data/menu'
import { ACCESS_TOKEN_KEY } from '../lib/auth'
import type { KitchenOrder } from '../lib/s4'

function minutesAgo(minutes: number): string {
  return new Date(Date.now() - minutes * 60_000).toISOString()
}

const QUEUE: KitchenOrder[] = [
  {
    orderId: 'ord-old',
    number: 1,
    status: 'confirmed',
    fulfillment: 'delivery',
    createdAt: minutesAgo(30),
    items: [{ description: 'Margherita', quantity: 2 }],
    total: 99.8,
    paymentMethod: 'pix',
  },
  {
    orderId: 'ord-new',
    number: 2,
    status: 'preparing',
    fulfillment: 'pickup',
    createdAt: minutesAgo(20),
    items: [{ description: 'Calabresa', quantity: 1 }],
    total: 54.9,
    paymentMethod: 'cash_on_delivery',
    pickupCode: '1234',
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
    if (url === '/api/stores/centro/kds/queue') {
      return Promise.resolve(jsonResponse(QUEUE))
    }
    if (url === '/api/stores/centro/kds/orders/ord-old/accept') {
      expect(init?.method).toBe('POST')
      return Promise.resolve(jsonResponse({ ...QUEUE[0], status: 'preparing' }))
    }
    if (url === '/api/stores/centro/kds/orders/ord-new/advance') {
      expect(init?.method).toBe('POST')
      return Promise.resolve(jsonResponse({ order: { ...QUEUE[1], status: 'ready' }, dispatch: null }))
    }
    if (url === '/api/stores/centro/kds/orders/ord-old/reject') {
      expect(init?.method).toBe('POST')
      return Promise.resolve(jsonResponse({ ...QUEUE[0], status: 'cancelled' }))
    }
    if (url === '/api/stores/centro/kds/orders/ord-old/ticket') {
      return Promise.resolve(
        jsonResponse({
          number: 1,
          storeId: 'centro',
          storeName: 'Pizzaria Digital — Centro',
          createdAt: minutesAgo(30),
          status: 'confirmed',
          fulfillment: 'delivery',
          items: [{ description: 'Margherita', quantity: 2 }],
          total: 99.8,
          paymentMethod: 'pix',
        }),
      )
    }
    throw new Error(`URL não mockada: ${url}`)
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

describe('KDS (US-1001)', () => {
  it('mostra a fila do mais antigo para o mais novo, com tempo decorrido', async () => {
    setupFetch()
    render(<KitchenView stores={STORES} initialStoreId="centro" />)
    expect(await screen.findByText(/Pedido #1 · Confirmado/)).toBeInTheDocument()
    expect(screen.getByText(/Pedido #2 · Em preparo/)).toBeInTheDocument()
    expect(screen.getByTestId('kitchen-elapsed-ord-old')).toHaveTextContent('Há 30 min')
    expect(screen.getByTestId('kitchen-elapsed-ord-new')).toHaveTextContent('Há 20 min')
  })

  it('aceitar avança o pedido para "Em preparo"', async () => {
    setupFetch()
    const user = userEvent.setup()
    render(<KitchenView stores={STORES} initialStoreId="centro" />)
    await user.click(await screen.findByRole('button', { name: 'Aceitar' }))
    expect(await screen.findByText(/Pedido #1 · Em preparo/)).toBeInTheDocument()
  })

  it('avançar leva o pedido em preparo para pronto', async () => {
    setupFetch()
    const user = userEvent.setup()
    render(<KitchenView stores={STORES} initialStoreId="centro" />)
    await user.click(await screen.findByRole('button', { name: 'Avançar para pronto' }))
    expect(await screen.findByText(/Pedido #2 · Pronto para retirar/)).toBeInTheDocument()
  })

  it('recusar exige motivo e atualiza o status para cancelado', async () => {
    const fetchFn = setupFetch()
    const user = userEvent.setup()
    render(<KitchenView stores={STORES} initialStoreId="centro" />)
    await user.click(await screen.findByRole('button', { name: 'Recusar' }))
    await user.type(screen.getByPlaceholderText('Ex.: sem ingrediente no momento'), 'Sem mussarela')
    await user.click(screen.getByRole('button', { name: 'Confirmar recusa' }))
    expect(await screen.findByText(/Pedido #1 · Cancelado/)).toBeInTheDocument()
    const rejectCall = fetchFn.mock.calls.find((c) =>
      String(c[0]).includes('/reject'),
    )
    expect(rejectCall).toBeDefined()
    expect(JSON.parse(String((rejectCall?.[1] as RequestInit).body))).toEqual({
      reason: 'Sem mussarela',
    })
  })

  it('imprimir comanda abre a visão de impressão com os itens', async () => {
    setupFetch()
    const user = userEvent.setup()
    render(<KitchenView stores={STORES} initialStoreId="centro" />)
    const printButtons = await screen.findAllByRole('button', { name: 'Imprimir comanda' })
    await user.click(printButtons[0])
    expect(await screen.findByText(/Comanda — Pedido #1/)).toBeInTheDocument()
    const ticket = screen.getByLabelText('Comanda para impressão')
    expect(within(ticket).getByText(/Margherita × 2/)).toBeInTheDocument()
    expect(within(ticket).getByRole('button', { name: 'Imprimir' })).toBeInTheDocument()
  })
})
