import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import App from '../App'
import { DEMO_MENU, STORES, type MenuItem, type Store } from '../data/menu'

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
  {
    id: 'bairro',
    name: 'Pizzaria Digital — Bairro Alto',
    address: 'Av. do Forno, 450 — Bairro Alto',
    hours: 'Ter–Dom, 18h às 23h',
    status: 'Fechada',
    latitude: -23.56,
    longitude: -46.66,
    distanceKm: 1.2,
  },
]

const BFF_MENU: MenuItem[] = [
  ...DEMO_MENU,
  // Item pausado ("86"): o BFF não o enviaria; se vier, o front o descarta.
  { ...DEMO_MENU[0], id: 'pausada', name: 'Pausada', available: false },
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

/** Mock do fetch roteando pelas URLs do contrato do BFF. */
function mockBffFetch() {
  return vi.fn(async (url: string) => {
    if (url.startsWith('/api/stores?')) {
      // Com lat/lng: ordenado por distância (bairro primeiro).
      return jsonResponse([...BFF_STORES].sort((a, b) => (a.distanceKm ?? 0) - (b.distanceKm ?? 0)))
    }
    if (url === '/api/stores') return jsonResponse(BFF_STORES)
    const homeMatch = url.match(/^\/api\/stores\/([^/]+)\/home$/)
    if (homeMatch) {
      const store = BFF_STORES.find((s) => s.id === homeMatch[1]) ?? BFF_STORES[0]
      return jsonResponse(homePayload(store))
    }
    const menuMatch = url.match(/^\/api\/stores\/([^/]+)\/menu/)
    if (menuMatch) return jsonResponse(BFF_MENU)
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

describe('Home da Pizzaria Digital — S1 (loja e catálogo)', () => {
  it('renderiza as lojas do BFF, a home da loja e o cardápio real', async () => {
    render(<App />)

    expect(screen.getByRole('heading', { name: 'Pizzaria Digital' })).toBeInTheDocument()
    expect(screen.getByLabelText('Escolha a loja')).toBeInTheDocument()

    // Loja do BFF (não a demo): endereço, horário e status.
    await screen.findByTestId('store-info')
    expect(screen.getByTestId('store-info')).toHaveTextContent(BFF_STORES[0].address)
    expect(screen.getByTestId('store-info')).toHaveTextContent('Ter–Dom, 18h às 23h')
    expect(screen.getByTestId('store-info')).toHaveTextContent('Aberta')

    // Home da loja: categorias, selos, último pedido e promoções.
    await screen.findByTestId('stamps-progress')
    expect(screen.getByTestId('stamps-progress')).toHaveTextContent('0/10')
    expect(screen.getByText(/faça login para ver seus pedidos/i)).toBeInTheDocument()
    expect(screen.getByText(/sem promoções no momento/i)).toBeInTheDocument()
    expect(screen.getByText(/Salgada · Doce · Vegetariana/)).toBeInTheDocument()

    // Cardápio real do BFF, com as 3 pizzas — e sem o item pausado.
    for (const item of DEMO_MENU) {
      expect(await screen.findByRole('heading', { name: item.name })).toBeInTheDocument()
    }
    expect(screen.queryByRole('heading', { name: 'Pausada' })).not.toBeInTheDocument()

    // O aviso da S0 sumiu: o cardápio real é esta entrega.
    expect(screen.queryByText(/chega na Sprint S1/i)).not.toBeInTheDocument()
    expect(screen.getByText(/Sprint S6 · Resgate de fidelidade, LGPD, horário e relatórios/)).toBeInTheDocument()
  })

  it('troca de loja, mostra a loja fechada com aviso e recarrega home e cardápio', async () => {
    const user = userEvent.setup()
    render(<App />)
    await screen.findByTestId('store-info')

    const select = screen.getByLabelText('Escolha a loja')
    await user.selectOptions(select, 'bairro')

    expect(select).toHaveValue('bairro')
    expect(screen.getByTestId('store-info')).toHaveTextContent(BFF_STORES[1].address)
    expect(screen.getByTestId('store-info')).toHaveTextContent('Fechada')
    expect(screen.getByRole('alert')).toHaveTextContent(/fechada no momento/i)
    // Home e cardápio da nova loja.
    await screen.findByRole('heading', { name: 'Pizzaria Digital — Bairro Alto' })
    for (const item of DEMO_MENU) {
      expect(screen.getByRole('heading', { name: item.name })).toBeInTheDocument()
    }
  })

  it('filtra o cardápio por categoria', async () => {
    const user = userEvent.setup()
    render(<App />)
    await screen.findByRole('heading', { name: 'Margherita' })

    await user.click(screen.getByRole('button', { name: 'Doce' }))

    expect(screen.getByRole('heading', { name: 'Chocolate com Morango' })).toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: 'Margherita' })).not.toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: 'Calabresa' })).not.toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Todas' }))
    expect(screen.getByRole('heading', { name: 'Margherita' })).toBeInTheDocument()
  })

  it('busca por ingrediente (com debounce) e por nome', async () => {
    const user = userEvent.setup()
    render(<App />)
    await screen.findByRole('heading', { name: 'Margherita' })

    await user.type(screen.getByLabelText('Buscar no cardápio'), 'morango')

    await waitFor(() => {
      expect(screen.queryByRole('heading', { name: 'Margherita' })).not.toBeInTheDocument()
    })
    expect(screen.getByRole('heading', { name: 'Chocolate com Morango' })).toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: 'Calabresa' })).not.toBeInTheDocument()

    await user.clear(screen.getByLabelText('Buscar no cardápio'))
    await user.type(screen.getByLabelText('Buscar no cardápio'), 'calabresa')
    await waitFor(() => {
      expect(screen.getByRole('heading', { name: 'Calabresa' })).toBeInTheDocument()
    })
    expect(screen.queryByRole('heading', { name: 'Margherita' })).not.toBeInTheDocument()
  })

  it('usa a localização para marcar e selecionar a loja mais próxima', async () => {
    const user = userEvent.setup()
    const getCurrentPosition = vi.fn((success: PositionCallback) => {
      success({
        coords: {
          latitude: -23.56,
          longitude: -46.66,
          accuracy: 10,
          altitude: null,
          altitudeAccuracy: null,
          heading: null,
          speed: null,
        },
        timestamp: Date.now(),
      } as GeolocationPosition)
    })
    Object.defineProperty(window.navigator, 'geolocation', {
      value: { getCurrentPosition },
      configurable: true,
    })
    render(<App />)
    await screen.findByTestId('store-info')

    await user.click(screen.getByRole('button', { name: 'Usar minha localização' }))

    await waitFor(() => {
      expect(screen.getByLabelText('Escolha a loja')).toHaveValue('bairro')
    })
    expect(screen.getByTestId('store-info')).toHaveTextContent('Loja mais próxima')
  })

  it('localização negada: mensagem amigável e segue sem ordenar por distância', async () => {
    const user = userEvent.setup()
    const getCurrentPosition = vi.fn((_ok: PositionCallback, error: PositionErrorCallback) => {
      error({ code: 1, message: 'denied', PERMISSION_DENIED: 1 } as GeolocationPositionError)
    })
    Object.defineProperty(window.navigator, 'geolocation', {
      value: { getCurrentPosition },
      configurable: true,
    })
    render(<App />)
    await screen.findByTestId('store-info')

    await user.click(screen.getByRole('button', { name: 'Usar minha localização' }))

    expect(
      await screen.findByText(/não foi possível usar sua localização/i),
    ).toBeInTheDocument()
    expect(screen.getByLabelText('Escolha a loja')).toHaveValue('centro')
  })

  it('sem lojas no BFF: mostra estado vazio', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async (url: string) => {
        if (url === '/api/stores') return jsonResponse([])
        throw new Error(`URL não mockada: ${url}`)
      }) as unknown as typeof fetch,
    )
    render(<App />)

    expect(await screen.findByText(/nenhuma loja encontrada/i)).toBeInTheDocument()
  })

  it('offline: usa as lojas e o cardápio demo locais, com aviso', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockRejectedValue(new Error('offline')) as unknown as typeof fetch,
    )
    render(<App />)

    expect(
      await screen.findByText(/não foi possível carregar as lojas/i),
    ).toBeInTheDocument()
    expect(screen.getByTestId('store-info')).toHaveTextContent(STORES[0].address)
    for (const item of DEMO_MENU) {
      expect(await screen.findByRole('heading', { name: item.name })).toBeInTheDocument()
    }
    expect(screen.getByText(/cardápio salvo no aparelho/i)).toBeInTheDocument()
  })
})
