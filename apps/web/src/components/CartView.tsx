// Carrinho (Sprint S2 — US-304/401).
//
// Lista itens com resumo da configuração e preço unitário, quantidade
// editável, remover, subtotal/total SEMPRE vindos do servidor (logado) e
// botão "Validar totais" (POST /api/cart/validate).
//
// Sem login, mostra o carrinho de convidado (localStorage) com preços
// ESTIMADOS localmente, sempre rotulados como estimativa — os totais do
// servidor só existem após o login e a sincronização.

import { useState } from 'react'
import { formatPrice, type MenuItem } from '../data/menu'
import {
  clearCart,
  clearGuestCart,
  estimatePizzaPrice,
  friendlyCartError,
  removeGuestItem,
  removeItem,
  updateGuestQuantity,
  updateQuantity,
  validateCart,
  type BuilderOptions,
  type Cart,
  type CartItem,
  type GuestCartItem,
} from '../lib/cart'

export interface CartViewProps {
  storeId: string | null
  cart: Cart | null
  guestItems: GuestCartItem[]
  isLoggedIn: boolean
  menu: MenuItem[]
  options: BuilderOptions | null
  onCartChanged: () => void
  onCheckout?: () => void
  /**
   * Loja fechada (S6 — US-1004): desabilita "Finalizar pedido" e mostra
   * o motivo. Null/undefined = loja aberta.
   */
  storeClosedReason?: string | null
}

function pizzaSummary(
  item: Extract<CartItem, { kind: 'pizza' }>,
  options: BuilderOptions | null,
): string[] {
  const parts: string[] = []
  parts.push(`Tamanho ${item.size}`)
  if (item.dough) parts.push(`massa ${item.dough}`)
  parts.push(item.crustName ? `borda de ${item.crustName}` : 'sem borda recheada')
  if (item.extraIds.length > 0) {
    const names = item.extraIds.map(
      (id) => options?.extras.find((e) => e.id === id)?.name ?? id,
    )
    parts.push(`extras: ${names.join(', ')}`)
  }
  if (item.removedIngredients.length > 0) {
    parts.push(`sem: ${item.removedIngredients.join(', ')}`)
  }
  if (item.notes) parts.push(`obs.: ${item.notes}`)
  return parts
}

function guestPizzaSummary(
  item: Extract<GuestCartItem, { kind: 'pizza' }>,
  menu: MenuItem[],
  options: BuilderOptions | null,
): { title: string; parts: string[] } {
  const names = item.flavorIds.map((id) => menu.find((m) => m.id === id)?.name ?? id)
  const title = names.join(' / ') + (names.length > 1 ? ' (meio a meio)' : '')
  const crustName = item.crust
    ? (options?.crusts.find((c) => c.id === item.crust)?.name ?? item.crust)
    : null
  const parts: string[] = [`Tamanho ${item.size}`]
  if (item.dough) parts.push(`massa ${item.dough}`)
  parts.push(crustName ? `borda de ${crustName}` : 'sem borda recheada')
  if (item.extraIds.length > 0) {
    const extraNames = item.extraIds.map(
      (id) => options?.extras.find((e) => e.id === id)?.name ?? id,
    )
    parts.push(`extras: ${extraNames.join(', ')}`)
  }
  if (item.removedIngredients.length > 0) parts.push(`sem: ${item.removedIngredients.join(', ')}`)
  if (item.notes) parts.push(`obs.: ${item.notes}`)
  return { title, parts }
}

/** Estimativa local do preço unitário de um item de convidado (sem servidor). */
function estimateGuestUnitPrice(
  item: GuestCartItem,
  menu: MenuItem[],
  options: BuilderOptions | null,
): number | null {
  if (item.kind === 'product') {
    return options?.products.find((p) => p.id === item.productId)?.price ?? null
  }
  if (!options) return null
  const size = options.sizes.find((s) => s.id === item.size)
  if (!size) return null
  const prices = item.flavorIds.map((id) => menu.find((m) => m.id === id)?.price ?? 0)
  const crust = item.crust ? (options.crusts.find((c) => c.id === item.crust) ?? null) : null
  const extras = options.extras.filter((e) => item.extraIds.includes(e.id))
  return estimatePizzaPrice(prices, size, { crust, extras, quantity: 1 })
}

