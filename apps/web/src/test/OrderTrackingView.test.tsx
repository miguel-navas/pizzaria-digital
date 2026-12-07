// Rastreio em tempo real — S5 (US-701/702/704).
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import OrderTrackingView, { TRACKING_POLL_INTERVAL_MS } from '../components/OrderTrackingView'
import { ACCESS_TOKEN_KEY } from '../lib/auth'

// Mock do SignalR: start() controlável por teste; o handler de
// OrderStatusChanged fica capturado para simular o evento do servidor.
const hubMocks = vi.hoisted(() => ({
  handlers: {} as Record<string, (event: unknown) => void>,
  on: vi.fn((event: string, handler: (event: unknown) => void) => {
    hubMocks.handlers[event] = handler
  }),
  start: vi.fn(),
  invoke: vi.fn(async () => undefined),
  stop: vi.fn(async () => undefined),
}))

vi.mock('@microsoft/signalr', () => ({
  // Precisa ser classe: o cliente faz `new HubConnectionBuilder()`
  // (arrow function não é construtível).
  HubConnectionBuilder: class {
    withUrl() {
      return this
    }
    withAutomaticReconnect() {
      return this
    }
    build() {
      return {
        on: hubMocks.on,
        start: hubMocks.start,
        invoke: hubMocks.invoke,
        stop: hubMocks.stop,
      }
    }
  },
}))

