// Meus pedidos — S4 (US-505/602/603): cancelar, código de retirada/QR, rastreio.
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import OrdersView from '../components/OrdersView'
import type { Order, OrderSummary } from '../lib/checkout'
import { ACCESS_TOKEN_KEY } from '../lib/auth'

vi.mock('qrcode', () => ({
  default: {
    toDataURL: vi.fn(async () => 'data:image/png;base64,fakeqr'),
  },
}))

const SUMMARIES: OrderSummary[] = [
  {
    orderId: 'ord-1',
    number: 42,
    status: 'confirmed',
    storeId: 'centro',
    fulfillment: 'delivery',
    total: 59.9,
    etaMinutes: 50,
    paymentMethod: 'pix',
    paymentStatus: 'approved',
    createdAt: '2026-12-05T20:00:00.000Z',
  },
  {
    orderId: 'ord-2',
    number: 41,
    status: 'ready',
    storeId: 'centro',
    fulfillment: 'pickup',
    total: 49.9,
    etaMinutes: 25,
    paymentMethod: 'cash_on_delivery',
    paymentStatus: 'to_pay_on_delivery',
    createdAt: '2026-12-05T19:30:00.000Z',
  },
  {
    orderId: 'ord-3',
    number: 40,
    status: 'out_for_delivery',
    storeId: 'centro',
    fulfillment: 'delivery',
    total: 69.9,
    etaMinutes: 20,
    paymentMethod: 'card',
    paymentStatus: 'approved',
    createdAt: '2026-12-05T19:00:00.000Z',
  },
]

function baseOrder(overrides: Partial<Order>): Order {
  return {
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
    payment: { method: 'pix', status: 'approved' },
    items: [{ cartItemId: 'ci-1', description: 'Calabresa', quantity: 1, unitPrice: 54.9, total: 54.9 }],
    createdAt: '2026-12-05T20:00:00.000Z',
    ...overrides,
  }
}

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

function setupFetch(cancelHandler?: (url: string, init?: RequestInit) => Response) {
  const fetchFn = vi.fn((url: string, init?: RequestInit) => {
    if (url === '/api/orders') return Promise.resolve(jsonResponse(SUMMARIES))
    if (url === '/api/orders/ord-1') return Promise.resolve(jsonResponse(baseOrder({})))
    if (url === '/api/orders/ord-2') {
      return Promise.resolve(
        jsonResponse(
          baseOrder({
            orderId: 'ord-2',
            number: 41,
            status: 'ready',
            fulfillment: 'pickup',
            subtotal: 49.9,
            deliveryFee: 0,
            total: 49.9,
            etaMinutes: 25,
            etaLabel: '25 min',
            payment: { method: 'cash_on_delivery', status: 'to_pay_on_delivery', changeFor: 100 },
            pickupCode: '1234',
          }),
        ),
      )
    }
    if (url === '/api/orders/ord-3') {
      return Promise.resolve(
        jsonResponse(
          baseOrder({
            orderId: 'ord-3',
            number: 40,
            status: 'out_for_delivery',
            subtotal: 64.9,
            deliveryFee: 5,
            total: 69.9,
            etaMinutes: 20,
            etaLabel: '15–25 min',
            payment: { method: 'card', status: 'approved' },
          }),
        ),
      )
    }
    if (url === '/api/orders/ord-3/delivery') {
      return Promise.resolve(
        jsonResponse({
          orderId: 'ord-3',
          partner: 'Entrega Rápida',
          trackingCode: 'ER123456',
          status: 'a caminho',
        }),
      )
    }
    if (url === '/api/orders/ord-1/cancel' && cancelHandler) {
      return Promise.resolve(cancelHandler(url, init))
    }
    throw new Error(`URL não mockada: ${url}`)
  }) as unknown as typeof fetch
  vi.stubGlobal('fetch', fetchFn)
  return fetchFn
}

beforeEach(() => {
  localStorage.clear()
  localStorage.setItem(ACCESS_TOKEN_KEY, 'access-1')
})

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

async function openDetail(orderIndex: number) {
  const user = userEvent.setup()
  render(<OrdersView />)
  const buttons = await screen.findAllByRole('button', { name: /Ver detalhe/i })
  await user.click(buttons[orderIndex])
  return user
}

describe('Meus pedidos (S4)', () => {
  it('cancelar pede confirmação, mostra a regra de estorno e o resultado', async () => {
    const fetchFn = setupFetch(() =>
      jsonResponse({
        order: { orderId: 'ord-1', number: 42, status: 'refunded' },
        refund: { id: 'ref-1', method: 'pix', amount: 59.9, status: 'approved' },
      }),
    )
    const user = await openDetail(0)

    await user.click(screen.getByRole('button', { name: /Cancelar pedido/i }))
    expect(
      screen.getByText(/estornado automaticamente para a conta de origem/i),
    ).toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: /Sim, cancelar pedido/i }))
    await waitFor(() => {
      expect(screen.getByText(/Pedido cancelado\. Estorno de R\$/)).toBeInTheDocument()
    })
    expect(screen.getByTestId('order-detail-status')).toHaveTextContent(
      'Status: Cancelado (estornado)',
    )
    expect(fetchFn).toHaveBeenCalledWith(
      '/api/orders/ord-1/cancel',
      expect.objectContaining({ method: 'POST' }),
    )
  })

  it('erro do BFF ao cancelar aparece em pt-BR e o pedido segue ativo', async () => {
    setupFetch(() =>
      jsonResponse({ error: 'cannot_cancel', detail: 'Pedido já saiu para entrega.' }, 400),
    )
    const user = await openDetail(0)

    await user.click(screen.getByRole('button', { name: /Cancelar pedido/i }))
    await user.click(screen.getByRole('button', { name: /Sim, cancelar pedido/i }))
    expect(await screen.findByText(/já saiu para entrega/)).toBeInTheDocument()
    expect(screen.getByTestId('order-detail-status')).toHaveTextContent('Status: Confirmado')
  })

  it('retirada pronta mostra o código de 4 dígitos GRANDE, o QR e o aviso', async () => {
    setupFetch()
    await openDetail(1)
    expect(await screen.findByTestId('pickup-code')).toHaveTextContent('1234')
    expect(screen.getByAltText(/QR Code do código de retirada/i)).toBeInTheDocument()
    expect(screen.getByText(/apresente o código abaixo no balcão/)).toBeInTheDocument()
  })

  it('pedido a caminho mostra parceiro e código de rastreio', async () => {
    setupFetch()
    await openDetail(2)
    expect(await screen.findByText(/Parceiro de entrega: Entrega Rápida/)).toBeInTheDocument()
    expect(screen.getByText(/Código de rastreio: ER123456/)).toBeInTheDocument()
  })

  it('pedido entregue não mostra botão de cancelar', async () => {
    const fetchFn = vi.fn((url: string) => {
      if (url === '/api/orders') return Promise.resolve(jsonResponse(SUMMARIES))
      if (url === '/api/orders/ord-1') {
        return Promise.resolve(jsonResponse(baseOrder({ status: 'delivered' })))
      }
      throw new Error(`URL não mockada: ${url}`)
    }) as unknown as typeof fetch
    vi.stubGlobal('fetch', fetchFn)
    const user = userEvent.setup()
    render(<OrdersView />)
    const buttons = await screen.findAllByRole('button', { name: /Ver detalhe/i })
    await user.click(buttons[0])
    expect(await screen.findByTestId('order-detail-status')).toHaveTextContent('Status: Entregue')
    expect(screen.queryByRole('button', { name: /Cancelar pedido/i })).not.toBeInTheDocument()
  })
})
