// Cliente S5 (Sprint S5 — US-701/702/703/704/802/901/902).
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  couponReasonMessage,
  deletePushSubscription,
  deliveryEventLabel,
  discountLineLabel,
  fetchLoyalty,
  fetchLoyaltyStatement,
  fetchOrderNotifications,
  fetchOrderTimeline,
  fetchVapidPublicKey,
  formatShortDate,
  formatTimelineTime,
  listPushDeliveries,
  notificationChannelLabel,
  notificationKindLabel,
  pushSubscriptionPayload,
  registerPushSubscription,
  urlBase64ToUint8Array,
  validateCoupon,
  type CouponValidation,
  type OrderTimeline,
} from '../lib/s5'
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

const TIMELINE: OrderTimeline = {
  orderId: 'ord-1',
  number: 42,
  status: 'preparing',
  fulfillment: 'delivery',
  etaMinutes: 40,
  etaLabel: '30–50 min',
  partner: 'Entrega Rápida',
  trackingCode: 'ER123456',
  timeline: [
    { status: 'confirmed', at: '2026-12-05T20:00:00.000Z', label: 'Pedido confirmado' },
    { status: 'preparing', at: '2026-12-05T20:10:00.000Z', label: 'Em preparo' },
  ],
}

beforeEach(() => {
  localStorage.clear()
  localStorage.setItem(ACCESS_TOKEN_KEY, 'access-1')
})

afterEach(() => {
  vi.restoreAllMocks()
})

describe('US-701 — linha do tempo', () => {
  it('busca a timeline do pedido com ETA e rastreio', async () => {
    const fetchFn = mockFetch((url) => {
      expect(url).toBe('/api/orders/ord-1/timeline')
      return jsonResponse(TIMELINE)
    })
    const result = await fetchOrderTimeline('ord-1', fetchFn)
    expect(result.status).toBe('preparing')
    expect(result.trackingCode).toBe('ER123456')
    expect(result.timeline).toHaveLength(2)
    expect(result.timeline[1].label).toBe('Em preparo')
  })

  it('resposta sem timeline é inválida', async () => {
    const fetchFn = mockFetch(() => jsonResponse({ orderId: 'ord-1', status: 'confirmed' }))
    await expect(fetchOrderTimeline('ord-1', fetchFn)).rejects.toBeInstanceOf(ApiError)
  })

  it('rótulo dos eventos do parceiro (formato real: collected/delivered)', () => {
    expect(deliveryEventLabel('collected')).toBe('Pedido coletado')
    expect(deliveryEventLabel('delivered')).toBe('Pedido entregue')
    expect(deliveryEventLabel('outro_evento')).toBe('outro_evento')
  })

  it('formata horário e data curta em pt-BR', () => {
    const expectedTime = new Date('2026-12-05T20:10:00.000Z').toLocaleTimeString('pt-BR', {
      hour: '2-digit',
      minute: '2-digit',
    })
    expect(formatTimelineTime('2026-12-05T20:10:00.000Z')).toBe(expectedTime)
    expect(formatShortDate('2026-12-05T20:10:00.000Z')).toBe(
      new Date('2026-12-05T20:10:00.000Z').toLocaleDateString('pt-BR'),
    )
    expect(formatTimelineTime('não-data')).toBe('')
  })
})

describe('US-704 — notificações enviadas', () => {
  it('lista canal, tipo, conteúdo e horário', async () => {
    const fetchFn = mockFetch((url) => {
      expect(url).toBe('/api/orders/ord-1/notifications')
      return jsonResponse([
        {
          channel: 'push',
          kind: 'order_confirmed',
          content: 'Pedido #42 confirmado!',
          sentAt: '2026-12-05T20:00:00.000Z',
        },
        {
          channel: 'whatsapp',
          kind: 'order_ready',
          content: 'Seu pedido está pronto.',
          sentAt: '2026-12-05T20:25:00.000Z',
        },
      ])
    })
    const list = await fetchOrderNotifications('ord-1', fetchFn)
    expect(list).toHaveLength(2)
    expect(list[0].channel).toBe('push')
    expect(list[1].kind).toBe('order_ready')
  })

  it('404 vira lista vazia (sem notificações registradas)', async () => {
    const fetchFn = mockFetch(() => jsonResponse({ error: 'not_found' }, 404))
    await expect(fetchOrderNotifications('ord-1', fetchFn)).resolves.toEqual([])
  })

  it('rótulos de canal e tipo em pt-BR', () => {
    expect(notificationChannelLabel('push')).toBe('Push')
    expect(notificationChannelLabel('whatsapp')).toBe('WhatsApp')
    expect(notificationChannelLabel('email')).toBe('E-mail')
    expect(notificationKindLabel('order_ready')).toBe('Pedido pronto')
    expect(notificationKindLabel('payment_approved')).toBe('Pagamento aprovado')
    expect(notificationKindLabel('kind_desconhecido')).toBe('kind_desconhecido')
  })
})

