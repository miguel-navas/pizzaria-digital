// Retirada no balcão — tela do atendente (Sprint S4 — US-603).
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import PickupConfirmView from '../components/PickupConfirmView'
import { STORES } from '../data/menu'
import { ACCESS_TOKEN_KEY } from '../lib/auth'

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

function setupFetch() {
  const fetchFn = vi.fn((url: string, init?: RequestInit) => {
    if (url === '/api/stores/centro/kds/queue') {
      return Promise.resolve(
        jsonResponse([
          {
            orderId: 'ord-ready',
            number: 5,
            status: 'ready',
            fulfillment: 'pickup',
            createdAt: new Date().toISOString(),
            items: [{ description: 'Calabresa', quantity: 1 }],
            total: 54.9,
            paymentMethod: 'pix',
            pickupCode: '1234',
          },
          {
            orderId: 'ord-prep',
            number: 6,
            status: 'preparing',
            fulfillment: 'pickup',
            createdAt: new Date().toISOString(),
            items: [{ description: 'Margherita', quantity: 1 }],
            total: 49.9,
            paymentMethod: 'pix',
          },
        ]),
      )
    }
    if (url === '/api/stores/centro/kds/orders/ord-ready/confirm-pickup') {
      expect(init?.method).toBe('POST')
      const body = JSON.parse(String(init?.body ?? '{}')) as { code?: string }
      if (body.code !== '1234') {
        return Promise.resolve(
          jsonResponse({ error: 'invalid_code', detail: 'Código de retirada inválido.' }, 400),
        )
      }
      return Promise.resolve(
        jsonResponse({ orderId: 'ord-ready', number: 5, status: 'picked_up' }),
      )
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

describe('Retirada no balcão (US-603)', () => {
  it('lista só os pedidos de retirada prontos', async () => {
    setupFetch()
    render(<PickupConfirmView stores={STORES} initialStoreId="centro" />)
    expect(await screen.findByText(/Pedido #5/)).toBeInTheDocument()
    expect(screen.queryByText(/Pedido #6/)).not.toBeInTheDocument()
  })

  it('confirma a retirada com o código correto', async () => {
    setupFetch()
    const user = userEvent.setup()
    render(<PickupConfirmView stores={STORES} initialStoreId="centro" />)
    await user.type(await screen.findByLabelText(/Código de retirada/), '1234')
    await user.click(screen.getByRole('button', { name: 'Confirmar retirada' }))
    expect(
      await screen.findByText(/Retirada do pedido #5 confirmada/),
    ).toBeInTheDocument()
    expect(screen.queryByText(/Pedido #5/)).not.toBeInTheDocument()
  })

  it('código errado mostra o erro do BFF em pt-BR', async () => {
    setupFetch()
    const user = userEvent.setup()
    render(<PickupConfirmView stores={STORES} initialStoreId="centro" />)
    await user.type(await screen.findByLabelText(/Código de retirada/), '9999')
    await user.click(screen.getByRole('button', { name: 'Confirmar retirada' }))
    expect(await screen.findByText(/Código de retirada inválido/)).toBeInTheDocument()
    expect(screen.getByText(/Pedido #5/)).toBeInTheDocument()
  })
})
