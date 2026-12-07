// Web Push — S5 (US-703).
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import PushNotifications from '../components/PushNotifications'
import { ACCESS_TOKEN_KEY } from '../lib/auth'

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

const VAPID_KEY = 'A'.repeat(87)

function makeSubscription() {
  return {
    endpoint: 'https://push.example/sub-1',
    getKey: (name: string) =>
      name === 'p256dh'
        ? new Uint8Array([1, 2, 3]).buffer
        : new Uint8Array([4, 5]).buffer,
    unsubscribe: vi.fn(async () => true),
  }
}

function setupBrowser(options: {
  permission?: NotificationPermission
  existingSubscription?: ReturnType<typeof makeSubscription> | null
  requestPermission?: NotificationPermission
} = {}) {
  const subscription = makeSubscription()
  const pushManager = {
    getSubscription: vi.fn(async () => options.existingSubscription ?? null),
    subscribe: vi.fn(async () => subscription),
  }
  const registration = { pushManager }
  Object.defineProperty(window, 'Notification', {
    value: {
      permission: options.permission ?? 'default',
      requestPermission: vi.fn(async () => options.requestPermission ?? 'granted'),
    },
    configurable: true,
  })
  Object.defineProperty(window, 'PushManager', {
    value: function PushManager() {},
    configurable: true,
  })
  Object.defineProperty(navigator, 'serviceWorker', {
    value: {
      getRegistration: vi.fn(async () => registration),
      register: vi.fn(async () => registration),
      ready: Promise.resolve(registration),
    },
    configurable: true,
  })
  return { subscription, pushManager, registration }
}

function setupFetch() {
  const calls: [string, RequestInit | undefined][] = []
  const fetchFn = vi.fn((url: string, init?: RequestInit) => {
    calls.push([url, init])
    if (url === '/api/push/vapid-public-key') {
      return Promise.resolve(jsonResponse({ publicKey: VAPID_KEY }))
    }
    if (url === '/api/push/subscriptions') {
      return Promise.resolve(jsonResponse({ ok: true }))
    }
    throw new Error(`URL não mockada: ${url}`)
  })
  vi.stubGlobal('fetch', fetchFn as unknown as typeof fetch)
  return { fetchFn, calls }
}

beforeEach(() => {
  localStorage.clear()
  localStorage.setItem(ACCESS_TOKEN_KEY, 'access-1')
})

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
  // jsdom não tem Notification/PushManager/serviceWorker por padrão.
  delete (window as unknown as Record<string, unknown>).Notification
  delete (window as unknown as Record<string, unknown>).PushManager
  delete (navigator as unknown as Record<string, unknown>).serviceWorker
})

describe('Notificações push (S5)', () => {
  it('sem suporte a push, mostra mensagem amigável e não quebra', async () => {
    render(<PushNotifications />)
    expect(
      await screen.findByText(/não suporta notificações push/i),
    ).toBeInTheDocument()
    expect(
      screen.queryByRole('button', { name: /Ativar notificações/i }),
    ).not.toBeInTheDocument()
  })

  it('permissão negada mostra como liberar nas configurações', async () => {
    setupBrowser({ requestPermission: 'denied' })
    setupFetch()
    const user = userEvent.setup()
    render(<PushNotifications />)

    await user.click(
      await screen.findByRole('button', { name: /Ativar notificações/i }),
    )
    expect(
      await screen.findByText(/não permitiu as notificações/i),
    ).toBeInTheDocument()
  })

  it('ativa: pede permissão, busca a VAPID key e registra a inscrição', async () => {
    const { pushManager } = setupBrowser()
    const { calls } = setupFetch()
    const user = userEvent.setup()
    render(<PushNotifications />)

    await user.click(
      await screen.findByRole('button', { name: /Ativar notificações/i }),
    )
    expect(await screen.findByText(/Notificações ativadas\. Você será avisado/)).toBeInTheDocument()
    expect(screen.getByText(/Modo demonstração/i)).toBeInTheDocument()
    expect(pushManager.subscribe).toHaveBeenCalledWith(
      expect.objectContaining({ userVisibleOnly: true }),
    )
    const postCall = calls.find(
      ([url, init]) => url === '/api/push/subscriptions' && init?.method === 'POST',
    )
    expect(postCall).toBeDefined()
    const body = JSON.parse(String(postCall?.[1]?.body ?? '{}')) as Record<string, unknown>
    expect(body).toEqual({
      endpoint: 'https://push.example/sub-1',
      p256dh: 'AQID',
      auth: 'BAU',
    })
  })

  it('desativa: cancela a inscrição e avisa o servidor', async () => {
    const existing = makeSubscription()
    setupBrowser({ existingSubscription: existing, permission: 'granted' })
    const { calls } = setupFetch()
    const user = userEvent.setup()
    render(<PushNotifications />)

    await user.click(
      await screen.findByRole('button', { name: /Desativar notificações/i }),
    )
    expect(await screen.findByText(/Notificações desativadas/)).toBeInTheDocument()
    expect(existing.unsubscribe).toHaveBeenCalled()
    const deleteCall = calls.find(
      ([url, init]) => url === '/api/push/subscriptions' && init?.method === 'DELETE',
    )
    expect(deleteCall).toBeDefined()
    const body = JSON.parse(String(deleteCall?.[1]?.body ?? '{}')) as Record<string, unknown>
    expect(body).toEqual({ endpoint: 'https://push.example/sub-1' })
  })
})
