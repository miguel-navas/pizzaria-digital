// Cupom no checkout — S5 (US-802).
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

const PREVIEW: CheckoutPreview = {
  storeId: 'centro',
  items: [{ cartItemId: 'ci-1', description: 'Calabresa', quantity: 1, unitPrice: 54.9, total: 54.9 }],
  subtotal: 54.9,
  deliveryFee: 5,
  total: 59.9,
  minOrder: 30,
  minOrderMet: true,
  etaMinutes: 45,
  etaLabel: '45–60 min',
  blocked: [],
  canCheckout: true,
}

const PREVIEW_WITH_COUPON: CheckoutPreview = {
  ...PREVIEW,
  total: 49.41,
  promotionDiscount: 5,
  couponDiscount: 5.49,
  discountTotal: 10.49,
  discounts: [
    { kind: 'promotion', name: 'Semana da Pizza', amount: 5 },
    { kind: 'coupon', name: 'Cupom 10%', code: 'PIZZA10', amount: 5.49 },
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
    if (url === '/api/account/addresses') {
      return Promise.resolve(jsonResponse(ADDRESSES))
    }
    if (url === '/api/checkout/preview' && init?.method === 'POST') {
      const body = JSON.parse(String(init.body ?? '{}')) as Record<string, unknown>
      return Promise.resolve(
        jsonResponse(body.couponCode === 'PIZZA10' ? PREVIEW_WITH_COUPON : PREVIEW),
      )
    }
    if (url === '/api/checkout/coupons/validate' && init?.method === 'POST') {
      const body = JSON.parse(String(init.body ?? '{}')) as Record<string, unknown>
      if (body.code === 'PIZZA10') {
        return Promise.resolve(
          jsonResponse({ valid: true, code: 'PIZZA10', discountType: 'percent', discountValue: 10 }),
        )
      }
      return Promise.resolve(jsonResponse({ valid: false, code: body.code, reason: 'expired' }))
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
            subtotal: 54.9,
            deliveryFee: 5,
            total: 49.41,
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

function renderCheckout() {
  return render(
    <Checkout
      storeId="centro"
      storeName="Centro"
      cart={CART}
      onCartChanged={() => undefined}
      onGoAddresses={() => undefined}
      onViewOrders={() => undefined}
      onBackToMenu={() => undefined}
    />,
  )
}

async function flushPreview() {
  await screen.findByTestId('preview-subtotal', {}, { timeout: 3000 }).catch(() => undefined)
}

async function goToReview(user: ReturnType<typeof userEvent.setup>) {
  await user.click(screen.getByRole('button', { name: /Continuar para o pagamento/i }))
  await user.click(screen.getByRole('button', { name: /Continuar para a revisão/i }))
  await flushPreview()
}

beforeEach(() => {
  localStorage.clear()
  localStorage.setItem(ACCESS_TOKEN_KEY, 'access-1')
})

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('Cupom no checkout (S5)', () => {
  it('cupom válido aplica o desconto e o resumo mostra as linhas de desconto', async () => {
    const user = userEvent.setup()
    setupFetch()
    renderCheckout()
    await goToReview(user)

    await user.type(screen.getByLabelText('Cupom'), 'PIZZA10')
    await user.click(screen.getByRole('button', { name: /Aplicar/i }))

    expect(await screen.findByText(/Cupom PIZZA10 aplicado/)).toBeInTheDocument()
    const discountLines = await screen.findAllByTestId('preview-discount', {}, { timeout: 3000 })
    expect(discountLines).toHaveLength(2)
    expect(screen.getByText(/Promoção: Semana da Pizza: −R\$ 5,00/)).toBeInTheDocument()
    expect(screen.getByText(/Cupom PIZZA10: −R\$ 5,49/)).toBeInTheDocument()
    expect(screen.getByTestId('preview-total')).toHaveTextContent('R$ 49,41')
  })

  it('cupom inválido mostra o motivo em pt-BR e não aplica nada', async () => {
    const user = userEvent.setup()
    setupFetch()
    renderCheckout()
    await goToReview(user)

    await user.type(screen.getByLabelText('Cupom'), 'EXPIRADO')
    await user.click(screen.getByRole('button', { name: /Aplicar/i }))

    expect(await screen.findByText(/Este cupom expirou/)).toBeInTheDocument()
    expect(screen.queryByText(/Cupom EXPIRADO aplicado/)).not.toBeInTheDocument()
    expect(screen.queryByTestId('preview-discount')).not.toBeInTheDocument()
    expect(screen.getByTestId('preview-total')).toHaveTextContent('R$ 59,90')
  })

  it('o cupom aplicado vai no create do pedido', async () => {
    const user = userEvent.setup()
    const { calls } = setupFetch()
    renderCheckout()
    await goToReview(user)

    await user.type(screen.getByLabelText('Cupom'), 'PIZZA10')
    await user.click(screen.getByRole('button', { name: /Aplicar/i }))
    await screen.findByText(/Cupom PIZZA10 aplicado/)
    await screen.findByTestId('preview-total')

    // O total mudou com o cupom: confirma o novo total antes de confirmar.
    const acknowledge = screen.queryByRole('button', { name: /Confirmar o novo total/i })
    if (acknowledge) await user.click(acknowledge)

    await user.click(screen.getByRole('button', { name: /Confirmar pedido/i }))
    expect(await screen.findByText(/Pedido confirmado!/)).toBeInTheDocument()

    const createCall = calls.find(
      ([url, init]) => url === '/api/checkout/orders' && init?.method === 'POST',
    )
    expect(createCall).toBeDefined()
    const body = JSON.parse(String(createCall?.[1]?.body ?? '{}')) as Record<string, unknown>
    expect(body.couponCode).toBe('PIZZA10')
  })

  it('sem cupom, nada muda: sem linhas de desconto e sem couponCode no create', async () => {
    const user = userEvent.setup()
    const { calls } = setupFetch()
    renderCheckout()
    await goToReview(user)

    expect(screen.queryByTestId('preview-discount')).not.toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: /Confirmar pedido/i }))
    expect(await screen.findByText(/Pedido confirmado!/)).toBeInTheDocument()

    const createCall = calls.find(
      ([url, init]) => url === '/api/checkout/orders' && init?.method === 'POST',
    )
    const body = JSON.parse(String(createCall?.[1]?.body ?? '{}')) as Record<string, unknown>
    expect(body).not.toHaveProperty('couponCode')
    const previewCalls = calls.filter(
      ([url, init]) => url === '/api/checkout/preview' && init?.method === 'POST',
    )
    for (const [, init] of previewCalls) {
      const previewBody = JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown>
      expect(previewBody).not.toHaveProperty('couponCode')
    }
  })
})
