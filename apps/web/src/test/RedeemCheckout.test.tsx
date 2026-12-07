// Resgate de fidelidade no checkout — S6 (US-903).
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import Checkout from '../components/Checkout'
import type { Cart } from '../lib/cart'
import type { Address } from '../lib/auth'
import type { CheckoutPreview, Order } from '../lib/checkout'
import { ACCESS_TOKEN_KEY } from '../lib/auth'

vi.mock('qrcode', () => ({
  default: {
    toDataURL: vi.fn(async () => 'data:image/png;base64,fakeqr'),
  },
}))

const ADDRESSES: Address[] = [
  {
    id: 'addr-1',
    label: 'Casa',
    street: 'Rua A',
    number: '10',
    complement: null,
    neighborhood: 'Centro',
    city: 'São Paulo',
    state: 'SP',
    zipCode: '01000-000',
    latitude: -23.55,
    longitude: -46.63,
    isDefault: true,
    createdAt: '2026-12-05T00:00:00.000Z',
  },
]

const ELIGIBLE_CART: Cart = {
  storeId: 'centro',
  items: [
    {
      id: 'ci-1',
      kind: 'pizza',
      quantity: 1,
      unitPrice: 62.4,
      lineTotal: 62.4,
      flavorIds: ['calabresa'],
      flavorNames: ['Calabresa'],
      size: 'G',
      dough: 'tradicional',
      crust: 'requeijao',
      crustName: 'Requeijão',
      extraIds: [],
      removedIngredients: [],
      notes: null,
    },
  ],
  subtotal: 62.4,
  total: 62.4,
}

const SIZE_M_CART: Cart = {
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
      crust: 'requeijao',
      crustName: 'Requeijão',
      extraIds: [],
      removedIngredients: [],
      notes: null,
    },
  ],
  subtotal: 54.9,
  total: 54.9,
}

const BASE_PREVIEW: CheckoutPreview = {
  storeId: 'centro',
  items: [{ cartItemId: 'ci-1', description: 'Calabresa G', quantity: 1, unitPrice: 62.4, total: 62.4 }],
  subtotal: 62.4,
  deliveryFee: 5,
  total: 67.4,
  minOrder: 25,
  minOrderMet: true,
  etaMinutes: 45,
  etaLabel: '45–60 min',
  blocked: [],
  canCheckout: true,
}

const REDEEM_PREVIEW: CheckoutPreview = {
  ...BASE_PREVIEW,
  total: 5,
  loyaltyDiscount: 62.4,
  discountTotal: 62.4,
  discounts: [{ kind: 'loyalty', name: 'Pizza grátis', amount: 62.4 }],
}

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

function setupFetch(options: { stamps?: number; blockRedeem?: string } = {}) {
  const calls: [string, RequestInit | undefined][] = []
  const fetchFn = vi.fn((url: string, init?: RequestInit) => {
    calls.push([url, init])
    if (url === '/api/account/addresses') {
      return Promise.resolve(jsonResponse(ADDRESSES))
    }
    if (url === '/api/loyalty/me') {
      const stamps = options.stamps ?? 10
      return Promise.resolve(
        jsonResponse({
          stamps,
          goal: 10,
          remaining: Math.max(0, 10 - stamps),
          progressLabel: `${stamps}/10`,
        }),
      )
    }
    if (url === '/api/checkout/preview' && init?.method === 'POST') {
      const body = JSON.parse(String(init.body ?? '{}')) as Record<string, unknown>
      if (body.RedeemLoyalty === true) {
        if (options.blockRedeem) {
          return Promise.resolve(
            jsonResponse({
              ...BASE_PREVIEW,
              blocked: [{ code: options.blockRedeem, detail: '' }],
              canCheckout: false,
            }),
          )
        }
        return Promise.resolve(jsonResponse(REDEEM_PREVIEW))
      }
      return Promise.resolve(jsonResponse(BASE_PREVIEW))
    }
    if (url === '/api/checkout/coupons/validate' && init?.method === 'POST') {
      return Promise.resolve(
        jsonResponse({ valid: true, code: 'PIZZA10', discountType: 'percent', discountValue: 10 }),
      )
    }
    if (url === '/api/checkout/orders' && init?.method === 'POST') {
      return Promise.resolve(
        jsonResponse(
          {
            orderId: 'ord-1',
            number: 42,
            status: 'confirmed',
            storeId: 'centro',
            fulfillment: 'delivery',
            subtotal: 62.4,
            deliveryFee: 5,
            total: 5,
            etaMinutes: 45,
            payment: { method: 'pix', status: 'approved' },
          } as Order,
          201,
        ),
      )
    }
    throw new Error(`URL não mockada: ${url}`)
  }) as unknown as typeof fetch
  vi.stubGlobal('fetch', fetchFn)
  return { calls }
}

function renderCheckout(cart: Cart = ELIGIBLE_CART) {
  return render(
    <Checkout
      storeId="centro"
      storeName="Centro"
      cart={cart}
      onCartChanged={() => undefined}
      onGoAddresses={() => undefined}
      onViewOrders={() => undefined}
      onBackToMenu={() => undefined}
    />,
  )
}

