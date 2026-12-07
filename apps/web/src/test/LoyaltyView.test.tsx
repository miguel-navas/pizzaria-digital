// Fidelidade — S5 (US-901/902).
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen } from '@testing-library/react'
import LoyaltyView from '../components/LoyaltyView'
import { ACCESS_TOKEN_KEY } from '../lib/auth'

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

function setupFetch(options: { empty?: boolean; error?: boolean } = {}) {
  const fetchFn = vi.fn((url: string) => {
    if (options.error) return Promise.resolve(jsonResponse({ error: 'x' }, 500))
    if (url === '/api/loyalty/me') {
      return Promise.resolve(
        jsonResponse({ stamps: 6, goal: 10, remaining: 4, progressLabel: '6/10' }),
      )
    }
    if (url === '/api/loyalty/statement') {
      return Promise.resolve(
        jsonResponse({
          stamps: options.empty
            ? []
            : [
                {
                  orderId: 'ord-9',
                  orderNumber: 41,
                  earnedAt: '2026-12-04T20:00:00.000Z',
                  source: 'order',
                },
                {
                  orderId: 'ord-8',
                  orderNumber: 40,
                  earnedAt: '2026-12-03T20:00:00.000Z',
                  source: 'order',
                },
              ],
          total: options.empty ? 0 : 2,
        }),
      )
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

describe('Fidelidade (S5)', () => {
  it('mostra o progresso 6/10, quantos selos faltam e o extrato', async () => {
    setupFetch()
    render(<LoyaltyView />)

    expect(await screen.findByTestId('loyalty-progress')).toHaveTextContent('6/10')
    expect(screen.getByRole('progressbar')).toHaveAttribute('aria-label', expect.stringContaining('6 de 10'))
    expect(screen.getByText(/Faltam 4 selos para ganhar uma pizza grátis/)).toBeInTheDocument()
    expect(screen.getByText(/Cada pedido concluído vale 1 selo/)).toBeInTheDocument()
    expect(screen.getByText('Extrato de selos')).toBeInTheDocument()
    expect(screen.getByText('Pedido #41')).toBeInTheDocument()
    expect(screen.getByText('Pedido #40')).toBeInTheDocument()
    expect(screen.getByText(/Total de selos: 2/)).toBeInTheDocument()
    // Resgate é S6: não há botão de resgate.
    expect(screen.queryByRole('button', { name: /resgatar/i })).not.toBeInTheDocument()
  })

  it('sem selos, mostra o extrato vazio', async () => {
    setupFetch({ empty: true })
    render(<LoyaltyView />)
    expect(await screen.findByTestId('loyalty-progress')).toHaveTextContent('6/10')
    expect(screen.getByText(/ainda não ganhou nenhum selo/i)).toBeInTheDocument()
  })

  it('erro do BFF aparece em pt-BR', async () => {
    setupFetch({ error: true })
    render(<LoyaltyView />)
    expect(await screen.findByRole('alert')).toBeInTheDocument()
  })
})