describe('US-703 — Web Push', () => {
  it('busca a chave VAPID pública', async () => {
    const fetchFn = mockFetch((url) => {
      expect(url).toBe('/api/push/vapid-public-key')
      return jsonResponse({ publicKey: 'BEEF' })
    })
    await expect(fetchVapidPublicKey(fetchFn)).resolves.toBe('BEEF')
  })

  it('registra e remove a inscrição com endpoint e chaves planas (formato real do BFF)', async () => {
    const fetchFn = mockFetch(() => jsonResponse({ ok: true }))
    await registerPushSubscription(
      { endpoint: 'https://push.example/sub-1', p256dh: 'abc', auth: 'def' },
      fetchFn,
    )
    expect(callsOf(fetchFn)[0][0]).toBe('/api/push/subscriptions')
    expect(callsOf(fetchFn)[0][1]?.method).toBe('POST')
    expect(bodyOf(callsOf(fetchFn)[0])).toEqual({
      endpoint: 'https://push.example/sub-1',
      p256dh: 'abc',
      auth: 'def',
    })

    await deletePushSubscription('https://push.example/sub-1', fetchFn)
    expect(callsOf(fetchFn)[1][1]?.method).toBe('DELETE')
    expect(bodyOf(callsOf(fetchFn)[1])).toEqual({ endpoint: 'https://push.example/sub-1' })
  })

  it('lista os pushes registrados no servidor', async () => {
    const fetchFn = mockFetch((url) => {
      expect(url).toBe('/api/push/deliveries')
      return jsonResponse([
        {
          id: 'pd-1',
          orderId: 'ord-1',
          status: 'sent',
          title: 'Pedido pronto',
          body: 'Seu pedido está pronto para entrega.',
          sentAt: '2026-12-05T20:25:00.000Z',
        },
      ])
    })
    const list = await listPushDeliveries(fetchFn)
    expect(list).toHaveLength(1)
    expect(list[0].title).toBe('Pedido pronto')
    expect(list[0].status).toBe('sent')
  })

  it('converte chave VAPID base64url e extrai as chaves da inscrição', () => {
    const bytes = urlBase64ToUint8Array('AQID')
    expect(Array.from(bytes)).toEqual([1, 2, 3])
    const subscription = {
      endpoint: 'https://push.example/sub-1',
      getKey: (name: string) =>
        name === 'p256dh'
          ? new Uint8Array([1, 2, 3]).buffer
          : new Uint8Array([4, 5]).buffer,
    } as unknown as PushSubscription
    const payload = pushSubscriptionPayload(subscription)
    expect(payload.endpoint).toBe('https://push.example/sub-1')
    expect(payload.p256dh).toBe('AQID')
    expect(payload.auth).toBe('BAU')
  })
})

describe('US-802 — cupom', () => {
  it('valida cupom válido e devolve o desconto', async () => {
    const fetchFn = mockFetch((url, init) => {
      expect(url).toBe('/api/checkout/coupons/validate')
      expect(init?.method).toBe('POST')
      expect(bodyOf([url, init])).toEqual({ code: 'PIZZA10' })
      const result: CouponValidation = {
        valid: true,
        code: 'PIZZA10',
        discountType: 'percent',
        discountValue: 10,
      }
      return jsonResponse(result)
    })
    const result = await validateCoupon('  PIZZA10 ', fetchFn)
    expect(result.valid).toBe(true)
    expect(result.discountType).toBe('percent')
    expect(result.discountValue).toBe(10)
  })

  it('cupom inválido traz o motivo real do BFF; a mensagem é amigável em pt-BR', async () => {
    const fetchFn = mockFetch(() =>
      jsonResponse({ valid: false, code: 'EXPIRADO', reason: 'coupon_expired' }),
    )
    const result = await validateCoupon('EXPIRADO', fetchFn)
    expect(result.valid).toBe(false)
    expect(couponReasonMessage(result.reason)).toBe('Este cupom expirou.')
    expect(couponReasonMessage('coupon_not_found')).toContain('Cupom inválido')
    expect(couponReasonMessage('coupon_limit_reached')).toContain('limite de uso')
    expect(couponReasonMessage('coupon_cpf_limit_reached')).toContain('máximo de vezes')
    expect(couponReasonMessage('coupon_inactive')).toContain('não está mais ativo')
    expect(couponReasonMessage(null)).toContain('Cupom inválido')
  })

  it('código vazio é recusado no cliente', async () => {
    const fetchFn = mockFetch(() => jsonResponse({ valid: false, code: '' }))
    await expect(validateCoupon('   ', fetchFn)).rejects.toThrow('Informe o código do cupom')
    expect(fetchFn).not.toHaveBeenCalled()
  })

  it('rótulo da linha de desconto no resumo', () => {
    expect(
      discountLineLabel({ kind: 'coupon', name: 'Cupom 10%', code: 'PIZZA10', amount: 5.49 }),
    ).toBe('Cupom PIZZA10')
    expect(
      discountLineLabel({ kind: 'promotion', name: 'Semana da Pizza', amount: 5 }),
    ).toBe('Promoção: Semana da Pizza')
  })
})

describe('US-901/US-902 — fidelidade', () => {
  it('progresso de selos com meta de 10', async () => {
    const fetchFn = mockFetch((url) => {
      expect(url).toBe('/api/loyalty/me')
      return jsonResponse({ stamps: 6, goal: 10, remaining: 4, progressLabel: '6/10' })
    })
    const progress = await fetchLoyalty(fetchFn)
    expect(progress.stamps).toBe(6)
    expect(progress.goal).toBe(10)
    expect(progress.remaining).toBe(4)
    expect(progress.progressLabel).toBe('6/10')
  })

  it('extrato de selos com pedido e data', async () => {
    const fetchFn = mockFetch((url) => {
      expect(url).toBe('/api/loyalty/statement')
      return jsonResponse({
        stamps: [
          { orderId: 'ord-9', orderNumber: 41, earnedAt: '2026-12-04T20:00:00.000Z', source: 'order' },
          { orderId: 'ord-8', orderNumber: 40, earnedAt: '2026-12-03T20:00:00.000Z', source: 'order' },
        ],
        total: 2,
      })
    })
    const statement = await fetchLoyaltyStatement(fetchFn)
    expect(statement.total).toBe(2)
    expect(statement.stamps[0].orderNumber).toBe(41)
  })
})