async function goToReview(user: ReturnType<typeof userEvent.setup>) {
  await user.click(screen.getByRole('button', { name: /Continuar para o pagamento/i }))
  await user.click(screen.getByRole('button', { name: /Continuar para a revisão/i }))
  await screen.findByTestId('preview-subtotal', {}, { timeout: 3000 })
}

async function acknowledgeNewTotal(user: ReturnType<typeof userEvent.setup>) {
  const acknowledge = screen.queryByRole('button', { name: /Confirmar o novo total/i })
  if (acknowledge) await user.click(acknowledge)
}

beforeEach(() => {
  localStorage.clear()
  localStorage.setItem(ACCESS_TOKEN_KEY, 'access-1')
})

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('Resgate de fidelidade no checkout (S6)', () => {
  it('mostra o toggle com 10 selos e carrinho elegível; ao ativar, mostra o desconto e o frete continua', async () => {
    const user = userEvent.setup()
    setupFetch()
    renderCheckout()
    await goToReview(user)

    const toggle = await screen.findByRole('checkbox', {
      name: /Usar meus 10 selos — pizza grátis/i,
    })
    await user.click(toggle)

    expect(await screen.findByText(/Pizza grátis \(fidelidade\): −R\$ 62,40/)).toBeInTheDocument()
    expect(screen.getByTestId('preview-total')).toHaveTextContent('R$ 5,00')
    expect(screen.getByTestId('preview-delivery-fee')).toHaveTextContent('R$ 5,00')
  })

  it('o resgate vai no create como RedeemLoyalty=true', async () => {
    const user = userEvent.setup()
    const { calls } = setupFetch()
    renderCheckout()
    await goToReview(user)

    await user.click(
      await screen.findByRole('checkbox', { name: /Usar meus 10 selos — pizza grátis/i }),
    )
    await screen.findByText(/Pizza grátis \(fidelidade\): −R\$ 62,40/)
    await acknowledgeNewTotal(user)

    await user.click(screen.getByRole('button', { name: /Confirmar pedido/i }))
    expect(await screen.findByText(/Pedido confirmado!/)).toBeInTheDocument()

    const createCall = calls.find(
      ([url, init]) => url === '/api/checkout/orders' && init?.method === 'POST',
    )
    expect(createCall).toBeDefined()
    const body = JSON.parse(String(createCall?.[1]?.body ?? '{}')) as Record<string, unknown>
    expect(body.RedeemLoyalty).toBe(true)
  })

  it('sem resgate, nada de RedeemLoyalty no preview nem no create', async () => {
    const user = userEvent.setup()
    const { calls } = setupFetch()
    renderCheckout()
    await goToReview(user)

    expect(screen.getByTestId('preview-total')).toHaveTextContent('R$ 67,40')
    await user.click(screen.getByRole('button', { name: /Confirmar pedido/i }))
    expect(await screen.findByText(/Pedido confirmado!/)).toBeInTheDocument()

    const previewCalls = calls.filter(
      ([url, init]) => url === '/api/checkout/preview' && init?.method === 'POST',
    )
    for (const [, init] of previewCalls) {
      const body = JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown>
      expect(body).not.toHaveProperty('RedeemLoyalty')
    }
  })

  it('carrinho inelegível (tamanho M) não mostra o toggle', async () => {
    const user = userEvent.setup()
    setupFetch()
    renderCheckout(SIZE_M_CART)
    await goToReview(user)

    expect(
      screen.queryByRole('checkbox', { name: /Usar meus 10 selos — pizza grátis/i }),
    ).not.toBeInTheDocument()
  })

  it('com menos de 10 selos não mostra o toggle', async () => {
    const user = userEvent.setup()
    setupFetch({ stamps: 6 })
    renderCheckout()
    await goToReview(user)

    expect(
      screen.queryByRole('checkbox', { name: /Usar meus 10 selos — pizza grátis/i }),
    ).not.toBeInTheDocument()
  })

  it('bloqueio do BFF (selos insuficientes) aparece em pt-BR e desabilita a confirmação', async () => {
    const user = userEvent.setup()
    setupFetch({ blockRedeem: 'loyalty_not_enough_stamps' })
    renderCheckout()
    await goToReview(user)

    await user.click(
      await screen.findByRole('checkbox', { name: /Usar meus 10 selos — pizza grátis/i }),
    )
    expect(await screen.findByText(/ainda não tem 10 selos para resgatar/i)).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /Confirmar pedido/i })).toBeDisabled()
  })

  it('com cupom aplicado, ativar o resgate avisa que não dá para combinar', async () => {
    const user = userEvent.setup()
    setupFetch()
    renderCheckout()
    await goToReview(user)

    await user.type(screen.getByLabelText('Cupom'), 'PIZZA10')
    await user.click(screen.getByRole('button', { name: /Aplicar/i }))
    expect(await screen.findByText(/Cupom PIZZA10 aplicado/)).toBeInTheDocument()

    await user.click(
      screen.getByRole('checkbox', { name: /Usar meus 10 selos — pizza grátis/i }),
    )
    expect(await screen.findByText(/não pode ser combinado com o resgate/i)).toBeInTheDocument()
  })
})
