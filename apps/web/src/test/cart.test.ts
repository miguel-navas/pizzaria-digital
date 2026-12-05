import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  addGuestItem,
  addItem,
  clearCart,
  clearGuestCart,
  estimatePizzaPrice,
  fallbackBuilderOptions,
  fetchBuilderOptions,
  friendlyCartError,
  getCart,
  guestCartItemCount,
  loadGuestCart,
  removeGuestItem,
  removeItem,
  syncCart,
  updateGuestQuantity,
  updateQuantity,
  validateCart,
  GUEST_CART_KEY,
  type BuilderOptions,
  type Cart,
  type GuestCartItem,
} from '../lib/cart'
import { ACCESS_TOKEN_KEY } from '../lib/auth'
import { ApiError } from '../lib/api'

const BUILDER: BuilderOptions = fallbackBuilderOptions('centro')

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

const GUEST_PIZZA: GuestCartItem = {
  kind: 'pizza',
  storeId: 'centro',
  flavorIds: ['margherita', 'calabresa'],
  size: 'G',
  dough: 'fina',
  crust: 'requeijao',
  extraIds: ['bacon'],
  removedIngredients: ['cebola'],
  notes: 'bem passada',
  quantity: 2,
}

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

function mockFetch(handler: (url: string, init?: RequestInit) => Response | Promise<Response>) {
  return vi.fn((url: string, init?: RequestInit) => Promise.resolve(handler(url, init))) as unknown as typeof fetch
}

function bodyOf(call: unknown[]): Record<string, unknown> {
  return JSON.parse(String((call[1] as RequestInit | undefined)?.body ?? '{}')) as Record<
    string,
    unknown
  >
}

function callsOf(fetchFn: unknown): [string, RequestInit | undefined][] {
  return (fetchFn as unknown as ReturnType<typeof vi.fn>).mock.calls as [
    string,
    RequestInit | undefined,
  ][]
}

beforeEach(() => {
  localStorage.clear()
  localStorage.setItem(ACCESS_TOKEN_KEY, 'access-1')
})

afterEach(() => {
  vi.restoreAllMocks()
})

