// Cliente S6 (Sprint S6 — US-903/104/1004/1005).
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  defaultReportRange,
  deleteAccount,
  emptyHoursJson,
  exportMyData,
  fetchRedeemable,
  fetchRedemptions,
  friendlyS6Error,
  getReportsSummary,
  getSalesReport,
  isRedeemEligibleCart,
  loyaltyBlockMessage,
  updateStoreHours,
} from '../lib/s6'
import type { Cart } from '../lib/cart'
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

function eligibleCart(): Cart {
  return {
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
}

beforeEach(() => {
  localStorage.clear()
  localStorage.setItem(ACCESS_TOKEN_KEY, 'access-1')
})

afterEach(() => {
  vi.restoreAllMocks()
})

describe('US-903 — resgate de fidelidade', () => {
  it('lista os sabores resgatáveis da loja', async () => {
    const fetchFn = mockFetch((url) => {
      expect(url).toBe('/api/loyalty/redeemable?storeId=centro')
      return jsonResponse({
        storeId: 'centro',
        flavors: [
          { menuItemId: 'calabresa', name: 'Calabresa', category: 'salgada', price: 54.9 },
        ],
      })
    })
    const result = await fetchRedeemable('centro', fetchFn)
    expect(result.storeId).toBe('centro')
    expect(result.flavors).toHaveLength(1)
    expect(result.flavors[0].name).toBe('Calabresa')
  })

  it('lista as cortesias já resgatadas', async () => {
    const fetchFn = mockFetch((url) => {
      expect(url).toBe('/api/loyalty/redemptions')
      return jsonResponse([
        {
          id: 'r-1',
          orderNumber: 50,
          flavorName: 'Calabresa',
          storeId: 'centro',
          redeemedAt: '2026-12-06T20:00:00.000Z',
        },
      ])
    })
    const list = await fetchRedemptions(fetchFn)
    expect(list).toHaveLength(1)
    expect(list[0].flavorName).toBe('Calabresa')
    expect(list[0].orderNumber).toBe(50)
  })

  it('elegibilidade do carrinho: 1 pizza G, 1 sabor, borda de requeijão', () => {
    expect(isRedeemEligibleCart(eligibleCart())).toBe(true)
    expect(isRedeemEligibleCart(null)).toBe(false)

    const sizeM = eligibleCart()
    if (sizeM.items[0].kind === 'pizza') sizeM.items[0].size = 'M'
    expect(isRedeemEligibleCart(sizeM)).toBe(false)

    const half = eligibleCart()
    if (half.items[0].kind === 'pizza') {
      half.items[0].flavorIds = ['calabresa', 'margherita']
    }
    expect(isRedeemEligibleCart(half)).toBe(false)

    const noCrust = eligibleCart()
    if (noCrust.items[0].kind === 'pizza') {
      noCrust.items[0].crust = null
      noCrust.items[0].crustName = null
    }
    expect(isRedeemEligibleCart(noCrust)).toBe(false)

    const twoItems = eligibleCart()
    twoItems.items = [...twoItems.items, ...twoItems.items]
    expect(isRedeemEligibleCart(twoItems)).toBe(false)

    const qty2 = eligibleCart()
    if (qty2.items[0].kind === 'pizza') qty2.items[0].quantity = 2
    expect(isRedeemEligibleCart(qty2)).toBe(false)
  })

  it('mensagens de bloqueio do resgate em pt-BR', () => {
    expect(loyaltyBlockMessage('loyalty_not_enough_stamps')).toContain('10 selos')
    expect(loyaltyBlockMessage('loyalty_cart_invalid')).toContain('grande (G)')
    expect(loyaltyBlockMessage('loyalty_coupon_conflict')).toContain('não pode ser combinado')
  })
})

describe('US-104 — LGPD', () => {
  it('exporta os dados da conta', async () => {
    const data = { id: 'u-1', name: 'Miguel', email: 'miguel@exemplo.com' }
    const fetchFn = mockFetch((url) => {
      expect(url).toBe('/api/account/me/export')
      return jsonResponse(data)
    })
    await expect(exportMyData(fetchFn)).resolves.toEqual(data)
  })

  it('exclui a conta com a senha no corpo do DELETE', async () => {
    const fetchFn = mockFetch(() => new Response(null, { status: 204 }))
    await deleteAccount('senha1234', fetchFn)
    expect(callsOf(fetchFn)[0][0]).toBe('/api/account/me')
    expect(callsOf(fetchFn)[0][1]?.method).toBe('DELETE')
    expect(bodyOf(callsOf(fetchFn)[0])).toEqual({ password: 'senha1234' })
  })

  it('excluir sem senha é recusado no cliente', async () => {
    const fetchFn = mockFetch(() => new Response(null, { status: 204 }))
    await expect(deleteAccount('', fetchFn)).rejects.toThrow('Informe sua senha')
    expect(fetchFn).not.toHaveBeenCalled()
  })

  it('consent_required vira mensagem amigável em pt-BR', () => {
    const error = new ApiError(400, 'consent_required: consentimento obrigatório')
    expect(friendlyS6Error(error)).toContain('LGPD')
  })
})

describe('US-1004 — horário da loja', () => {
  it('salva o horário com PUT, incluindo os dias da semana', async () => {
    const fetchFn = mockFetch(() => jsonResponse({ storeId: 'centro', isOpen: true }))
    await updateStoreHours(
      'centro',
      {
        isOpen: true,
        isPaused: false,
        hoursText: 'Ter–Dom, 18h às 23h',
        hoursJson: { segunda: null, terca: { open: '18:00', close: '23:00' } },
      },
      fetchFn,
    )
    expect(callsOf(fetchFn)[0][0]).toBe('/api/admin/stores/centro/hours')
    expect(callsOf(fetchFn)[0][1]?.method).toBe('PUT')
    const body = bodyOf(callsOf(fetchFn)[0])
    expect(body.isOpen).toBe(true)
    expect(body.hoursText).toBe('Ter–Dom, 18h às 23h')
    expect(body.hoursJson).toEqual({
      segunda: null,
      terca: { open: '18:00', close: '23:00' },
    })
  })

  it('horário vazio tem os 7 dias fechados', () => {
    const hours = emptyHoursJson()
    expect(Object.keys(hours)).toHaveLength(7)
    expect(Object.values(hours).every((day) => day === null)).toBe(true)
  })
})

describe('US-1005 — relatórios', () => {
  it('resumo do período com pedidos, receita e tempos médios', async () => {
    const fetchFn = mockFetch((url) => {
      expect(url).toContain('/api/admin/reports/summary?')
      expect(url).toContain('storeId=centro')
      expect(url).toContain('from=2026-11-07')
      expect(url).toContain('to=2026-12-06')
      return jsonResponse({
        orders: 120,
        revenue: 6543.2,
        averageTicket: 54.53,
        avgPrepMinutes: 18,
        avgDeliveryMinutes: 32,
        period: { from: '2026-11-07', to: '2026-12-06' },
      })
    })
    const summary = await getReportsSummary(
      { storeId: 'centro', from: '2026-11-07', to: '2026-12-06' },
      fetchFn,
    )
    expect(summary.orders).toBe(120)
    expect(summary.revenue).toBe(6543.2)
    expect(summary.averageTicket).toBe(54.53)
    expect(summary.avgPrepMinutes).toBe(18)
    expect(summary.avgDeliveryMinutes).toBe(32)
  })

  it('vendas por dia, sabor, hora e loja', async () => {
    const fetchFn = mockFetch((url) => {
      expect(url).toContain('/api/admin/reports/sales?')
      return jsonResponse({
        byDay: [{ date: '2026-12-06', orders: 10, revenue: 549 }],
        byFlavor: [{ flavor: 'Calabresa', orders: 6, revenue: 329.4 }],
        byHour: [{ hour: 19, orders: 4 }],
        byStore: [{ storeId: 'centro', orders: 10, revenue: 549 }],
      })
    })
    const report = await getSalesReport(
      { storeId: 'centro', from: '2026-11-07', to: '2026-12-06' },
      fetchFn,
    )
    expect(report.byDay).toHaveLength(1)
    expect(report.byFlavor[0].flavor).toBe('Calabresa')
    expect(report.byHour[0].hour).toBe(19)
    expect(report.byStore[0].storeId).toBe('centro')
  })

  it('resposta sem agregações é inválida', async () => {
    const fetchFn = mockFetch(() => jsonResponse({ byDay: [] }))
    await expect(
      getSalesReport({ from: '2026-11-07', to: '2026-12-06' }, fetchFn),
    ).rejects.toBeInstanceOf(ApiError)
  })

  it('período padrão cobre os últimos 30 dias', () => {
    const { from, to } = defaultReportRange()
    const days =
      (new Date(`${to}T12:00:00`).getTime() - new Date(`${from}T12:00:00`).getTime()) /
      (1000 * 60 * 60 * 24)
    expect(days).toBe(29)
    expect(to).toMatch(/^\d{4}-\d{2}-\d{2}$/)
  })
})
