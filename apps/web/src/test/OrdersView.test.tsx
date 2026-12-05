import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import OrdersView from '../components/OrdersView'
import type { Order, OrderSummary } from '../lib/checkout'
import { ACCESS_TOKEN_KEY } from '../lib/auth'

const ORDER_SUMMARIES: OrderSummary[] = [
  {
    orderId: 'ord-1',
    number: 42,
    status: 'confirmed',
    storeId: 'centro',
    fulfillment: 'delivery',
    total: 59.9,
    etaMinutes: 50,
    paymentMethod: 'pix',
    paymentStatus: 'paid',
    createdAt: '2026-12-05T20:00:00.000Z',
  },
  {
    orderId: 'ord-2',
    number: 41,
    status: 'awaiting_payment',
    storeId: 'centro',
    fulfillment: 'pickup',
    total: 49.9,
    etaMinutes: 25,
    paymentMethod: 'cash_on_delivery',
    paymentStatus: 'to_pay_on_delivery',
    createdAt: '2026-12-05T19:00:00.000Z',
  },
]

const ORDER_DETAIL: Order = {
  orderId: 'ord-1',
  number: 42,
  status: 'confirmed',
  storeId: 'centro',
  fulfillment: 'delivery',
  subtotal: 54.9,
  deliveryFee: 5,
  total: 59.9,
  etaMinutes: 50,
  etaLabel: '40–60 min',
  payment: { method: 'pix', status: 'paid' },
  items: [
    {
      cartItemId: 'ci-1',
      description: 'Calabresa',
      quantity: 1,
      unitPrice: 54.9,
      total: 54.9,
    },
  ],
  createdAt: '2026-12-05T20:00:00.000Z',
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
  const fetchFn = vi.fn((url: string) => {
    if (url === '/api/orders') return Promise.resolve(jsonResponse(ORDER_SUMMARIES))
    if (url === '/api/orders/ord-1') return Promise.resolve(jsonResponse(ORDER_DETAIL))
    if (url === '/api/orders/ord-2')
      return Promise.resolve(
        jsonResponse({
          ...ORDER_DETAIL,
          orderId: 'ord-2',
          number: 41,
          status: 'awaiting_payment',
          fulfillment: 'pickup',
          subtotal: 49.9,
          deliveryFee: 0,
          total: 49.9,
          etaMinutes: 25,
          etaLabel: '25 min',
          payment: {
            method: 'cash_on_delivery',
            status: 'to_pay_on_delivery',
            changeFor: 100,
          },
        }),
      )
    throw new Error(`URL não mockada: ${url}`)
  }) as unknown as typeof fetch
  vi.stubGlobal('fetch', fetchFn)
})

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('Meus pedidos (S3)', () => {
  it('lista os pedidos com status e total', async () => {
    render(<OrdersView />)

    expect(await screen.findByText(/Pedido #42 · Confirmado/)).toBeInTheDocument()
    expect(screen.getByText(/Pedido #41 · Aguardando pagamento/)).toBeInTheDocument()
    expect(screen.getByText(/Entrega · Pix · R\$ 59,90/)).toBeInTheDocument()
    expect(screen.getByText(/Retirada · Dinheiro na entrega · R\$ 49,90/)).toBeInTheDocument()
  })

  it('detalhe mostra itens, totais, ETA e troco', async () => {
    const user = userEvent.setup()
    render(<OrdersView />)

    const buttons = await screen.findAllByRole('button', { name: /Ver detalhe/i })
    await user.click(buttons[0])

    expect(await screen.findByTestId('order-detail-status')).toHaveTextContent(
      'Status: Confirmado',
    )
    expect(screen.getByText(/Calabresa × 1 — R\$ 54,90/)).toBeInTheDocument()
    expect(screen.getByText('Total: R$ 59,90')).toBeInTheDocument()
    expect(screen.getByText(/Entrega em casa · 40–60 min/)).toBeInTheDocument()
  })

  it('lista vazia informa que não há pedidos', async () => {
    const fetchFn = vi.fn(() => Promise.resolve(jsonResponse([]))) as unknown as typeof fetch
    vi.stubGlobal('fetch', fetchFn)
    render(<OrdersView />)

    expect(await screen.findByText(/ainda não fez nenhum pedido/)).toBeInTheDocument()
  })
})