const TIMELINE = {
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

const TIMELINE_READY = {
  ...TIMELINE,
  status: 'ready',
  timeline: [
    ...TIMELINE.timeline,
    { status: 'ready', at: '2026-12-05T20:25:00.000Z', label: 'Pedido pronto' },
  ],
}

const DELIVERY = {
  orderId: 'ord-1',
  partner: 'Entrega Rápida',
  trackingCode: 'ER123456',
  status: 'delivered',
  requestedAt: '2026-12-05T20:25:00.000Z',
  updatedAt: '2026-12-05T20:55:00.000Z',
  deliveredAt: '2026-12-05T20:55:00.000Z',
  proofType: 'foto',
  proofDetail: 'Foto da entrega na portaria',
  events: [
    { event: 'collected', at: '2026-12-05T20:30:00.000Z', proofType: null, proofDetail: null },
    {
      event: 'delivered',
      at: '2026-12-05T20:55:00.000Z',
      proofType: 'foto',
      proofDetail: 'Entregue na portaria',
    },
  ],
}

const NOTIFICATIONS = [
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
]

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

function setupFetch(options: { timelineResponses?: unknown[] } = {}) {
  let timelineCalls = 0
  const fetchFn = vi.fn((url: string) => {
    if (url === '/api/orders/ord-1/timeline') {
      timelineCalls += 1
      const body =
        options.timelineResponses?.[Math.min(timelineCalls - 1, options.timelineResponses.length - 1)] ??
        TIMELINE
      return Promise.resolve(jsonResponse(body))
    }
    if (url === '/api/orders/ord-1/delivery') return Promise.resolve(jsonResponse(DELIVERY))
    if (url === '/api/orders/ord-1/notifications') {
      return Promise.resolve(jsonResponse(NOTIFICATIONS))
    }
    throw new Error(`URL não mockada: ${url}`)
  })
  vi.stubGlobal('fetch', fetchFn as unknown as typeof fetch)
  return { fetchFn, timelineCalls: () => timelineCalls }
}

beforeEach(() => {
  localStorage.clear()
  localStorage.setItem(ACCESS_TOKEN_KEY, 'access-1')
  hubMocks.handlers = {}
  hubMocks.on.mockClear()
  hubMocks.start.mockReset()
  hubMocks.invoke.mockReset()
  hubMocks.invoke.mockResolvedValue(undefined)
  hubMocks.stop.mockReset()
  hubMocks.stop.mockResolvedValue(undefined)
})

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('Rastreio do pedido (S5)', () => {
  it('mostra a linha do tempo com o estado atual destacado, ETA e rastreio', async () => {
    hubMocks.start.mockResolvedValue(undefined)
    setupFetch()
    render(<OrderTrackingView orderId="ord-1" />)

    expect(await screen.findByText('Acompanhar pedido #42')).toBeInTheDocument()
    expect(screen.getByTestId('tracking-status')).toHaveTextContent('Status: Em preparo')
    expect(screen.getByText(/30–50 min/)).toBeInTheDocument()
    expect(screen.getByTestId('tracking-code')).toHaveTextContent('ER123456')
    expect(screen.getByText(/Parceiro de entrega: Entrega Rápida/)).toBeInTheDocument()
    expect(screen.getByText('Pedido confirmado')).toBeInTheDocument()
    expect(screen.getByText('Em preparo')).toBeInTheDocument()
    // O estado atual leva "(atual)".
    const current = screen.getByText('Em preparo').closest('li')
    expect(current).toHaveAttribute('aria-current', 'step')
  })

  it('sem SignalR, cai para o polling de 15 s e mostra o modo', async () => {
    expect(TRACKING_POLL_INTERVAL_MS).toBe(15_000)
    hubMocks.start.mockRejectedValue(new Error('hub indisponível'))
    const { fetchFn } = setupFetch()
    const intervals: Array<{ callback: (...args: unknown[]) => void; delay?: number }> = []
    const setIntervalSpy = vi
      .spyOn(window, 'setInterval')
      .mockImplementation(((callback: (...args: unknown[]) => void, delay?: number) => {
        intervals.push({ callback, delay })
        return 1 as unknown as ReturnType<typeof setInterval>
      }) as unknown as typeof window.setInterval)

    render(<OrderTrackingView orderId="ord-1" />)
    await screen.findByText('Acompanhar pedido #42')

    await waitFor(() => {
      expect(screen.getByTestId('tracking-mode')).toHaveTextContent(
        'Atualizando a cada 15 segundos',
      )
    })
    const callsBefore = fetchFn.mock.calls.filter(
      ([url]) => url === '/api/orders/ord-1/timeline',
    ).length
    // O waitFor do testing-library também usa setInterval: pega só o
    // intervalo de polling da tela (15 s).
    const polling = intervals.find((entry) => entry.delay === TRACKING_POLL_INTERVAL_MS)
    expect(polling).toBeDefined()
    // Dispara o intervalo de polling: a timeline é buscada de novo.
    await polling!.callback()
    await waitFor(() => {
      const callsAfter = fetchFn.mock.calls.filter(
        ([url]) => url === '/api/orders/ord-1/timeline',
      ).length
      expect(callsAfter).toBeGreaterThan(callsBefore)
    })
    setIntervalSpy.mockRestore()
  })

  it('com SignalR, mostra "Tempo real" e o evento do hub atualiza a tela', async () => {
    hubMocks.start.mockResolvedValue(undefined)
    const { fetchFn } = setupFetch({ timelineResponses: [TIMELINE, TIMELINE_READY] })
    render(<OrderTrackingView orderId="ord-1" />)
    await screen.findByText('Acompanhar pedido #42')

    await waitFor(() => {
      expect(screen.getByTestId('tracking-mode')).toHaveTextContent('Tempo real')
    })
    expect(hubMocks.invoke).toHaveBeenCalledWith('JoinOrder', 'ord-1')

    // O servidor emite OrderStatusChanged → a tela recarrega a timeline.
    const handler = hubMocks.handlers['OrderStatusChanged']
    expect(handler).toBeDefined()
    handler({ orderId: 'ord-1', status: 'ready', at: '2026-12-05T20:25:00.000Z' })
    await waitFor(() => {
      expect(screen.getByTestId('tracking-status')).toHaveTextContent(
        'Status: Pronto para retirar',
      )
    })
    expect(screen.getByText('Pedido pronto')).toBeInTheDocument()
    expect(fetchFn.mock.calls.filter(([url]) => url === '/api/orders/ord-1/timeline').length).toBeGreaterThan(1)
  })

  it('exibe os eventos do parceiro e a prova de entrega (US-702)', async () => {
    hubMocks.start.mockResolvedValue(undefined)
    setupFetch()
    render(<OrderTrackingView orderId="ord-1" />)
    await screen.findByText('Acompanhar pedido #42')

    expect(screen.getByText('Pedido coletado')).toBeInTheDocument()
    expect(screen.getByText(/Entregue na portaria/)).toBeInTheDocument()
    expect(screen.getByTestId('proof-of-delivery')).toHaveTextContent('Prova de entrega: foto')
    expect(screen.getByTestId('proof-of-delivery')).toHaveTextContent(
      'Foto da entrega na portaria',
    )
  })

  it('lista as notificações enviadas com canal e tipo (US-704)', async () => {
    hubMocks.start.mockResolvedValue(undefined)
    setupFetch()
    render(<OrderTrackingView orderId="ord-1" />)
    await screen.findByText('Acompanhar pedido #42')

    expect(screen.getByText('Notificações enviadas')).toBeInTheDocument()
    expect(screen.getByText(/Push · Pedido confirmado/)).toBeInTheDocument()
    expect(screen.getByText(/Pedido #42 confirmado!/)).toBeInTheDocument()
    expect(screen.getByText(/WhatsApp · Pedido pronto/)).toBeInTheDocument()
  })

  it('botão voltar chama onBack', async () => {
    hubMocks.start.mockResolvedValue(undefined)
    setupFetch()
    const onBack = vi.fn()
    const user = userEvent.setup()
    render(<OrderTrackingView orderId="ord-1" onBack={onBack} />)
    await screen.findByText('Acompanhar pedido #42')
    await user.click(screen.getByRole('button', { name: /Voltar aos pedidos/i }))
    expect(onBack).toHaveBeenCalled()
  })
})
