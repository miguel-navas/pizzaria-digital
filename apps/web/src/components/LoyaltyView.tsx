// Fidelidade (Sprint S5 — US-901/US-902).
//
// - Progresso de selos: GET /api/loyalty/me → "6/10" com barra de
//   progresso e a meta de 10 selos (D2: 1 pedido concluído = 1 selo).
// - Extrato: GET /api/loyalty/statement → pedido + data de cada selo.
// - SÓ EXIBIÇÃO: o resgate da pizza grátis é S6 (US-903) — não há
//   botão nem endpoint de resgate aqui.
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

export default function LoyaltyView() {
  const [progress, setProgress] = useState<LoyaltyProgress | null>(null)
  const [statement, setStatement] = useState<LoyaltyStatement | null>(null)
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
            <p className="success-message" role="status">
              Você completou {progress.goal} selos e ganhou uma pizza grátis! O resgate
              estará disponível em breve.
            </p>
          )}
        </>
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
