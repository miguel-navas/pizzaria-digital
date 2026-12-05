// Zonas de entrega (Sprint S4 — US-601): taxas por faixa e fora da área.
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen } from '@testing-library/react'
import DeliveryZones from '../components/DeliveryZones'
import { ACCESS_TOKEN_KEY } from '../lib/auth'

const ZONES = [
  { id: 'z1', storeId: 'centro', minKm: 0, maxKm: 3, fee: 5, active: true },
  { id: 'z2', storeId: 'centro', minKm: 3, maxKm: 6, fee: 8, active: true },
]

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

function setupFetch(zones: unknown = ZONES) {
  const fetchFn = vi.fn((url: string) => {
    if (url === '/api/stores/centro/delivery-zones') {
      return Promise.resolve(jsonResponse(zones))
    }
    throw new Error(`URL não mockada: ${url}`)
  }) as unknown as typeof fetch
  vi.stubGlobal('fetch', fetchFn)
  return fetchFn
}

beforeEach(() => {
  localStorage.clear()
  localStorage.setItem(ACCESS_TOKEN_KEY, 'access-1')
})

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('Zonas de entrega (US-601)', () => {
  it('exibe as faixas e a taxa de cada uma', async () => {
    setupFetch()
    render(<DeliveryZones storeId="centro" />)
    expect(await screen.findByText(/Taxas de entrega/)).toBeInTheDocument()
    expect(screen.getByText(/até 3 km — R\$/)).toBeInTheDocument()
    expect(screen.getByText(/3–6 km — R\$/)).toBeInTheDocument()
  })

  it('dentro da área, mostra a taxa da distância do cliente', async () => {
    setupFetch()
    render(<DeliveryZones storeId="centro" distanceKm={2} />)
    expect(
      await screen.findByText(/a 2 km da loja — taxa de entrega R\$/),
    ).toBeInTheDocument()
  })

  it('fora da área, mostra mensagem clara de fora da área', async () => {
    setupFetch()
    render(<DeliveryZones storeId="centro" distanceKm={10} />)
    expect(
      await screen.findByText(/fora da área de entrega desta loja/),
    ).toBeInTheDocument()
    expect(screen.getByText(/retire no balcão/)).toBeInTheDocument()
  })

  it('sem zonas no BFF, não exibe nada', async () => {
    setupFetch([])
    const { container } = render(<DeliveryZones storeId="centro" />)
    await vi.waitFor(() => {
      expect(container).toBeEmptyDOMElement()
    })
  })
})
