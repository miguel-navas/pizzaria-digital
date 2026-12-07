// Fidelidade (Sprint S5 — US-901/US-902; Sprint S6 — US-903 resgate).
//
// - Progresso de selos: GET /api/loyalty/me → "6/10" com barra de
//   progresso e a meta de 10 selos (D2: 1 pedido concluído = 1 selo).
// - Extrato: GET /api/loyalty/statement → pedido + data de cada selo.
// - Resgate (S6 — US-903): com 10 selos, o botão "Montar minha pizza
//   grátis" abre o montador (via `onRedeem`, com G pré-selecionado no
//   App); o resgate em si acontece no checkout (RedeemLoyalty).
// - Cortesias resgatadas: GET /api/loyalty/redemptions.
// - LoyaltySummary: resumo compacto para a home do app (selos atuais /
//   total), com botão para abrir a tela completa.

import { useEffect, useState } from 'react'
import {
  fetchLoyalty,
  fetchLoyaltyStatement,
  formatShortDate,
  friendlyS5Error,
  type LoyaltyProgress,
  type LoyaltyStatement,
} from '../lib/s5'
import { fetchRedemptions, type LoyaltyRedemption } from '../lib/s6'

export interface LoyaltySummaryProps {
  onOpenLoyalty?: () => void
}

/** Resumo compacto de selos para a home do app (US-901). */
export function LoyaltySummary({ onOpenLoyalty }: LoyaltySummaryProps) {
  const [progress, setProgress] = useState<LoyaltyProgress | null>(null)

  useEffect(() => {
    let cancelled = false
    fetchLoyalty()
      .then((result) => {
        if (!cancelled) setProgress(result)
      })
      .catch(() => {
        // Sem fidelidade disponível: o resumo some, sem quebrar a home.
      })
    return () => {
      cancelled = true
    }
  }, [])

  if (!progress) return null
  return (
    <p data-testid="loyalty-summary">
      Selos de fidelidade: {progress.progressLabel}
      {onOpenLoyalty && (
        <>
          {' · '}
          <button type="button" className="link-button" onClick={onOpenLoyalty}>
            Ver fidelidade
          </button>
        </>
      )}
    </p>
  )
}

export interface LoyaltyViewProps {
  /** Abre o montador para a pizza grátis (G pré-selecionado no App). */
  onRedeem?: () => void
}

export default function LoyaltyView({ onRedeem }: LoyaltyViewProps = {}) {
  const [progress, setProgress] = useState<LoyaltyProgress | null>(null)
  const [statement, setStatement] = useState<LoyaltyStatement | null>(null)
  const [redemptions, setRedemptions] = useState<LoyaltyRedemption[]>([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    let cancelled = false
    setLoading(true)
    Promise.all([fetchLoyalty(), fetchLoyaltyStatement()])
      .then(([loyalty, statementResult]) => {
        if (cancelled) return
        setProgress(loyalty)
        setStatement(statementResult)
      })
      .catch((err: unknown) => {
        if (!cancelled) setError(friendlyS5Error(err))
      })
      .finally(() => {
        if (!cancelled) setLoading(false)
      })
    return () => {
      cancelled = true
    }
  }, [])

  // S6 — US-903: cortesias resgatadas. Falha aqui não quebra a tela:
  // a lista só fica vazia.
  useEffect(() => {
    let cancelled = false
    fetchRedemptions()
      .then((list) => {
        if (!cancelled) setRedemptions(list)
      })
      .catch(() => {
        if (!cancelled) setRedemptions([])
      })
    return () => {
      cancelled = true
    }
  }, [])

  return (
    <section className="loyalty" aria-label="Fidelidade">
      <h2>Fidelidade</h2>
      {loading && <p role="status">Carregando fidelidade…</p>}
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
      {progress && (
        <>
          <p data-testid="loyalty-progress">
            Selos: {progress.progressLabel}
          </p>
          <progress
            value={progress.stamps}
            max={progress.goal}
            aria-label={`Selos de fidelidade: ${progress.stamps} de ${progress.goal}`}
          >
            {progress.stamps}/{progress.goal}
          </progress>
          {progress.remaining > 0 ? (
            <p>
              Faltam {progress.remaining}{' '}
              {progress.remaining === 1 ? 'selo' : 'selos'} para ganhar uma pizza
              grátis. Cada pedido concluído vale 1 selo.
            </p>
          ) : (
            <>
              <p className="success-message" role="status">
                Você tem uma pizza grátis! Monte sua pizza grande (G), de 1
                sabor, com borda de requeijão — e use seus 10 selos no
                checkout.
              </p>
              <p>
                Dica: escolha um sabor em promoção + borda requeijão. O resgate
                vale para 1 pizza grande, de 1 sabor só.
              </p>
              <button
                type="button"
                className="primary-button"
                onClick={onRedeem}
                disabled={!onRedeem}
              >
                Montar minha pizza grátis
              </button>
            </>
          )}
        </>
      )}
      {/* S6 — US-903: cortesias já resgatadas. */}
      <h3>Minhas cortesias resgatadas</h3>
      {redemptions.length === 0 ? (
        <p role="status">Você ainda não resgatou nenhuma cortesia.</p>
      ) : (
        <ul className="cart-list">
          {redemptions.map((redemption, index) => (
            <li
              key={`${redemption.id ?? redemption.orderNumber ?? index}-${redemption.redeemedAt}`}
              className="cart-item"
            >
              <div>
                <h3>{redemption.flavorName ?? 'Pizza grátis'}</h3>
                <p>
                  {redemption.orderNumber !== undefined && redemption.orderNumber !== null
                    ? `Pedido #${String(redemption.orderNumber)} · `
                    : ''}
                  Resgatada em {formatShortDate(redemption.redeemedAt)}
                </p>
              </div>
            </li>
          ))}
        </ul>
      )}
      {statement && (
        <>
          <h3>Extrato de selos</h3>
          {statement.stamps.length === 0 ? (
            <p role="status">Você ainda não ganhou nenhum selo.</p>
          ) : (
            <ul className="cart-list">
              {statement.stamps.map((stamp, index) => (
                <li
                  key={`${stamp.orderId ?? stamp.orderNumber ?? index}-${stamp.earnedAt}`}
                  className="cart-item"
                >
                  <div>
                    <h3>
                      {stamp.orderNumber !== undefined && stamp.orderNumber !== null
                        ? `Pedido #${String(stamp.orderNumber)}`
                        : 'Pedido'}
                    </h3>
                    <p>
                      Selo ganho em {formatShortDate(stamp.earnedAt)}
                      {stamp.source ? ` · ${stamp.source}` : ''}
                    </p>
                  </div>
                </li>
              ))}
            </ul>
          )}
          <p>Total de selos: {statement.total}</p>
        </>
      )}
    </section>
  )
}