describe('cliente do carrinho (S2)', () => {
  it('fetchBuilderOptions busca as opções do montador da loja', async () => {
    const fetchFn = mockFetch((url) => {
      if (url === '/api/stores/centro/builder') return jsonResponse(BUILDER)
      throw new Error(`URL não mockada: ${url}`)
    })

    const options = await fetchBuilderOptions('centro', fetchFn)

    expect(options.storeId).toBe('centro')
    expect(options.sizes).toHaveLength(3)
    expect(options.sizes.find((s) => s.id === 'G')?.factor).toBe(1.25)
    expect(options.doughs).toEqual(['tradicional', 'fina', 'integral'])
    expect(options.crusts).toHaveLength(4)
    expect(options.extras.find((e) => e.id === 'bacon')?.price).toBe(9)
    expect(options.products.find((p) => p.id === 'refrigerante-2l')?.price).toBe(14)
  })

  it('getCart devolve o carrinho do servidor com Bearer', async () => {
    const fetchFn = mockFetch(() => jsonResponse(SERVER_CART))

    const cart = await getCart(fetchFn)

    expect(cart).toEqual(SERVER_CART)
    expect(cart.subtotal).toBe(66.9)
    expect(cart.total).toBe(66.9)
    const call = callsOf(fetchFn)[0]
    expect(call[0]).toBe('/api/cart')
    expect(call[1]?.headers).toMatchObject({ Authorization: 'Bearer access-1' })
  })

  it('addItem pizza envia a configuração (sem preço) e devolve o carrinho do servidor', async () => {
    const fetchFn = mockFetch((url, init) => {
      if (url === '/api/cart/items' && init?.method === 'POST') return jsonResponse(SERVER_CART, 201)
      throw new Error(`URL não mockada: ${url}`)
    })

    const cart = await addItem(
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
        quantity: 2,
      },
      fetchFn,
    )

    expect(cart).toEqual(SERVER_CART)
    const call = callsOf(fetchFn)[0]
    expect(call[0]).toBe('/api/cart/items')
    expect(bodyOf(call)).toEqual({
      kind: 'pizza',
      storeId: 'centro',
      flavorIds: ['margherita', 'calabresa'],
      size: 'G',
      dough: 'fina',
      crust: 'requeijao',
      extraIds: ['bacon'],
      removedIngredients: ['cebola'],
      notes: 'bem passada',
      quantity: 2,
    })
    // O payload de adicionar NUNCA inclui preço.
    expect(bodyOf(call)).not.toHaveProperty('unitPrice')
    expect(bodyOf(call)).not.toHaveProperty('price')
    expect(bodyOf(call)).not.toHaveProperty('total')
  })

  it('addItem produto envia só storeId, productId e quantidade', async () => {
    const fetchFn = mockFetch(() => jsonResponse(SERVER_CART, 201))

    await addItem({ kind: 'product', storeId: 'centro', productId: 'agua', quantity: 3 }, fetchFn)

    const call = callsOf(fetchFn)[0]
    expect(bodyOf(call)).toEqual({
      kind: 'product',
      storeId: 'centro',
      productId: 'agua',
      quantity: 3,
    })
  })

  it('addItem valida sabores e quantidade no cliente, sem chamar a API', async () => {
    const fetchFn = mockFetch(() => jsonResponse(SERVER_CART, 201))

    await expect(
      addItem({ kind: 'pizza', storeId: 'centro', flavorIds: [], size: 'M' }, fetchFn),
    ).rejects.toThrow(/sabor/i)
    await expect(
      addItem(
        { kind: 'pizza', storeId: 'centro', flavorIds: ['a', 'b', 'c'], size: 'M' },
        fetchFn,
      ),
    ).rejects.toThrow(/dois sabores/i)
    expect(fetchFn).not.toHaveBeenCalled()
  })

  it('updateQuantity, removeItem e clearCart usam as rotas do contrato', async () => {
    const fetchFn = mockFetch((url, init) => {
      const method = init?.method ?? 'GET'
      if (url === '/api/cart/items/ci-1' && method === 'PUT') return jsonResponse(SERVER_CART)
      if (url === '/api/cart/items/ci-2' && method === 'DELETE') return jsonResponse(SERVER_CART)
      if (url === '/api/cart' && method === 'DELETE') return new Response(null, { status: 204 })
      throw new Error(`URL não mockada: ${url} ${method}`)
    })

    await updateQuantity('ci-1', 3, fetchFn)
    await removeItem('ci-2', fetchFn)
    await clearCart(fetchFn)

    expect(callsOf(fetchFn).map(([url, init]) => `${init?.method ?? 'GET'} ${url}`)).toEqual([
      'PUT /api/cart/items/ci-1',
      'DELETE /api/cart/items/ci-2',
      'DELETE /api/cart',
    ])
    expect(bodyOf(callsOf(fetchFn)[0] as unknown[])).toEqual({ quantity: 3 })
  })

  it('updateQuantity rejeita quantidade fora de 1–20 sem chamar a API', async () => {
    const fetchFn = mockFetch(() => jsonResponse(SERVER_CART))

    await expect(updateQuantity('ci-1', 0, fetchFn)).rejects.toThrow(/1 e 20/)
    await expect(updateQuantity('ci-1', 21, fetchFn)).rejects.toThrow(/1 e 20/)
    expect(fetchFn).not.toHaveBeenCalled()
  })

  it('syncCart envia os itens SEM preços e devolve carrinho + pulados', async () => {
    const fetchFn = mockFetch((url, init) => {
      if (url === '/api/cart/sync' && init?.method === 'POST') {
        return jsonResponse({
          cart: SERVER_CART,
          skipped: [{ index: 1, reason: 'item_unavailable' }],
        })
      }
      throw new Error(`URL não mockada: ${url}`)
    })

    const result = await syncCart('centro', [GUEST_PIZZA], fetchFn)

    expect(result.cart).toEqual(SERVER_CART)
    expect(result.skipped).toEqual([{ index: 1, reason: 'item_unavailable' }])
    const call = callsOf(fetchFn)[0]
    expect(bodyOf(call)).toEqual({ storeId: 'centro', items: [GUEST_PIZZA] })
    const sent = JSON.stringify(bodyOf(call))
    expect(sent).not.toMatch(/unitPrice|lineTotal|price|total/)
  })

  it('validateCart devolve totais e divergências do servidor', async () => {
    const fetchFn = mockFetch((url) => {
      if (url === '/api/cart/validate') {
        return jsonResponse({
          subtotal: 66.9,
          total: 66.9,
          items: SERVER_CART.items,
          divergences: [],
        })
      }
      throw new Error(`URL não mockada: ${url}`)
    })

    const result = await validateCart(fetchFn)

    expect(result.subtotal).toBe(66.9)
    expect(result.total).toBe(66.9)
    expect(result.divergences).toEqual([])
  })

  it('friendlyCartError traduz store_mismatch, item_unavailable e 401', () => {
    expect(friendlyCartError(new ApiError(400, 'store_mismatch: outra loja'))).toMatch(
      /outra loja/i,
    )
    expect(friendlyCartError(new ApiError(400, 'item_unavailable'))).toMatch(
      /não está disponível/i,
    )
    expect(friendlyCartError(new ApiError(401, 'expirou'))).toMatch(/sessão expirou/i)
    expect(friendlyCartError(new ApiError(404, 'x'))).toMatch(/loja não encontrada/i)
    expect(friendlyCartError(new ApiError(0, 'offline'))).toMatch(/sem conexão/i)
  })
})

