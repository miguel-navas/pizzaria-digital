// Fidelidade — resgate (S6 — US-903).
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import LoyaltyView from '../components/LoyaltyView'
import { ACCESS_TOKEN_KEY } from '../lib/auth'

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

function setupFetch(options: { stamps?: number; redemptions?: unknown[] } = {}) {
  const stamps = options.stamps ?? 10
  const fetchFn = vi.fn((url: string) => {
    if (url === '/api/loyalty/me') {
      return Promise.resolve(
        jsonResponse({
          stamps,
          goal: 10,
          remaining: Math.max(0, 10 - stamps),
          progressLabel: `${stamps}/10`,
        }),
      )
    }
    if (url === '/api/loyalty/statement') {
      return Promise.resolve(jsonResponse({ stamps: [], total: 0 }))
    }
    if (url === '/api/loyalty/redemptions') {
      return Promise.resolve(
        jsonResponse(
          options.redemptions ?? [
            {
              id: 'r-1',
              orderNumber: 50,
              flavorName: 'Calabresa',
              storeId: 'centro',
              redeemedAt: '2026-12-06T20:00:00.000Z',
            },
          ],
        ),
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

describe('Fidelidade — resgate (S6)', () => {
  it('com 10/10 selos mostra a pizza grátis, o botão e a dica', async () => {
    const onRedeem = vi.fn()
    setupFetch({ stamps: 10, redemptions: [] })
    render(<LoyaltyView onRedeem={onRedeem} />)

    expect(await screen.findByTestId('loyalty-progress')).toHaveTextContent('10/10')
    expect(screen.getByText(/Você tem uma pizza grátis!/)).toBeInTheDocument()
    expect(screen.getByText(/escolha um sabor em promoção \+ borda requeijão/i)).toBeInTheDocument()

    const user = userEvent.setup()
    await user.click(screen.getByRole('button', { name: /Montar minha pizza grátis/i }))
    expect(onRedeem).toHaveBeenCalledTimes(1)
  })

  it('abaixo de 10 selos mostra quantos faltam e não mostra o botão', async () => {
    setupFetch({ stamps: 6, redemptions: [] })
    render(<LoyaltyView onRedeem={() => undefined} />)

    expect(await screen.findByTestId('loyalty-progress')).toHaveTextContent('6/10')
    expect(screen.getByText(/Faltam 4 selos para ganhar uma pizza grátis/)).toBeInTheDocument()
    expect(
      screen.queryByRole('button', { name: /Montar minha pizza grátis/i }),
    ).not.toBeInTheDocument()
  })

  it('lista as cortesias resgatadas com sabor, pedido e data', async () => {
    setupFetch()
    render(<LoyaltyView onRedeem={() => undefined} />)

    expect(await screen.findByText('Minhas cortesias resgatadas')).toBeInTheDocument()
    expect(screen.getByText('Calabresa')).toBeInTheDocument()
    expect(screen.getByText(/Pedido #50/)).toBeInTheDocument()
    expect(screen.getByText(/Resgatada em 06\/12\/2026/)).toBeInTheDocument()
  })

  it('sem cortesias, mostra a lista vazia', async () => {
    setupFetch({ redemptions: [] })
    render(<LoyaltyView onRedeem={() => undefined} />)

    expect(await screen.findByText('Minhas cortesias resgatadas')).toBeInTheDocument()
    expect(screen.getByText(/ainda não resgatou nenhuma cortesia/i)).toBeInTheDocument()
  })

  it('mantém a barra de progresso e o extrato', async () => {
    setupFetch({ stamps: 10, redemptions: [] })
    render(<LoyaltyView onRedeem={() => undefined} />)

    expect(await screen.findByTestId('loyalty-progress')).toHaveTextContent('10/10')
    expect(screen.getByRole('progressbar')).toHaveAttribute(
      'aria-label',
      expect.stringContaining('10 de 10'),
    )
    expect(screen.getByText('Extrato de selos')).toBeInTheDocument()
  })
})
