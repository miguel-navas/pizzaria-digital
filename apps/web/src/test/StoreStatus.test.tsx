// Horário da loja na vitrine — S6 (US-1004).
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import App from '../App'
import CartView from '../components/CartView'
import { DEMO_MENU, type MenuItem, type Store } from '../data/menu'
import type { Cart } from '../lib/cart'
import { ACCESS_TOKEN_KEY } from '../lib/auth'

function jsonResponse(body: unknown) {
  return new Response(JSON.stringify(body), {
    status: 200,
    headers: { 'Content-Type': 'application/json' },
  })
}

function makeStores(overrides: Partial<Store>[]): Store[] {
  return overrides.map((override, index) => ({
    id: index === 0 ? 'centro' : 'bairro',
    name: index === 0 ? 'Pizzaria Digital — Centro' : 'Pizzaria Digital — Bairro Alto',
    address: 'Rua das Pizzas, 100 — Centro',
    hours: 'Ter–Dom, 18h às 23h',
    status: 'Aberta',
    ...override,
  }))
}

function mockAppFetch(stores: Store[]) {
  const fetchFn = vi.fn(async (url: string) => {
    if (url === '/api/stores') return jsonResponse(stores)
    const homeMatch = url.match(/^\/api\/stores\/([^/]+)\/home$/)
    if (homeMatch) {
      const store = stores.find((s) => s.id === homeMatch[1]) ?? stores[0]
      return jsonResponse({
        store,
        promotions: [],
        categories: ['salgada', 'doce', 'vegetariana'],
        stamps: { current: 0, goal: 10 },
        lastOrder: null,
      })
    }
    const menuMatch = url.match(/^\/api\/stores\/([^/]+)\/menu/)
    if (menuMatch) return jsonResponse(DEMO_MENU as MenuItem[])
    throw new Error(`URL não mockada: ${url}`)
  }) as unknown as typeof fetch
  vi.stubGlobal('fetch', fetchFn)
}

beforeEach(() => {
  localStorage.clear()
})

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('Loja fechada, pausada e em pico (US-1004)', () => {
  it('loja fechada mostra o banner com o horário', async () => {
    mockAppFetch(makeStores([{ openNow: false }]))
    render(<App />)
    await screen.findByTestId('store-info')
    const banner = await screen.findByRole('alert')
    expect(banner).toHaveTextContent(/fechada no momento/i)
    expect(banner).toHaveTextContent(/Ter–Dom, 18h às 23h/)
  })

  it('loja pausada mostra "Loja pausada"', async () => {
    mockAppFetch(makeStores([{ openNow: true, isPaused: true }]))
    render(<App />)
    await screen.findByTestId('store-info')
    expect(await screen.findByRole('alert')).toHaveTextContent(/Loja pausada/i)
  })

  it('loja em pico mostra que o prazo de entrega está maior', async () => {
    mockAppFetch(makeStores([{ openNow: true, peak: true, queueLength: 12 }]))
    render(<App />)
    await screen.findByTestId('store-info')
    expect(await screen.findByText(/Fila cheia — o prazo de entrega está maior/i)).toBeInTheDocument()
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })

  it('loja aberta não mostra banner de fechada nem de fila', async () => {
    mockAppFetch(makeStores([{ openNow: true }]))
    render(<App />)
    await screen.findByTestId('store-info')
    expect(screen.queryByText(/Loja fechada no momento/i)).not.toBeInTheDocument()
    expect(screen.queryByText(/Fila cheia/i)).not.toBeInTheDocument()
  })
})

describe('Carrinho com loja fechada (US-1004)', () => {
  const CART: Cart = {
    storeId: 'centro',
    items: [
      {
        id: 'ci-1',
        kind: 'pizza',
        quantity: 1,
        unitPrice: 54.9,
        lineTotal: 54.9,
        flavorIds: ['calabresa'],
        flavorNames: ['Calabresa'],
        size: 'M',
        dough: 'tradicional',
        crust: null,
        crustName: null,
        extraIds: [],
        removedIngredients: [],
        notes: null,
      },
    ],
    subtotal: 54.9,
    total: 54.9,
  }

  it('desabilita "Finalizar pedido" e mostra o motivo', () => {
    localStorage.setItem(ACCESS_TOKEN_KEY, 'access-1')
    const onCheckout = vi.fn()
    render(
      <CartView
        storeId="centro"
        cart={CART}
        guestItems={[]}
        isLoggedIn
        menu={DEMO_MENU}
        options={null}
        onCartChanged={() => undefined}
        onCheckout={onCheckout}
        storeClosedReason="Loja fechada no momento — a loja não está aceitando pedidos agora."
      />,
    )
    const button = screen.getByRole('button', { name: 'Finalizar pedido' })
    expect(button).toBeDisabled()
    expect(screen.getByText(/Loja fechada no momento/)).toBeInTheDocument()
  })

  it('com a loja aberta, o botão funciona', async () => {
    localStorage.setItem(ACCESS_TOKEN_KEY, 'access-1')
    const onCheckout = vi.fn()
    const user = userEvent.setup()
    render(
      <CartView
        storeId="centro"
        cart={CART}
        guestItems={[]}
        isLoggedIn
        menu={DEMO_MENU}
        options={null}
        onCartChanged={() => undefined}
        onCheckout={onCheckout}
      />,
    )
    const button = screen.getByRole('button', { name: 'Finalizar pedido' })
    expect(button).not.toBeDisabled()
    await user.click(button)
    expect(onCheckout).toHaveBeenCalledTimes(1)
  })
})
