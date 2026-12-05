import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  blockMessage,
  createOrder,
  fetchCheckoutPreview,
  friendlyCheckoutError,
  getOrder,
  listOrders,
  orderStatusLabel,
  paymentMethodLabel,
  type CheckoutPreview,
  type Order,
} from '../lib/checkout'
import { ACCESS_TOKEN_KEY } from '../lib/auth'
import { ApiError } from '../lib/api'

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

const ORDER: Order = {
  orderId: 'ord-1',
  number: 42,
  status: 'awaiting_payment',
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
    pixExpiresAt: '2026-12-05T21:00:00.000Z',
  },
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

describe('cliente do checkout (S3)', () => {
  it('fetchCheckoutPreview envia fulfillment, endereço e método, com Bearer', async () => {
    const fetchFn = mockFetch((url) => {
      if (url === '/api/checkout/preview') return jsonResponse(PREVIEW)
      throw new Error(`URL não mockada: ${url}`)
    })

    const preview = await fetchCheckoutPreview(
      { fulfillment: 'delivery', addressId: 'addr-1', paymentMethod: 'pix' },
      fetchFn,
    )

    expect(preview.total).toBe(59.9)
    expect(preview.deliveryFee).toBe(5)
    expect(preview.etaLabel).toBe('45–60 min')
    expect(preview.minOrderMet).toBe(true)
    const call = callsOf(fetchFn)[0]
    expect(call[0]).toBe('/api/checkout/preview')
    expect(call[1]?.headers).toMatchObject({ Authorization: 'Bearer access-1' })
    expect(bodyOf(call)).toEqual({
      fulfillment: 'delivery',
      addressId: 'addr-1',
      paymentMethod: 'pix',
    })
  })

  it('preview para retirada não envia addressId e frete é zero', async () => {
    const pickupPreview: CheckoutPreview = { ...PREVIEW, deliveryFee: 0, total: 54.9 }
    const fetchFn = mockFetch(() => jsonResponse(pickupPreview))

    const preview = await fetchCheckoutPreview(
      { fulfillment: 'pickup', paymentMethod: 'card_on_delivery' },
      fetchFn,
    )

    expect(preview.deliveryFee).toBe(0)
    expect(bodyOf(callsOf(fetchFn)[0])).not.toHaveProperty('addressId')
  })

  it('preview devolve os bloqueios (abaixo do mínimo, item indisponível)', async () => {
    const blockedPreview: CheckoutPreview = {
      ...PREVIEW,
      total: 20,
      minOrderMet: false,
      canCheckout: false,
      blocked: [
        { code: 'below_min_order', detail: 'mínimo R$ 30,00' },
        { code: 'item_unavailable', detail: 'Calabresa' },
      ],
    }
    const fetchFn = mockFetch(() => jsonResponse(blockedPreview))

    const preview = await fetchCheckoutPreview(
      { fulfillment: 'delivery', addressId: 'addr-1', paymentMethod: 'pix' },
      fetchFn,
    )

    expect(preview.canCheckout).toBe(false)
    expect(preview.blocked).toHaveLength(2)
    expect(blockMessage(preview.blocked[0])).toContain('abaixo do valor mínimo')
    expect(blockMessage(preview.blocked[1])).toContain('não está mais disponível')
    expect(blockMessage({ code: 'out_of_delivery_area' })).toContain('fora da área de entrega')
    expect(blockMessage({ code: 'price_changed' })).toContain('preço de um item mudou')
    expect(blockMessage({ code: 'address_without_coordinates' })).toContain('coordenadas')
  })

  it('createOrder envia só o token do cartão (nunca dados brutos)', async () => {
    const fetchFn = mockFetch((url) => {
      if (url === '/api/checkout/orders') return jsonResponse(ORDER, 201)
      throw new Error(`URL não mockada: ${url}`)
    })

    const order = await createOrder(
      {
        fulfillment: 'delivery',
        addressId: 'addr-1',
        paymentMethod: 'card',
        cardToken: 'tok_dev_4242_abc123',
      },
      fetchFn,
    )

    expect(order.orderId).toBe('ord-1')
    expect(order.status).toBe('awaiting_payment')
    const body = bodyOf(callsOf(fetchFn)[0])
    expect(body.cardToken).toBe('tok_dev_4242_abc123')
    expect(body).not.toHaveProperty('cardNumber')
    expect(body).not.toHaveProperty('cvv')
    expect(body).not.toHaveProperty('expiry')
    // O número completo do cartão nunca vai no corpo (só os 4 últimos,
    // dentro do token de demonstração).
    expect(JSON.stringify(body)).not.toContain('4242424242424242')
  })

  it('createOrder com dinheiro envia changeFor', async () => {
    const cashOrder: Order = {
      ...ORDER,
      status: 'confirmed',
      payment: { method: 'cash_on_delivery', status: 'to_pay_on_delivery', changeFor: 100 },
    }
    const fetchFn = mockFetch(() => jsonResponse(cashOrder, 201))

    const order = await createOrder(
      {
        fulfillment: 'delivery',
        addressId: 'addr-1',
        paymentMethod: 'cash_on_delivery',
        changeFor: 100,
      },
      fetchFn,
    )

    expect(order.status).toBe('confirmed')
    expect(bodyOf(callsOf(fetchFn)[0]).changeFor).toBe(100)
  })

  it('listOrders e getOrder usam GET com Bearer', async () => {
    const fetchFn = mockFetch((url) => {
      if (url === '/api/orders') return jsonResponse([ORDER])
      if (url === '/api/orders/ord-1') return jsonResponse({ ...ORDER, status: 'confirmed' })
      throw new Error(`URL não mockada: ${url}`)
    })

    const orders = await listOrders(fetchFn)
    expect(orders).toHaveLength(1)
    expect(orders[0].number).toBe(42)
    const order = await getOrder('ord-1', fetchFn)
    expect(order.status).toBe('confirmed')
    expect(callsOf(fetchFn)[1][0]).toBe('/api/orders/ord-1')
    expect(callsOf(fetchFn)[1][1]?.headers).toMatchObject({ Authorization: 'Bearer access-1' })
  })

  it('friendlyCheckoutError traduz códigos e status', () => {
    expect(friendlyCheckoutError(new ApiError(0, 'x'))).toContain('Sem conexão')
    expect(friendlyCheckoutError(new ApiError(401, 'x'))).toContain('sessão expirou')
    expect(friendlyCheckoutError(new ApiError(404, 'x'))).toContain('não encontrado')
    expect(friendlyCheckoutError(new ApiError(400, 'below_min_order: mínimo'))).toContain(
      'abaixo do valor mínimo',
    )
    expect(friendlyCheckoutError(new Error('falha qualquer'))).toBe('falha qualquer')
  })

  it('rótulos de status e método de pagamento em pt-BR', () => {
    expect(orderStatusLabel('awaiting_payment')).toBe('Aguardando pagamento')
    expect(orderStatusLabel('confirmed')).toBe('Confirmado')
    expect(orderStatusLabel('out_for_delivery')).toBe('Saiu para entrega')
    expect(paymentMethodLabel('pix')).toBe('Pix')
    expect(paymentMethodLabel('cash_on_delivery')).toBe('Dinheiro na entrega')
    expect(paymentMethodLabel('card_on_delivery')).toBe('Cartão na maquininha')
  })
})
