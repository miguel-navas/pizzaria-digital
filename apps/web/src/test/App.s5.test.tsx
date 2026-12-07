// App — S5 (US-801 preço riscado; US-901/902 aba Fidelidade).
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import App from '../App'
import { DEMO_MENU, type MenuItem, type Store } from '../data/menu'
import { ACCESS_TOKEN_KEY, REFRESH_TOKEN_KEY } from '../lib/auth'

const BFF_STORES: Store[] = [
  {
    id: 'centro',
    name: 'Pizzaria Digital — Centro',
    address: 'Rua das Pizzas, 100 — Centro',
    hours: 'Ter–Dom, 18h às 23h',
    status: 'Aberta',
    latitude: -23.55,
    longitude: -46.63,
    distanceKm: 3.4,
  },
]

const BFF_MENU: MenuItem[] = [
  {
    ...DEMO_MENU[0],
    originalPrice: 49.9,
    promotionalPrice: 39.9,
    promotionName: 'Semana da Pizza',
  },
  DEMO_MENU[1],
  DEMO_MENU[2],
]

function homePayload(store: Store) {
  return {
    store,
    promotions: [],
    categories: ['salgada', 'doce', 'vegetariana'],
    stamps: { current: 0, goal: 10 },
    lastOrder: null,
  }
}

function jsonResponse(body: unknown) {
  return new Response(JSON.stringify(body), {
    status: 200,
    headers: { 'Content-Type': 'application/json' },
  })
}

/** Mock do fetch roteando pelas URLs do contrato do BFF (+ S5). */
function mockBffFetch() {
  return vi.fn(async (url: string) => {
    if (url === '/api/stores') return jsonResponse(BFF_STORES)
    const homeMatch = url.match(/^\/api\/stores\/([^/]+)\/home$/)
    if (homeMatch) return jsonResponse(homePayload(BFF_STORES[0]))
    const menuMatch = url.match(/^\/api\/stores\/([^/]+)\/menu/)
    if (menuMatch) return jsonResponse(BFF_MENU)
    if (url === '/api/account/me') {
      return jsonResponse({
        id: 'user-1',
        name: 'Miguel Teste',
        email: 'miguel@teste.com',
        phone: null,
        createdAt: '2026-12-05T00:00:00.000Z',
      })
    }
    if (url === '/api/cart') {
      return jsonResponse({ storeId: null, items: [], subtotal: 0, total: 0 })
    }
    if (url.endsWith('/delivery-zones')) return jsonResponse([])
    if (url === '/api/loyalty/me') {
      return jsonResponse({ stamps: 6, goal: 10, remaining: 4, progressLabel: '6/10' })
    }
    if (url === '/api/loyalty/statement') {
      return jsonResponse({
        stamps: [
          {
            orderId: 'ord-9',
            orderNumber: 41,
            earnedAt: '2026-12-04T20:00:00.000Z',
            source: 'order',
          },
        ],
        total: 1,
      })
    }
    throw new Error(`URL não mockada: ${url}`)
  }) as unknown as typeof fetch
}

beforeEach(() => {
  localStorage.clear()
  vi.stubGlobal('fetch', mockBffFetch())
})

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('App — S5', () => {
  it('cardápio mostra o preço original riscado e o promocional com o nome da promoção', async () => {
    render(<App />)
    await screen.findByRole('heading', { name: 'Margherita' })

    const original = document.querySelector('s.original-price')
    expect(original).toBeInTheDocument()
    expect(original).toHaveTextContent('R$ 49,90')
    expect(screen.getByText('R$ 39,90')).toBeInTheDocument()
    expect(screen.getByText('Semana da Pizza')).toBeInTheDocument()

    // Sem promoção, o preço aparece normal e sem risco.
    expect(screen.getByText('R$ 54,90')).toBeInTheDocument()
    expect(document.querySelectorAll('s.original-price')).toHaveLength(1)
  })

  it('rodapé indica a Sprint S6', async () => {
    render(<App />)
    await screen.findByRole('heading', { name: 'Margherita' })
    expect(screen.getByText(/Sprint S6 · Resgate de fidelidade, LGPD, horário e relatórios/)).toBeInTheDocument()
  })

  it('usuário logado vê a aba Fidelidade com progresso e extrato', async () => {
    localStorage.setItem(ACCESS_TOKEN_KEY, 'access-1')
    localStorage.setItem(REFRESH_TOKEN_KEY, 'refresh-1')
    const user = userEvent.setup()
    render(<App />)

    // Home: resumo compacto de selos da conta.
    await screen.findByTestId('loyalty-summary')
    expect(screen.getByTestId('loyalty-summary')).toHaveTextContent('6/10')

    await user.click(screen.getByRole('button', { name: 'Fidelidade' }))
    expect(await screen.findByTestId('loyalty-progress')).toHaveTextContent('6/10')
    expect(screen.getByText(/Faltam 4 selos para ganhar uma pizza grátis/)).toBeInTheDocument()
    expect(screen.getByText('Pedido #41')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /resgatar/i })).not.toBeInTheDocument()
  })
})
