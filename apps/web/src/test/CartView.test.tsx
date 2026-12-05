import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import CartView from '../components/CartView'
import { DEMO_MENU } from '../data/menu'
import {
  addGuestItem,
  fallbackBuilderOptions,
  loadGuestCart,
  type BuilderOptions,
  type Cart,
  type GuestCartItem,
} from '../lib/cart'
import { ACCESS_TOKEN_KEY } from '../lib/auth'

const OPTIONS: BuilderOptions = fallbackBuilderOptions('centro')

const SERVER_CART: Cart = {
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
    {
      id: 'ci-2',
      kind: 'product',
      quantity: 2,
      unitPrice: 6,
      lineTotal: 12,
      productId: 'refrigerante-lata',
      productName: 'Refrigerante lata',
    },
  ],
  subtotal: 66.9,
  total: 66.9,
}

const GUEST_ITEMS: GuestCartItem[] = [
  {
    kind: 'pizza',
    storeId: 'centro',
    flavorIds: ['margherita', 'calabresa'],
    size: 'G',
    dough: 'fina',
    crust: 'requeijao',
    extraIds: ['bacon'],
    removedIngredients: ['cebola'],
    notes: 'bem passada',
    quantity: 1,
  },
  { kind: 'product', storeId: 'centro', productId: 'agua', quantity: 2 },
]

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

function renderCartView(props: Partial<Parameters<typeof CartView>[0]> = {}) {
  const onCartChanged = vi.fn()
  render(
    <CartView
      storeId="centro"
      cart={null}
      guestItems={[]}
      isLoggedIn={false}
      menu={DEMO_MENU}
      options={OPTIONS}
      onCartChanged={onCartChanged}
      {...props}
    />,
  )
  return { onCartChanged }
}

beforeEach(() => {
  localStorage.clear()
  localStorage.setItem(ACCESS_TOKEN_KEY, 'access-1')
})

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('CartView logado — totais do servidor (S2 — US-304/401)', () => {
  it('lista itens com resumo da configuração e totais do servidor', () => {
    renderCartView({ isLoggedIn: true, cart: SERVER_CART })

    expect(screen.getByRole('heading', { name: 'Calabresa' })).toBeInTheDocument()
    expect(screen.getByText(/Tamanho M · massa tradicional · sem borda recheada/)).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Refrigerante lata' })).toBeInTheDocument()
    expect(screen.getByTestId('cart-subtotal')).toHaveTextContent('R$ 66,90')
    expect(screen.getByTestId('cart-total')).toHaveTextContent('R$ 66,90')
    expect(screen.getByText(/totais confirmados pelo servidor/i)).toBeInTheDocument()
  })

  it('aumentar quantidade chama PUT com a nova quantidade', async () => {
    const user = userEvent.setup()
    const fetchFn = vi.fn(async (url: string, init?: RequestInit) => {
      if (url === '/api/cart/items/ci-1' && init?.method === 'PUT') return jsonResponse(SERVER_CART)
      throw new Error(`URL não mockada: ${url}`)
    }) as unknown as typeof fetch
    vi.stubGlobal('fetch', fetchFn)
    const { onCartChanged } = renderCartView({ isLoggedIn: true, cart: SERVER_CART })

    await user.click(screen.getAllByLabelText('Aumentar quantidade')[0])

    await waitFor(() => expect(onCartChanged).toHaveBeenCalled())
    const call = (fetchFn as unknown as ReturnType<typeof vi.fn>).mock.calls[0]
    expect(call[0]).toBe('/api/cart/items/ci-1')
    expect(call[1]?.method).toBe('PUT')
    expect(JSON.parse(String(call[1]?.body))).toEqual({ quantity: 2 })
  })

  it('diminuir quantidade chama PUT e remover chama DELETE', async () => {
    const user = userEvent.setup()
    const fetchFn = vi.fn(async (url: string, init?: RequestInit) => {
      const method = init?.method ?? 'GET'
      if (url === '/api/cart/items/ci-2' && method === 'PUT') return jsonResponse(SERVER_CART)
      if (url === '/api/cart/items/ci-1' && method === 'DELETE') return jsonResponse(SERVER_CART)
      throw new Error(`URL não mockada: ${url} ${method}`)
    }) as unknown as typeof fetch
    vi.stubGlobal('fetch', fetchFn)
    const { onCartChanged } = renderCartView({ isLoggedIn: true, cart: SERVER_CART })

    await user.click(screen.getAllByLabelText('Diminuir quantidade')[1])
    await waitFor(() => expect(onCartChanged).toHaveBeenCalled())
    const putCall = (fetchFn as unknown as ReturnType<typeof vi.fn>).mock.calls[0]
    expect(JSON.parse(String(putCall[1]?.body))).toEqual({ quantity: 1 })

    await user.click(screen.getAllByRole('button', { name: 'Remover' })[0])
    await waitFor(() => expect(onCartChanged).toHaveBeenCalledTimes(2))
    const deleteCall = (fetchFn as unknown as ReturnType<typeof vi.fn>).mock.calls[1]
    expect(deleteCall[0]).toBe('/api/cart/items/ci-1')
    expect(deleteCall[1]?.method).toBe('DELETE')
  })

  it('validar totais chama POST /api/cart/validate e confirma sem divergências', async () => {
    const user = userEvent.setup()
    const fetchFn = vi.fn(async (url: string, init?: RequestInit) => {
      if (url === '/api/cart/validate' && init?.method === 'POST') {
        return jsonResponse({
          subtotal: 66.9,
          total: 66.9,
          items: SERVER_CART.items,
          divergences: [],
        })
      }
      throw new Error(`URL não mockada: ${url}`)
    }) as unknown as typeof fetch
    vi.stubGlobal('fetch', fetchFn)
    renderCartView({ isLoggedIn: true, cart: SERVER_CART })

    await user.click(screen.getByRole('button', { name: 'Validar totais' }))

    await screen.findByText(/totais confirmados pelo servidor — sem divergências/i)
    const call = (fetchFn as unknown as ReturnType<typeof vi.fn>).mock.calls[0]
    expect(call[0]).toBe('/api/cart/validate')
    expect(call[1]?.method).toBe('POST')
  })

  it('validar totais mostra as divergências devolvidas pelo servidor', async () => {
    const user = userEvent.setup()
    const fetchFn = vi.fn(async () =>
      jsonResponse({
        subtotal: 60,
        total: 60,
        items: SERVER_CART.items,
        divergences: [{ itemId: 'ci-1', expected: 49.9, actual: 54.9 }],
      }),
    ) as unknown as typeof fetch
    vi.stubGlobal('fetch', fetchFn)
    renderCartView({ isLoggedIn: true, cart: SERVER_CART })

    await user.click(screen.getByRole('button', { name: 'Validar totais' }))

    await screen.findByText(/1 divergência/i)
  })

  it('limpar carrinho chama DELETE /api/cart', async () => {
    const user = userEvent.setup()
    const fetchFn = vi.fn(async (url: string, init?: RequestInit) => {
      if (url === '/api/cart' && init?.method === 'DELETE') return new Response(null, { status: 204 })
      throw new Error(`URL não mockada: ${url}`)
    }) as unknown as typeof fetch
    vi.stubGlobal('fetch', fetchFn)
    const { onCartChanged } = renderCartView({ isLoggedIn: true, cart: SERVER_CART })

    await user.click(screen.getByRole('button', { name: 'Limpar carrinho' }))

    await waitFor(() => expect(onCartChanged).toHaveBeenCalled())
    expect((fetchFn as unknown as ReturnType<typeof vi.fn>).mock.calls[0][0]).toBe('/api/cart')
  })

  it('sem itens, mostra o estado vazio', () => {
    renderCartView({ isLoggedIn: true, cart: { storeId: 'centro', items: [], subtotal: 0, total: 0 } })

    expect(screen.getByText(/seu carrinho está vazio/i)).toBeInTheDocument()
    expect(screen.getByText(/monte uma pizza/i)).toBeInTheDocument()
  })
})

