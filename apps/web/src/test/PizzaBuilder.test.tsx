import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import PizzaBuilder from '../components/PizzaBuilder'
import { DEMO_MENU } from '../data/menu'
import {
  fallbackBuilderOptions,
  loadGuestCart,
  GUEST_CART_KEY,
  type BuilderOptions,
  type Cart,
} from '../lib/cart'

const OPTIONS: BuilderOptions = fallbackBuilderOptions('centro')

const SERVER_CART: Cart = {
  storeId: 'centro',
  items: [],
  subtotal: 54.9,
  total: 54.9,
}

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

function renderBuilder(props: Partial<Parameters<typeof PizzaBuilder>[0]> = {}) {
  const onCartChanged = vi.fn()
  render(
    <PizzaBuilder
      storeId="centro"
      menu={DEMO_MENU}
      options={OPTIONS}
      optionsOffline={false}
      isLoggedIn={false}
      cartStoreId={null}
      onCartChanged={onCartChanged}
      {...props}
    />,
  )
  return { onCartChanged }
}

beforeEach(() => {
  localStorage.clear()
})

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('PizzaBuilder (S2 — US-301/302/303)', () => {
  it('mostra sabores, tamanhos, massas, bordas com adicional e adicionais', () => {
    renderBuilder()

    expect(screen.getByLabelText('Sabor')).toHaveTextContent('Margherita')
    expect(screen.getByText(/P — 4 fatias · 1–2 pessoas/)).toBeInTheDocument()
    expect(screen.getByText(/G — 8 fatias · 3–5 pessoas/)).toBeInTheDocument()
    expect(screen.getByLabelText(/Tradicional/)).toBeInTheDocument()
    expect(screen.getByLabelText(/Fina/)).toBeInTheDocument()
    expect(screen.getByLabelText(/Integral/)).toBeInTheDocument()
    expect(screen.getByLabelText(/Sem borda recheada/)).toBeInTheDocument()
    expect(screen.getByLabelText(/Requeijão — \+ R\$ 8,00/)).toBeInTheDocument()
    expect(screen.getByLabelText(/Bacon — \+ R\$ 9,00/)).toBeInTheDocument()
    expect(screen.getByLabelText(/Cebola — \+ R\$ 3,00/)).toBeInTheDocument()
    expect(screen.getByLabelText(/Sem mussarela/)).toBeInTheDocument()
  })

  it('preço ao vivo: sabor único M = preço base exato, com rótulo de estimativa', async () => {
    const user = userEvent.setup()
    renderBuilder()

    // Margherita M: 49,90 exato (Price do cardápio JÁ é o preço M).
    expect(screen.getByTestId('live-price')).toHaveTextContent('R$ 49,90')
    expect(screen.getByText(/estimativa — o total final é confirmado pelo servidor/i)).toBeInTheDocument()

    await user.selectOptions(screen.getByLabelText('Sabor'), 'calabresa')
    expect(screen.getByTestId('live-price')).toHaveTextContent('R$ 54,90')
  })

  it('meio a meio: preço ao vivo é o maior valor entre os sabores (D1)', async () => {
    const user = userEvent.setup()
    renderBuilder()

    await user.click(screen.getByLabelText(/Meio a meio/i))
    // Padrão: Margherita + Calabresa → maior = 54,90.
    expect(screen.getByTestId('live-price')).toHaveTextContent('R$ 54,90')

    await user.selectOptions(screen.getByLabelText('Segundo sabor'), 'chocolate-morango')
    expect(screen.getByTestId('live-price')).toHaveTextContent('R$ 59,90')
  })

  it('borda soma o adicional do tamanho e adicionais somam ao preço', async () => {
    const user = userEvent.setup()
    renderBuilder()

    // Margherita M 49,90 + requeijão M 8,00 = 57,90.
    await user.click(screen.getByLabelText(/Requeijão — \+ R\$ 8,00/))
    expect(screen.getByTestId('live-price')).toHaveTextContent('R$ 57,90')

    // + bacon 9,00 = 66,90.
    await user.click(screen.getByLabelText(/Bacon — \+ R\$ 9,00/))
    expect(screen.getByTestId('live-price')).toHaveTextContent('R$ 66,90')

    // Tamanho G: base 49,90 × 1,25 = 62,375 → 62,50 + borda G 10,00 + bacon 9,00 = 81,50.
    await user.click(screen.getByLabelText(/G — 8 fatias/))
    expect(screen.getByTestId('live-price')).toHaveTextContent('R$ 81,50')
  })

  it('quantidade multiplica a estimativa', async () => {
    const user = userEvent.setup()
    renderBuilder()

    const quantity = screen.getByLabelText('Quantidade')
    await user.clear(quantity)
    await user.type(quantity, '2')
    expect(screen.getByTestId('live-price')).toHaveTextContent('R$ 99,80')
  })

  it('sem login, adiciona ao carrinho de convidado (sem preços) e avisa', async () => {
    const user = userEvent.setup()
    const { onCartChanged } = renderBuilder()

    await user.click(screen.getByRole('button', { name: 'Adicionar ao carrinho' }))

    await screen.findByText(/adicionada ao carrinho \(no aparelho\)/i)
    expect(onCartChanged).toHaveBeenCalled()
    const items = loadGuestCart()
    expect(items).toHaveLength(1)
    expect(items[0]).toMatchObject({
      kind: 'pizza',
      storeId: 'centro',
      flavorIds: ['margherita'],
      size: 'M',
      quantity: 1,
    })
    expect(JSON.stringify(items)).not.toMatch(/unitPrice|lineTotal|price|total/)
  })

  it('sem login, meio a meio com borda, extras, remoção e observação vão ao carrinho local', async () => {
    const user = userEvent.setup()
    renderBuilder()

    await user.click(screen.getByLabelText(/Meio a meio/i))
    await user.selectOptions(screen.getByLabelText('Segundo sabor'), 'calabresa')
    await user.click(screen.getByLabelText(/G — 8 fatias/))
    await user.click(screen.getByLabelText(/Fina/))
    await user.click(screen.getByLabelText(/Catupiry/))
    await user.click(screen.getByLabelText(/Bacon — \+ R\$ 9,00/))
    await user.click(screen.getByLabelText(/Sem cebola/))
    await user.type(screen.getByLabelText('Observações'), 'bem passada')

    await user.click(screen.getByRole('button', { name: 'Adicionar ao carrinho' }))
    await screen.findByText(/adicionada ao carrinho \(no aparelho\)/i)

    const items = loadGuestCart()
    expect(items[0]).toMatchObject({
      kind: 'pizza',
      flavorIds: ['margherita', 'calabresa'],
      size: 'G',
      dough: 'fina',
      crust: 'catupiry',
      extraIds: ['bacon'],
      removedIngredients: ['cebola'],
      notes: 'bem passada',
    })
  })

  it('logado, adiciona via API e usa o carrinho do servidor', async () => {
    const user = userEvent.setup()
    const fetchFn = vi.fn(async (url: string, init?: RequestInit) => {
      if (url === '/api/cart/items' && init?.method === 'POST') return jsonResponse(SERVER_CART, 201)
      throw new Error(`URL não mockada: ${url}`)
    }) as unknown as typeof fetch
    vi.stubGlobal('fetch', fetchFn)
    const { onCartChanged } = renderBuilder({ isLoggedIn: true })

    await user.click(screen.getByRole('button', { name: 'Adicionar ao carrinho' }))

    await screen.findByText('Pizza adicionada ao carrinho.')
    expect(onCartChanged).toHaveBeenCalled()
    const call = (fetchFn as unknown as ReturnType<typeof vi.fn>).mock.calls[0]
    expect(call[0]).toBe('/api/cart/items')
    const body = JSON.parse(String((call[1] as RequestInit).body)) as Record<string, unknown>
    expect(body).toMatchObject({ kind: 'pizza', storeId: 'centro', flavorIds: ['margherita'] })
    expect(body).not.toHaveProperty('unitPrice')
    expect(localStorage.getItem(GUEST_CART_KEY)).toBeNull()
  })

  it('carrinho de outra loja: recusa antes de chamar a API, com mensagem amigável', async () => {
    const user = userEvent.setup()
    const fetchFn = vi.fn(async () => jsonResponse(SERVER_CART, 201)) as unknown as typeof fetch
    vi.stubGlobal('fetch', fetchFn)
    renderBuilder({ isLoggedIn: true, cartStoreId: 'jardins' })

    await user.click(screen.getByRole('button', { name: 'Adicionar ao carrinho' }))

    await screen.findByText(/carrinho pertence a outra loja/i)
    expect(fetchFn).not.toHaveBeenCalled()
  })

  it('item indisponível (400 item_unavailable) vira mensagem amigável', async () => {
    const user = userEvent.setup()
    const fetchFn = vi.fn(async () => {
      return jsonResponse({ code: 'item_unavailable', message: 'Sabor pausado.' }, 400)
    }) as unknown as typeof fetch
    vi.stubGlobal('fetch', fetchFn)
    renderBuilder({ isLoggedIn: true })

    await user.click(screen.getByRole('button', { name: 'Adicionar ao carrinho' }))

    await screen.findByText(/não está disponível no momento/i)
    expect(loadGuestCart()).toEqual([])
  })

  it('produto (bebida) pode ser adicionado ao carrinho de convidado', async () => {
    const user = userEvent.setup()
    renderBuilder()

    const addButtons = screen.getAllByRole('button', { name: 'Adicionar' })
    await user.click(addButtons[0])

    await screen.findByText(/adicionado ao carrinho \(no aparelho\)/i)
    const items = loadGuestCart()
    expect(items).toHaveLength(1)
    expect(items[0]).toMatchObject({
      kind: 'product',
      storeId: 'centro',
      productId: 'refrigerante-lata',
      quantity: 1,
    })
  })

  it('sem cardápio, avisa que o montador está indisponível', () => {
    renderBuilder({ menu: [], options: null })
    expect(screen.getByText(/cardápio indisponível/i)).toBeInTheDocument()
  })
})
