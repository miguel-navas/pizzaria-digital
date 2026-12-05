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

function pixOrder(status: Order['status'] = 'awaiting_payment'): Order {
  return {
    orderId: 'ord-1',
    number: 42,
    status,
    storeId: 'centro',
    fulfillment: 'delivery',
    subtotal: 54.9,
    deliveryFee: 5,
    total: 59.9,
    etaMinutes: 45,
    payment: {
      method: 'pix',
      status: 'pending',
      pixQrCode: null,
      pixCopyPaste: '00020126580014br.gov.bcb.pix0136abc',
      pixExpiresAt: new Date(Date.now() + 30 * 60 * 1000).toISOString(),
    },
  }
}

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

interface MockConfig {
  addresses?: Address[]
  preview?: CheckoutPreview
  createdOrder?: Order
  /** Status devolvidos por GET /api/orders/ord-1, em ordem. */
  polledStatuses?: Order['status'][]
}

function setupFetch(config: MockConfig = {}) {
  const calls: [string, RequestInit | undefined][] = []
  let pollCount = 0
  const fetchFn = vi.fn((url: string, init?: RequestInit) => {
    calls.push([url, init])
    if (url === '/api/account/addresses') {
      return Promise.resolve(jsonResponse(config.addresses ?? ADDRESSES))
    }
    if (url === '/api/checkout/preview' && init?.method === 'POST') {
      return Promise.resolve(jsonResponse(config.preview ?? PREVIEW))
    }
    if (url === '/api/checkout/orders' && init?.method === 'POST') {
      return Promise.resolve(jsonResponse(config.createdOrder ?? pixOrder(), 201))
    }
    if (url === '/api/orders/ord-1') {
      const statuses = config.polledStatuses ?? ['confirmed']
      const status = statuses[Math.min(pollCount, statuses.length - 1)]
      pollCount += 1
      const order = pixOrder(status)
      if (status === 'confirmed') order.payment.status = 'paid'
      return Promise.resolve(jsonResponse(order))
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

/** Espera o debounce do preview (400 ms) e a resposta chegar. */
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

describe('Checkout (S3)', () => {
  it('passo 1: lista os endereços com o padrão pré-selecionado', async () => {
    const user = userEvent.setup()
    setupFetch()
    renderCheckout()

    const radio = (await screen.findByRole('radio', {
      name: /Casa — Rua A, 10/,
    })) as HTMLInputElement
    expect(radio.checked).toBe(true)
    expect(screen.getByText(/\(padrão\)/)).toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: /Continuar para o pagamento/i }))
    expect(screen.getByText('Como você quer pagar?')).toBeInTheDocument()
  })

  it('sem endereço salvo, orienta a cadastrar em "Minha conta"', async () => {
    setupFetch({ addresses: [] })
    renderCheckout()

    expect(await screen.findByText(/ainda não tem endereço cadastrado/)).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /Minha conta/i })).toBeInTheDocument()
  })

  it('preview com bloqueio (abaixo do mínimo) mostra o motivo e desabilita a confirmação', async () => {
    const user = userEvent.setup()
    setupFetch({
      preview: {
        ...PREVIEW,
        total: 20,
        minOrderMet: false,
        canCheckout: false,
        blocked: [{ code: 'below_min_order', detail: 'mínimo R$ 30,00' }],
      },
    })
    renderCheckout()

    await screen.findByRole('radio', { name: /Casa — Rua A, 10/ })
    await goToReview(user)

    expect(await screen.findByText(/abaixo do valor mínimo/)).toBeInTheDocument()
    expect(screen.getByTestId('preview-min-order')).toHaveTextContent('não atingido')
    expect(screen.getByRole('button', { name: /Confirmar pedido/i })).toBeDisabled()
  })

  it('Pix: cria o pedido, mostra QR + copia e cola e avança quando o BFF diz pago', async () => {
    const user = userEvent.setup()
    Object.defineProperty(navigator, 'clipboard', {
      value: { writeText: vi.fn().mockResolvedValue(undefined) },
      configurable: true,
    })
    const { calls } = setupFetch({ polledStatuses: ['awaiting_payment', 'confirmed'] })
    renderCheckout()

    await screen.findByRole('radio', { name: /Casa — Rua A, 10/ })
    await goToReview(user)
    expect(screen.getByTestId('preview-total')).toHaveTextContent('R$ 59,90')
    expect(screen.getByTestId('preview-eta')).toHaveTextContent('45–60 min')

    await user.click(screen.getByRole('button', { name: /Confirmar pedido/i }))
    expect(await screen.findByText('Aguardando pagamento')).toBeInTheDocument()
    expect(screen.getByTestId('pix-copy-paste')).toHaveValue(
      '00020126580014br.gov.bcb.pix0136abc',
    )
    expect(screen.getByTestId('pix-countdown')).toHaveTextContent('expira em')
    expect(await screen.findByRole('img', { name: /QR Code do Pix/i })).toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: /Copiar código/i }))
    expect(screen.getByRole('button', { name: /Código copiado!/i })).toBeInTheDocument()

    // O polling de 5 s consulta o BFF sozinho: a 1ª consulta ainda
    // retorna aguardando; a verificação manual confirma o pagamento.
    await new Promise((resolve) => setTimeout(resolve, 5600))
    const polls = calls.filter(([url]) => url === '/api/orders/ord-1')
    expect(polls.length).toBeGreaterThanOrEqual(1)
    expect(screen.getByText('Aguardando pagamento')).toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: /Já paguei\? Verificar status/i }))
    expect(await screen.findByText('Pedido confirmado!')).toBeInTheDocument()
    expect(screen.getByTestId('confirmed-order-number')).toHaveTextContent('Pedido #42')
  }, 15000)

  it('cartão: envia só o token ao BFF — nunca número/CVV', async () => {
    const user = userEvent.setup()
    const { calls } = setupFetch({
      createdOrder: {
        ...pixOrder(),
        payment: { method: 'card', status: 'processing' },
      },
    })
    renderCheckout()

    await screen.findByRole('radio', { name: /Casa — Rua A, 10/ })
    await user.click(screen.getByRole('button', { name: /Continuar para o pagamento/i }))
    await user.click(screen.getByRole('radio', { name: /Cartão online/ }))
    await user.type(screen.getByLabelText(/Número do cartão/i), '4242424242424242')
    await user.type(screen.getByLabelText(/Nome impresso no cartão/i), 'Miguel Teste')
    await user.type(screen.getByLabelText(/Validade/i), '1230')
    await user.type(screen.getByLabelText(/CVV/i), '123')
    await user.click(screen.getByLabelText(/Vale-refeição \/ vale-alimentação/i))
    await user.click(screen.getByRole('button', { name: /Continuar para a revisão/i }))
    await flushPreview()

    await user.click(screen.getByRole('button', { name: /Confirmar pedido/i }))
    expect(await screen.findByText('Aguardando pagamento')).toBeInTheDocument()

    const createCall = calls.find(([url]) => url === '/api/checkout/orders')
    expect(createCall).toBeDefined()
    const body = JSON.parse(String(createCall?.[1]?.body ?? '{}')) as Record<string, unknown>
    expect(String(body.cardToken)).toMatch(/^tok_dev_4242_/)
    expect(JSON.stringify(body)).not.toContain('4242424242424242')
    expect(body).not.toHaveProperty('cvv')
    expect(body).not.toHaveProperty('cardNumber')
  })

  it('dinheiro: troco abaixo do total é inválido; troco válido confirma com o troco', async () => {
    const user = userEvent.setup()
    setupFetch({
      createdOrder: {
        ...pixOrder('confirmed'),
        payment: { method: 'cash_on_delivery', status: 'to_pay_on_delivery', changeFor: 100 },
      },
    })
    renderCheckout()

    await screen.findByRole('radio', { name: /Casa — Rua A, 10/ })
    await user.click(screen.getByRole('button', { name: /Continuar para o pagamento/i }))
    await user.click(screen.getByRole('radio', { name: /Dinheiro na entrega/ }))
    await user.type(screen.getByLabelText(/Troco para quanto/i), '10')
    expect(await screen.findByText(/O troco precisa ser de pelo menos/)).toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: /Continuar para a revisão/i }))
    await flushPreview()

    expect(screen.getByRole('button', { name: /Confirmar pedido/i })).toBeDisabled()

    await user.click(screen.getByRole('button', { name: /Voltar/i }))
    await user.clear(screen.getByLabelText(/Troco para quanto/i))
    await user.type(screen.getByLabelText(/Troco para quanto/i), '100')
    expect(await screen.findByText(/Troco:\s*R\$\s*40,10/)).toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: /Continuar para a revisão/i }))
    await flushPreview()
    expect(screen.getByRole('button', { name: /Confirmar pedido/i })).toBeEnabled()

    await user.click(screen.getByRole('button', { name: /Confirmar pedido/i }))
    expect(await screen.findByText('Pedido confirmado!')).toBeInTheDocument()
    expect(screen.getByText(/troco para R\$\s*100,00/)).toBeInTheDocument()
  })

  it('preço divergente na revisão: mostra o novo total e pede confirmação de novo', async () => {
    const user = userEvent.setup()
    let previewTotal = 59.9
    const fetchFn = vi.fn((url: string, init?: RequestInit) => {
      if (url === '/api/account/addresses') return Promise.resolve(jsonResponse(ADDRESSES))
      if (url === '/api/checkout/preview' && init?.method === 'POST') {
        return Promise.resolve(jsonResponse({ ...PREVIEW, total: previewTotal }))
      }
      throw new Error(`URL não mockada: ${url}`)
    }) as unknown as typeof fetch
    vi.stubGlobal('fetch', fetchFn)
    renderCheckout()

    await screen.findByRole('radio', { name: /Casa — Rua A, 10/ })
    await goToReview(user)
    expect(screen.getByTestId('preview-total')).toHaveTextContent('R$ 59,90')

    // O servidor repricing: o próximo preview traz total diferente.
    previewTotal = 64.9
    await user.click(screen.getByRole('button', { name: /Atualizar valores/i }))
    await flushPreview()

    expect(await screen.findByText(/O total do pedido mudou para R\$\s*64,90/)).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /Confirmar pedido/i })).toBeDisabled()
    await user.click(
      screen.getByRole('button', { name: /Confirmar o novo total de R\$\s*64,90/i }),
    )
    expect(screen.getByRole('button', { name: /Confirmar pedido/i })).toBeEnabled()
  })
})