describe('CartView convidado — estimativas locais (S2)', () => {
  it('lista os itens locais com estimativa e total estimado', () => {
    renderCartView({ guestItems: GUEST_ITEMS })

    // Margherita/Calabresa meio a meio G: maior 54,90 × 1,25 = 68,625 → 68,50
    // + borda requeijão G 10,00 + bacon 9,00 = 87,50; água 4,00 × 2 = 8,00.
    expect(screen.getByRole('heading', { name: /Margherita \/ Calabresa \(meio a meio\)/ })).toBeInTheDocument()
    expect(
      screen.getByText(/Tamanho G · massa fina · borda de Requeijão · extras: Bacon · sem: cebola · obs\.: bem passada/),
    ).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Água' })).toBeInTheDocument()
    expect(screen.getByTestId('cart-total')).toHaveTextContent('R$ 95,50')
    expect(screen.getByText(/estimativa — faça login para confirmar os totais/i)).toBeInTheDocument()
    // Sem login, não há validação no servidor.
    expect(screen.queryByRole('button', { name: 'Validar totais' })).not.toBeInTheDocument()
  })

  it('editar quantidade e remover atualizam o localStorage', async () => {
    const user = userEvent.setup()
    for (const item of GUEST_ITEMS) addGuestItem(item)
    const { onCartChanged } = renderCartView({ guestItems: loadGuestCart() })

    await user.click(screen.getAllByLabelText('Aumentar quantidade')[1])
    expect(loadGuestCart()[1].quantity).toBe(3)
    expect(onCartChanged).toHaveBeenCalled()

    await user.click(screen.getAllByRole('button', { name: 'Remover' })[0])
    expect(loadGuestCart()).toHaveLength(1)
    expect(loadGuestCart()[0].kind).toBe('product')
  })

  it('limpar carrinho de convidado esvazia o localStorage', async () => {
    const user = userEvent.setup()
    for (const item of GUEST_ITEMS) addGuestItem(item)
    renderCartView({ guestItems: loadGuestCart() })

    await user.click(screen.getByRole('button', { name: 'Limpar carrinho' }))

    expect(loadGuestCart()).toEqual([])
  })

  it('sem loja selecionada, pede para escolher uma loja', () => {
    renderCartView({ storeId: null })
    expect(screen.getByText(/escolha uma loja/i)).toBeInTheDocument()
  })
})