export default function CartView({
  storeId,
  cart,
  guestItems,
  isLoggedIn,
  menu,
  options,
  onCartChanged,
  onCheckout,
  storeClosedReason,
}: CartViewProps) {
  const [busyId, setBusyId] = useState<string | null>(null)
  const [clearing, setClearing] = useState(false)
  const [validating, setValidating] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [validation, setValidation] = useState<string | null>(null)
  const [drafts, setDrafts] = useState<Record<string, string>>({})

  const serverItems = isLoggedIn ? (cart?.items ?? []) : []
  const hasItems = isLoggedIn ? serverItems.length > 0 : guestItems.length > 0

  async function handleServerQuantity(itemId: string, quantity: number) {
    setError(null)
    setBusyId(itemId)
    try {
      await updateQuantity(itemId, quantity)
      onCartChanged()
    } catch (err) {
      setError(friendlyCartError(err))
    } finally {
      setBusyId(null)
    }
  }

  async function handleServerRemove(itemId: string) {
    setError(null)
    setBusyId(itemId)
    try {
      await removeItem(itemId)
      onCartChanged()
    } catch (err) {
      setError(friendlyCartError(err))
    } finally {
      setBusyId(null)
    }
  }

  function handleGuestQuantity(index: number, quantity: number) {
    setError(null)
    try {
      updateGuestQuantity(index, quantity)
      onCartChanged()
    } catch (err) {
      setError(friendlyCartError(err))
    }
  }

  function handleGuestRemove(index: number) {
    setError(null)
    try {
      removeGuestItem(index)
      onCartChanged()
    } catch (err) {
      setError(friendlyCartError(err))
    }
  }

  async function handleClear() {
    setError(null)
    setClearing(true)
    try {
      if (isLoggedIn) await clearCart()
      else clearGuestCart()
      onCartChanged()
    } catch (err) {
      setError(friendlyCartError(err))
    } finally {
      setClearing(false)
    }
  }

  async function handleValidate() {
    setError(null)
    setValidation(null)
    setValidating(true)
    try {
      const result = await validateCart()
      if (result.divergences.length === 0) {
        setValidation('Totais confirmados pelo servidor — sem divergências.')
      } else {
        setValidation(
          `O servidor encontrou ${result.divergences.length} divergência(s) e os totais foram atualizados: ${result.divergences
            .map((d) => JSON.stringify(d))
            .join('; ')}`,
        )
      }
      onCartChanged()
    } catch (err) {
      setError(friendlyCartError(err))
    } finally {
      setValidating(false)
    }
  }

  function quantityInput(
    key: string,
    quantity: number,
    onCommit: (next: number) => void,
    disabled: boolean,
  ) {
    const draft = drafts[key]
    return (
      <span className="quantity-controls">
        <button
          type="button"
          aria-label="Diminuir quantidade"
          disabled={disabled || quantity <= 1}
          onClick={() => onCommit(quantity - 1)}
        >
          −
        </button>
        <input
          type="number"
          aria-label="Quantidade"
          min={1}
          max={20}
          value={draft ?? String(quantity)}
          disabled={disabled}
          onChange={(event) => setDrafts((current) => ({ ...current, [key]: event.target.value }))}
          onBlur={(event) => {
            const value = Number(event.target.value)
            setDrafts((current) => {
              const next = { ...current }
              delete next[key]
              return next
            })
            if (Number.isInteger(value) && value >= 1 && value <= 20 && value !== quantity) {
              onCommit(value)
            }
          }}
        />
        <button
          type="button"
          aria-label="Aumentar quantidade"
          disabled={disabled || quantity >= 20}
          onClick={() => onCommit(quantity + 1)}
        >
          +
        </button>
      </span>
    )
  }

  const guestEstimates = guestItems.map((item) => estimateGuestUnitPrice(item, menu, options))
  const guestTotal = guestEstimates.every((price) => price !== null)
    ? guestEstimates.reduce<number>(
        (sum, price, index) => sum + (price ?? 0) * guestItems[index].quantity,
        0,
      )
    : null

  return (
    <section className="cart" aria-label="Carrinho">
      <h2>Carrinho</h2>
      {storeId === null && <p role="status">Escolha uma loja para ver o carrinho.</p>}
      {storeId !== null && !hasItems && (
        <div>
          <p role="status">Seu carrinho está vazio.</p>
          <p>Monte uma pizza ou escolha uma bebida para começar.</p>
        </div>
      )}
      {storeId !== null && hasItems && (
        <>
          {isLoggedIn ? (
            <ul className="cart-list">
              {serverItems.map((item) => (
                <li key={item.id} className="cart-item">
                  <div>
                    <h3>
                      {item.kind === 'pizza'
                        ? item.flavorNames.join(' / ') +
                          (item.flavorNames.length > 1 ? ' (meio a meio)' : '')
                        : item.productName}
                    </h3>
                    {item.kind === 'pizza' && <p>{pizzaSummary(item, options).join(' · ')}</p>}
                    <p>
                      {formatPrice(item.unitPrice)} cada · {formatPrice(item.lineTotal)}
                    </p>
                  </div>
                  <div className="cart-item-actions">
                    {quantityInput(
                      item.id,
                      item.quantity,
                      (next) => void handleServerQuantity(item.id, next),
                      busyId === item.id,
                    )}
                    <button
                      type="button"
                      className="link-button danger"
                      disabled={busyId === item.id}
                      onClick={() => void handleServerRemove(item.id)}
                    >
                      Remover
                    </button>
                  </div>
                </li>
              ))}
            </ul>
          ) : (
            <ul className="cart-list">
              {guestItems.map((item, index) => {
                const unit = guestEstimates[index]
                if (item.kind === 'product') {
                  const product = options?.products.find((p) => p.id === item.productId)
                  return (
                    <li key={`guest-${index}`} className="cart-item">
                      <div>
                        <h3>{product?.name ?? item.productId}</h3>
                        <p>
                          {unit !== null ? `${formatPrice(unit)} cada (estimativa)` : 'Preço indisponível offline'}
                          {unit !== null ? ` · ${formatPrice(unit * item.quantity)} (estimativa)` : ''}
                        </p>
                      </div>
                      <div className="cart-item-actions">
                        {quantityInput(
                          `guest-${index}`,
                          item.quantity,
                          (next) => handleGuestQuantity(index, next),
                          false,
                        )}
                        <button
                          type="button"
                          className="link-button danger"
                          onClick={() => handleGuestRemove(index)}
                        >
                          Remover
                        </button>
                      </div>
                    </li>
                  )
                }
                const { title, parts } = guestPizzaSummary(item, menu, options)
                return (
                  <li key={`guest-${index}`} className="cart-item">
                    <div>
                      <h3>{title}</h3>
                      <p>{parts.join(' · ')}</p>
                      <p>
                        {unit !== null
                          ? `${formatPrice(unit)} cada (estimativa) · ${formatPrice(unit * item.quantity)} (estimativa)`
                          : 'Preço indisponível offline'}
                      </p>
                    </div>
                    <div className="cart-item-actions">
                      {quantityInput(
                        `guest-${index}`,
                        item.quantity,
                        (next) => handleGuestQuantity(index, next),
                        false,
                      )}
                      <button
                        type="button"
                        className="link-button danger"
                        onClick={() => handleGuestRemove(index)}
                      >
                        Remover
                      </button>
                    </div>
                  </li>
                )
              })}
            </ul>
          )}

          {error && (
            <p className="error-message" role="alert">
              {error}
            </p>
          )}
          {validation && (
            <p className="success-message" role="status">
              {validation}
            </p>
          )}

          <div className="cart-totals">
            {isLoggedIn && cart ? (
              <>
                <p data-testid="cart-subtotal">Subtotal: {formatPrice(cart.subtotal)}</p>
                <p data-testid="cart-total">
                  <strong>Total: {formatPrice(cart.total)}</strong>
                </p>
                <p className="price-note">Totais confirmados pelo servidor.</p>
              </>
            ) : (
              <>
                <p data-testid="cart-total">
                  <strong>
                    Total estimado: {guestTotal !== null ? formatPrice(guestTotal) : 'indisponível'}
                  </strong>
                </p>
                <p className="price-note">
                  Estimativa — faça login para confirmar os totais no servidor.
                </p>
              </>
            )}
          </div>

          <div className="cart-actions">
            {isLoggedIn && (
              <button
                type="button"
                className="secondary-button"
                onClick={() => void handleValidate()}
                disabled={validating}
              >
                {validating ? 'Validando…' : 'Validar totais'}
              </button>
            )}
            <button
              type="button"
              className="secondary-button"
              onClick={() => void handleClear()}
              disabled={clearing}
            >
              {clearing ? 'Limpando…' : 'Limpar carrinho'}
            </button>
            {isLoggedIn && onCheckout && (
              <button
                type="button"
                className="primary-button"
                onClick={onCheckout}
                disabled={Boolean(storeClosedReason)}
                title={storeClosedReason ?? undefined}
              >
                Finalizar pedido
              </button>
            )}
            {storeClosedReason && (
              <p className="error-message" role="alert">
                {storeClosedReason}
              </p>
            )}
            {!isLoggedIn && (
              <p className="price-note">Faça login para finalizar o pedido.</p>
            )}
          </div>
        </>
      )}
    </section>
  )
}
