// Cliente S4 (Sprint S4 — US-505/601/602/603/1001/1002/1003).
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  acceptKitchenOrder,
  advanceKitchenOrder,
  cancelOrder,
  cancelRefundRule,
  cancelResultMessage,
  confirmPickup,
  createMenuItem,
  createPromotion,
  fetchDeliveryZones,
  fetchKitchenQueue,
  fetchOrderDelivery,
  fetchOrderTicket,
  formatElapsed,
  isCancellable,
  listPromotions,
  rejectKitchenOrder,
  toggleMenuItemAvailability,
  updateMenuItem,
  zoneForDistance,
  type DeliveryZone,
  type KitchenOrder,
} from '../lib/s4'
import { ACCESS_TOKEN_KEY } from '../lib/auth'
import { ApiError } from '../lib/api'

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

function mockFetch(handler: (url: string, init?: RequestInit) => Response | Promise<Response>) {
  return vi.fn((url: string, init?: RequestInit) =>
    Promise.resolve(handler(url, init)),
  ) as unknown as typeof fetch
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

const ZONES: DeliveryZone[] = [
  { id: 'z1', storeId: 'centro', minKm: 0, maxKm: 3, fee: 5, active: true },
  { id: 'z2', storeId: 'centro', minKm: 3, maxKm: 6, fee: 8, active: true },
]

const QUEUE: KitchenOrder[] = [
  {
    orderId: 'ord-new',
    number: 2,
    status: 'confirmed',
    fulfillment: 'delivery',
    createdAt: '2026-12-05T20:10:00.000Z',
    items: [{ description: 'Calabresa', quantity: 1 }],
    total: 59.9,
    paymentMethod: 'pix',
  },
  {
    orderId: 'ord-old',
    number: 1,
    status: 'preparing',
    fulfillment: 'pickup',
    createdAt: '2026-12-05T20:00:00.000Z',
    items: [{ description: 'Margherita', quantity: 2 }],
    total: 99.8,
    paymentMethod: 'cash_on_delivery',
    pickupCode: '1234',
  },
]

beforeEach(() => {
  localStorage.clear()
  localStorage.setItem(ACCESS_TOKEN_KEY, 'access-1')
})

afterEach(() => {
  vi.restoreAllMocks()
})

describe('US-505 — cancelamento', () => {
  it('cancela o pedido e devolve o estorno (resposta aninhada {order, refund})', async () => {
    const fetchFn = mockFetch((url, init) => {
      expect(url).toBe('/api/orders/ord-1/cancel')
      expect(init?.method).toBe('POST')
      return jsonResponse({
        order: { orderId: 'ord-1', number: 42, status: 'refunded' },
        refund: { id: 'ref-1', method: 'pix', amount: 59.9, status: 'approved' },
      })
    })
    const result = await cancelOrder('ord-1', fetchFn)
    expect(result.status).toBe('refunded')
    expect(result.refund?.amount).toBe(59.9)
    expect(cancelResultMessage(result)).toContain('Estorno de R$')
    expect(cancelResultMessage(result)).toContain('aprovado')
  })

  it('regra de estorno: Pix/cartão estornam, pagamento na entrega não cobra nada', () => {
    expect(cancelRefundRule('pix')).toContain('estornado automaticamente')
    expect(cancelRefundRule('card')).toContain('estornado automaticamente')
    expect(cancelRefundRule('cash_on_delivery')).toContain('Nenhum valor foi cobrado')
  })

  it('só é cancelável pelo cliente antes do preparo (regra do BFF)', () => {
    expect(isCancellable('awaiting_payment')).toBe(true)
    expect(isCancellable('confirmed')).toBe(true)
    // preparing em diante só o admin cancela.
    expect(isCancellable('preparing')).toBe(false)
    expect(isCancellable('ready')).toBe(false)
    expect(isCancellable('out_for_delivery')).toBe(false)
    expect(isCancellable('delivered')).toBe(false)
    expect(isCancellable('cancelled')).toBe(false)
    expect(isCancellable('refunded')).toBe(false)
  })

  it('erro do BFF ao cancelar vira ApiError com o detalhe', async () => {
    const fetchFn = mockFetch(() =>
      jsonResponse({ error: 'cannot_cancel', detail: 'Pedido já saiu para entrega.' }, 400),
    )
    await expect(cancelOrder('ord-1', fetchFn)).rejects.toThrow(ApiError)
    await expect(cancelOrder('ord-1', fetchFn)).rejects.toThrow('já saiu para entrega')
  })
})

describe('US-601 — zonas de entrega', () => {
  it('lista as zonas da loja com a taxa de cada faixa', async () => {
    const fetchFn = mockFetch((url) => {
      expect(url).toBe('/api/stores/centro/delivery-zones')
      return jsonResponse(ZONES)
    })
    const zones = await fetchDeliveryZones('centro', fetchFn)
    expect(zones).toHaveLength(2)
    expect(zones[0].fee).toBe(5)
  })

  it('zona por distância: dentro da faixa, fora da área quando não há faixa', () => {
    expect(zoneForDistance(ZONES, 2)?.id).toBe('z1')
    expect(zoneForDistance(ZONES, 5)?.id).toBe('z2')
    expect(zoneForDistance(ZONES, 7)).toBeNull()
    expect(zoneForDistance(ZONES, 50)).toBeNull()
  })

  it('entrega terceirizada: 404 vira null (ainda não acionada)', async () => {
    const fetchFn = mockFetch((url) => {
      expect(url).toBe('/api/orders/ord-1/delivery')
      return jsonResponse(
        { error: 'delivery_not_found', detail: 'Este pedido ainda não foi acionado.' },
        404,
      )
    })
    await expect(fetchOrderDelivery('ord-1', fetchFn)).resolves.toBeNull()
  })

  it('entrega terceirizada: parceiro e rastreio quando a caminho', async () => {
    const fetchFn = mockFetch((url) => {
      expect(url).toBe('/api/orders/ord-1/delivery')
      return jsonResponse({
        orderId: 'ord-1',
        partner: 'Entrega Rápida',
        trackingCode: 'ER123456',
        status: 'a caminho',
      })
    })
    const delivery = await fetchOrderDelivery('ord-1', fetchFn)
    expect(delivery?.partner).toBe('Entrega Rápida')
    expect(delivery?.trackingCode).toBe('ER123456')
  })
})

describe('US-1001 — KDS', () => {
  it('fila vem ordenada do mais antigo para o mais novo', async () => {
    const fetchFn = mockFetch((url) => {
      expect(url).toBe('/api/stores/centro/kds/queue')
      return jsonResponse(QUEUE)
    })
    const queue = await fetchKitchenQueue('centro', fetchFn)
    expect(queue[0].orderId).toBe('ord-old')
    expect(queue[1].orderId).toBe('ord-new')
  })

  it('aceitar chama o endpoint de accept do KDS', async () => {
    const fetchFn = mockFetch((url, init) => {
      expect(url).toBe('/api/stores/centro/kds/orders/ord-new/accept')
      expect(init?.method).toBe('POST')
      return jsonResponse({ ...QUEUE[0], status: 'preparing' })
    })
    const updated = await acceptKitchenOrder('centro', 'ord-new', fetchFn)
    expect(updated.status).toBe('preparing')
  })

  it('recusar exige motivo e envia no body', async () => {
    await expect(rejectKitchenOrder('centro', 'ord-new', '   ', mockFetch(() => jsonResponse({})))).rejects.toThrow(
      'Informe o motivo da recusa.',
    )
    const fetchFn = mockFetch(() => jsonResponse({ ...QUEUE[0], status: 'cancelled' }))
    await rejectKitchenOrder('centro', 'ord-new', 'Sem mussarela', fetchFn)
    expect(bodyOf(callsOf(fetchFn)[0])).toEqual({ reason: 'Sem mussarela' })
  })

  it('avançar desembrulha o envelope {order, dispatch} do BFF', async () => {
    const fetchFn = mockFetch((url, init) => {
      expect(url).toBe('/api/stores/centro/kds/orders/ord-old/advance')
      expect(init?.method).toBe('POST')
      return jsonResponse({ order: { ...QUEUE[1], status: 'ready' }, dispatch: null })
    })
    const updated = await advanceKitchenOrder('centro', 'ord-old', fetchFn)
    expect(updated.status).toBe('ready')
  })

  it('tempo decorrido em pt-BR', () => {
    const now = new Date('2026-12-05T20:30:00.000Z')
    expect(formatElapsed('2026-12-05T20:29:30.000Z', now)).toBe('agora mesmo')
    expect(formatElapsed('2026-12-05T20:15:00.000Z', now)).toBe('15 min')
    expect(formatElapsed('2026-12-05T19:10:00.000Z', now)).toBe('1 h 20 min')
  })

  it('comanda do pedido vem de /api/stores/{id}/kds/orders/{id}/ticket', async () => {
    const fetchFn = mockFetch((url) => {
      expect(url).toBe('/api/stores/centro/kds/orders/ord-old/ticket')
      return jsonResponse({
        number: 1,
        storeId: 'centro',
        createdAt: '2026-12-05T20:00:00.000Z',
        status: 'preparing',
        fulfillment: 'pickup',
        items: [{ description: 'Margherita', quantity: 2 }],
        total: 99.8,
        paymentMethod: 'cash_on_delivery',
        pickupCode: '1234',
      })
    })
    const ticket = await fetchOrderTicket('centro', 'ord-old', fetchFn)
    expect(ticket.pickupCode).toBe('1234')
    expect(ticket.orderId).toBe('ord-old')
  })
})

describe('US-603 — confirmação de retirada', () => {
  it('confirma com o código de 4 dígitos na rota do KDS', async () => {
    const fetchFn = mockFetch((url, init) => {
      expect(url).toBe('/api/stores/centro/kds/orders/ord-old/confirm-pickup')
      expect(init?.method).toBe('POST')
      expect(bodyOf([url, init])).toEqual({ code: '1234' })
      return jsonResponse({ ...QUEUE[1], status: 'picked_up' })
    })
    const updated = await confirmPickup('centro', 'ord-old', '1234', fetchFn)
    expect(updated.status).toBe('picked_up')
  })

  it('recusa código que não tem 4 dígitos sem chamar a API', async () => {
    const fetchFn = mockFetch(() => jsonResponse({}))
    await expect(confirmPickup('centro', 'ord-old', '123', fetchFn)).rejects.toThrow('4 dígitos')
    await expect(confirmPickup('centro', 'ord-old', 'abcd', fetchFn)).rejects.toThrow('4 dígitos')
    expect(fetchFn).not.toHaveBeenCalled()
  })
})

describe('US-1002/US-1003 — admin', () => {
  it('pausar/ativar usa o toggle do BFF (sem body — ele inverte o estado)', async () => {
    const fetchFn = mockFetch((url, init) => {
      expect(url).toBe('/api/stores/centro/menu/margherita/toggle-availability')
      expect(init?.method).toBe('POST')
      expect(init?.body).toBeUndefined()
      return jsonResponse({
        id: 'margherita',
        name: 'Margherita',
        description: 'Molho, mussarela e manjericão.',
        price: 49.9,
        category: 'vegetariana',
        available: false,
      })
    })
    const updated = await toggleMenuItemAvailability('centro', 'margherita', fetchFn)
    expect(updated.available).toBe(false)
  })

  it('criar item valida nome e preço antes de chamar a API', async () => {
    const fetchFn = mockFetch(() => jsonResponse({}))
    await expect(
      createMenuItem('centro', { name: ' ', description: '', price: 10, category: 'salgada' }, fetchFn),
    ).rejects.toThrow('nome do item')
    await expect(
      createMenuItem('centro', { name: 'Calabresa', description: '', price: 0, category: 'salgada' }, fetchFn),
    ).rejects.toThrow('preço maior que zero')
    expect(fetchFn).not.toHaveBeenCalled()
  })

  it('editar item envia PUT com os campos alterados', async () => {
    const fetchFn = mockFetch((url, init) => {
      expect(url).toBe('/api/admin/stores/centro/menu/margherita')
      expect(init?.method).toBe('PUT')
      return jsonResponse({
        id: 'margherita',
        name: 'Margherita',
        description: 'Molho, mussarela e manjericão.',
        price: 54.9,
        category: 'vegetariana',
        available: true,
      })
    })
    const updated = await updateMenuItem('centro', 'margherita', { price: 54.9 }, fetchFn)
    expect(updated.price).toBe(54.9)
  })

  it('criar promoção valida nome e desconto percentual', async () => {
    const fetchFn = mockFetch(() => jsonResponse({}))
    await expect(
      createPromotion('centro', { name: 'Promo', discountType: 'percent', discountValue: 0 }, fetchFn),
    ).rejects.toThrow('desconto entre 1% e 100%')
    await expect(
      createPromotion('centro', { name: 'Promo', discountType: 'percent', discountValue: 150 }, fetchFn),
    ).rejects.toThrow('desconto entre 1% e 100%')
    await expect(
      createPromotion('centro', { name: ' ', discountType: 'percent', discountValue: 10 }, fetchFn),
    ).rejects.toThrow('nome da promoção')
    expect(fetchFn).not.toHaveBeenCalled()
  })

  it('lista as promoções da loja no formato do BFF', async () => {
    const fetchFn = mockFetch((url) => {
      expect(url).toBe('/api/admin/stores/centro/promotions')
      return jsonResponse([
        {
          id: 'p1',
          storeId: 'centro',
          name: 'Terça em dobro',
          discountType: 'percent',
          discountValue: 20,
          validFrom: '2026-12-01',
          validTo: '2026-12-31',
          active: true,
        },
      ])
    })
    const promos = await listPromotions('centro', fetchFn)
    expect(promos).toHaveLength(1)
    expect(promos[0].discountValue).toBe(20)
    expect(promos[0].discountType).toBe('percent')
  })
})