describe('estimativa local do preço da pizza (S2)', () => {
  const sizes = BUILDER.sizes
  const sizeP = sizes.find((s) => s.id === 'P')!
  const sizeM = sizes.find((s) => s.id === 'M')!
  const sizeG = sizes.find((s) => s.id === 'G')!
  const requeijao = BUILDER.crusts.find((c) => c.id === 'requeijao')!
  const bacon = BUILDER.extras.find((e) => e.id === 'bacon')!
  const cebola = BUILDER.extras.find((e) => e.id === 'cebola')!

  it('sabor único M = preço base exato (Price do cardápio JÁ é o preço M)', () => {
    // 54,90 × 1,0 = 54,90 exato — só P/G são arredondados p/ R$ 0,50.
    expect(estimatePizzaPrice([54.9], sizeM)).toBe(54.9)
  })

  it('meio a meio = maior valor entre os sabores (D1), não a soma nem a média', () => {
    // Margherita 49,90 + Calabresa 54,90 → M = 54,90.
    expect(estimatePizzaPrice([49.9, 54.9], sizeM)).toBe(54.9)
    expect(estimatePizzaPrice([59.9, 49.9], sizeM)).toBe(59.9)
  })

  it('tamanho aplica o fator sobre o preço base, arredondado p/ R$ 0,50', () => {
    // 49,90 × 0,8 = 39,92 → 40,00; 49,90 × 1,25 = 62,375 → 62,50.
    expect(estimatePizzaPrice([49.9], sizeP)).toBe(40)
    expect(estimatePizzaPrice([49.9], sizeG)).toBe(62.5)
  })

  it('borda soma o adicional do tamanho (P 6 / M 8 / G 10)', () => {
    expect(estimatePizzaPrice([49.9], sizeP, { crust: requeijao })).toBe(46)
    // Margherita M: 49,90 exato + 8,00 = 57,90.
    expect(estimatePizzaPrice([49.9], sizeM, { crust: requeijao })).toBe(57.9)
    expect(estimatePizzaPrice([49.9], sizeG, { crust: requeijao })).toBe(72.5)
  })

  it('adicionais somam ao preço', () => {
    // Calabresa M: 54,90 exato + bacon 9,00 + cebola 3,00 = 66,90.
    expect(estimatePizzaPrice([54.9], sizeM, { extras: [bacon, cebola] })).toBe(66.9)
  })

  it('quantidade multiplica o total', () => {
    // Meio a meio G: maior 54,90 × 1,25 = 68,625 → 68,50; + borda G 10,00
    // + bacon 9,00 = 87,50 por pizza; × 2 = 175,00.
    expect(
      estimatePizzaPrice([49.9, 54.9], sizeG, { crust: requeijao, extras: [bacon], quantity: 2 }),
    ).toBe(175)
  })

  it('sem sabores, a estimativa é zero', () => {
    expect(estimatePizzaPrice([], sizeM)).toBe(0)
  })
})

describe('carrinho de convidado em localStorage (S2)', () => {
  it('adiciona pizza e produto sem nenhum campo de preço no armazenamento', () => {
    addGuestItem(GUEST_PIZZA)
    addGuestItem({ kind: 'product', storeId: 'centro', productId: 'agua', quantity: 1 })

    const stored = JSON.parse(localStorage.getItem(GUEST_CART_KEY) ?? '[]') as unknown[]
    expect(stored).toHaveLength(2)
    expect(JSON.stringify(stored)).not.toMatch(/unitPrice|lineTotal|price|total|subtotal/)
    expect(loadGuestCart()).toHaveLength(2)
    expect(guestCartItemCount(loadGuestCart())).toBe(3)
  })

  it('mescla item idêntico somando a quantidade (teto 20)', () => {
    addGuestItem(GUEST_PIZZA)
    addGuestItem({ ...GUEST_PIZZA, quantity: 1 })

    const items = loadGuestCart()
    expect(items).toHaveLength(1)
    expect(items[0].quantity).toBe(3)
  })

  it('item de outra loja é recusado (carrinho de convidado é por loja)', () => {
    addGuestItem(GUEST_PIZZA)

    expect(() =>
      addGuestItem({ kind: 'product', storeId: 'jardins', productId: 'agua', quantity: 1 }),
    ).toThrow(/outra loja/i)
    expect(loadGuestCart()).toHaveLength(1)
  })

  it('edita quantidade e remove itens', () => {
    addGuestItem(GUEST_PIZZA)
    addGuestItem({ kind: 'product', storeId: 'centro', productId: 'agua', quantity: 1 })

    updateGuestQuantity(1, 5)
    expect(loadGuestCart()[1].quantity).toBe(5)
    expect(() => updateGuestQuantity(0, 0)).toThrow(/1 e 20/)
    expect(() => updateGuestQuantity(0, 21)).toThrow(/1 e 20/)

    removeGuestItem(0)
    expect(loadGuestCart()).toHaveLength(1)
    expect(loadGuestCart()[0].kind).toBe('product')
  })

  it('clearGuestCart esvazia o armazenamento', () => {
    addGuestItem(GUEST_PIZZA)
    clearGuestCart()
    expect(loadGuestCart()).toEqual([])
    expect(localStorage.getItem(GUEST_CART_KEY)).toBeNull()
  })

  it('conteúdo corrompido no localStorage vira carrinho vazio', () => {
    localStorage.setItem(GUEST_CART_KEY, 'não-json')
    expect(loadGuestCart()).toEqual([])
    localStorage.setItem(GUEST_CART_KEY, JSON.stringify({ nao: 'array' }))
    expect(loadGuestCart()).toEqual([])
  })
})
