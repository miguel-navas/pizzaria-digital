// Montador de pizza (Sprint S2 — US-301/302/303).
//
// 1 sabor ou 2 (meio a meio, D1: maior valor), tamanho P/M/G, massa,
// borda (nenhuma + 4 opções com adicional por tamanho), adicionais,
// remoções de ingredientes (grátis), observações e quantidade.
//
// O preço exibido é ESTIMATIVA local (mesma fórmula do servidor, só para
// exibição ao vivo); o preço que vale é o devolvido pelo servidor ao
// adicionar — o carrinho sempre mostra os totais do servidor. Sem login,
// adiciona ao carrinho de convidado (localStorage, sem preços); logado,
// chama POST /api/cart/items.

import { useMemo, useState } from 'react'
import { formatPrice, type MenuItem } from '../data/menu'
import {
  addGuestItem,
  addItem,
  estimatePizzaPrice,
  friendlyCartError,
  type BuilderOptions,
  type GuestCartItem,
} from '../lib/cart'

export interface PizzaBuilderProps {
  storeId: string
  menu: MenuItem[]
  options: BuilderOptions | null
  optionsOffline: boolean
  isLoggedIn: boolean
  /** Loja do carrinho ativo (servidor ou convidado); null sem carrinho. */
  cartStoreId: string | null
  onCartChanged: () => void
  /** Pré-seleção (S6 — US-903): tamanho/borda da pizza grátis. */
  initialSize?: string
  initialCrust?: string
}

function capitalize(text: string): string {
  return text.charAt(0).toLocaleUpperCase('pt-BR') + text.slice(1)
}

export default function PizzaBuilder({
  storeId,
  menu,
  options,
  optionsOffline,
  isLoggedIn,
  cartStoreId,
  onCartChanged,
  initialSize,
  initialCrust,
}: PizzaBuilderProps) {
  const flavors = menu.filter((item) => item.available !== false)
  const [halfAndHalf, setHalfAndHalf] = useState(false)
  const [flavor1Id, setFlavor1Id] = useState('')
  const [flavor2Id, setFlavor2Id] = useState('')
  const [sizeId, setSizeId] = useState(initialSize ?? 'M')
  const [dough, setDough] = useState('tradicional')
  const [crustId, setCrustId] = useState(initialCrust ?? '')
  const [extraIds, setExtraIds] = useState<string[]>([])
  const [removed, setRemoved] = useState<string[]>([])
  const [notes, setNotes] = useState('')
  const [quantity, setQuantity] = useState(1)
  const [quantityDraft, setQuantityDraft] = useState<string | null>(null)
  const [adding, setAdding] = useState(false)
  const [addingProductId, setAddingProductId] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [success, setSuccess] = useState<string | null>(null)

  const flavor1 = flavors.find((f) => f.id === flavor1Id) ?? flavors[0] ?? null
  const flavor2 = halfAndHalf
    ? (flavors.find((f) => f.id === flavor2Id) ?? flavors.find((f) => f.id !== flavor1?.id) ?? null)
    : null
  const selectedFlavors = useMemo(
    () => [flavor1, flavor2].filter((f): f is MenuItem => f !== null),
    [flavor1, flavor2],
  )

  const size = options?.sizes.find((s) => s.id === sizeId) ?? options?.sizes[1] ?? null
  const crust = options?.crusts.find((c) => c.id === crustId) ?? null
  const selectedExtras = (options?.extras ?? []).filter((e) => extraIds.includes(e.id))

  // Remoções: ingredientes do(s) sabor(es) selecionado(s); ao trocar de
  // sabor, remoções de ingredientes que sumiram são descartadas.
  const removableIngredients = useMemo(() => {
    const all = selectedFlavors.flatMap((f) => f.ingredients ?? [])
    return [...new Set(all)]
  }, [selectedFlavors])
  const activeRemoved = removed.filter((ingredient) => removableIngredients.includes(ingredient))

  const estimate = useMemo(() => {
    if (!size || selectedFlavors.length === 0) return 0
    return estimatePizzaPrice(
      selectedFlavors.map((f) => f.price),
      size,
      { crust, extras: selectedExtras, quantity },
    )
  }, [selectedFlavors, size, crust, selectedExtras, quantity])

  const storeMismatch =
    cartStoreId !== null && cartStoreId !== storeId

  function toggle(list: string[], value: string): string[] {
    return list.includes(value) ? list.filter((v) => v !== value) : [...list, value]
  }

  async function handleAddPizza() {
    setError(null)
    setSuccess(null)
    if (selectedFlavors.length === 0) {
      setError('Escolha ao menos um sabor.')
      return
    }
    if (storeMismatch) {
      setError(
        'Seu carrinho pertence a outra loja. Esvazie o carrinho ou volte para a loja do carrinho para adicionar este item.',
      )
      return
    }
    const flavorIds = selectedFlavors.map((f) => f.id)
    setAdding(true)
    try {
      if (isLoggedIn) {
        await addItem({
          kind: 'pizza',
          storeId,
          flavorIds,
          size: size?.id ?? 'M',
          dough,
          crust: crust?.id,
          extraIds,
          removedIngredients: activeRemoved,
          notes: notes.trim() || undefined,
          quantity,
        })
        setSuccess('Pizza adicionada ao carrinho.')
      } else {
        const guestItem: GuestCartItem = {
          kind: 'pizza',
          storeId,
          flavorIds,
          size: size?.id ?? 'M',
          dough,
          crust: crust?.id,
          extraIds,
          removedIngredients: activeRemoved,
          notes: notes.trim() || undefined,
          quantity,
        }
        addGuestItem(guestItem)
        setSuccess('Pizza adicionada ao carrinho (no aparelho). Faça login para sincronizar.')
      }
      onCartChanged()
    } catch (err) {
      setError(friendlyCartError(err))
    } finally {
      setAdding(false)
    }
  }

  async function handleAddProduct(productId: string) {
    setError(null)
    setSuccess(null)
    if (storeMismatch) {
      setError(
        'Seu carrinho pertence a outra loja. Esvazie o carrinho ou volte para a loja do carrinho para adicionar este item.',
      )
      return
    }
    setAddingProductId(productId)
    try {
      if (isLoggedIn) {
        await addItem({ kind: 'product', storeId, productId, quantity: 1 })
        setSuccess('Item adicionado ao carrinho.')
      } else {
        addGuestItem({ kind: 'product', storeId, productId, quantity: 1 })
        setSuccess('Item adicionado ao carrinho (no aparelho). Faça login para sincronizar.')
      }
      onCartChanged()
    } catch (err) {
      setError(friendlyCartError(err))
    } finally {
      setAddingProductId(null)
    }
  }

  const products = (options?.products ?? []).filter((p) => p.available !== false)

  return (
    <section className="builder" aria-label="Montar pizza">
      <h2>Montar pizza</h2>
      {optionsOffline && (
        <p className="offline-note" role="status">
          Sem conexão com a loja — mostrando as opções do montador salvas no aparelho.
        </p>
      )}
      {flavors.length === 0 && (
        <p role="status">Cardápio indisponível para montar a pizza no momento.</p>
      )}
      {flavors.length > 0 && (
        <>
          <fieldset>
            <legend>Sabores</legend>
            <label className="checkbox-row">
              <input
                type="checkbox"
                checked={halfAndHalf}
                onChange={(event) => setHalfAndHalf(event.target.checked)}
              />
              Meio a meio (2 sabores — vale o maior preço)
            </label>
            <div className="form-field">
              <label htmlFor="builder-flavor-1">{halfAndHalf ? 'Primeiro sabor' : 'Sabor'}</label>
              <select
                id="builder-flavor-1"
                value={flavor1?.id ?? ''}
                onChange={(event) => setFlavor1Id(event.target.value)}
              >
                {flavors.map((f) => (
                  <option key={f.id} value={f.id}>
                    {f.name} — {formatPrice(f.price)}
                  </option>
                ))}
              </select>
            </div>
            {halfAndHalf && (
              <div className="form-field">
                <label htmlFor="builder-flavor-2">Segundo sabor</label>
                <select
                  id="builder-flavor-2"
                  value={flavor2?.id ?? ''}
                  onChange={(event) => setFlavor2Id(event.target.value)}
                >
                  {flavors
                    .filter((f) => f.id !== flavor1?.id)
                    .map((f) => (
                      <option key={f.id} value={f.id}>
                        {f.name} — {formatPrice(f.price)}
                      </option>
                    ))}
                </select>
              </div>
            )}
          </fieldset>

          <fieldset>
            <legend>Tamanho</legend>
            <div className="radio-group" role="radiogroup" aria-label="Tamanho">
              {(options?.sizes ?? []).map((s) => (
                <label key={s.id} className="radio-row">
                  <input
                    type="radio"
                    name="builder-size"
                    value={s.id}
                    checked={sizeId === s.id}
                    onChange={() => setSizeId(s.id)}
                  />
                  {s.id} — {s.slices} fatias · {s.serves}
                </label>
              ))}
            </div>
          </fieldset>

          <fieldset>
            <legend>Massa</legend>
            <div className="radio-group" role="radiogroup" aria-label="Massa">
              {(options?.doughs ?? []).map((d) => (
                <label key={d} className="radio-row">
                  <input
                    type="radio"
                    name="builder-dough"
                    value={d}
                    checked={dough === d}
                    onChange={() => setDough(d)}
                  />
                  {capitalize(d)}
                </label>
              ))}
            </div>
          </fieldset>

          <fieldset>
            <legend>Borda recheada</legend>
            <div className="radio-group" role="radiogroup" aria-label="Borda recheada">
              <label className="radio-row">
                <input
                  type="radio"
                  name="builder-crust"
                  value=""
                  checked={crustId === ''}
                  onChange={() => setCrustId('')}
                />
                Sem borda recheada
              </label>
              {(options?.crusts ?? []).map((c) => (
                <label key={c.id} className="radio-row">
                  <input
                    type="radio"
                    name="builder-crust"
                    value={c.id}
                    checked={crustId === c.id}
                    onChange={() => setCrustId(c.id)}
                  />
                  {c.name}
                  {size ? ` — + ${formatPrice(c.surchargeBySize[size.id] ?? 0)}` : ''}
                </label>
              ))}
            </div>
          </fieldset>

          <fieldset>
            <legend>Adicionais</legend>
            {(options?.extras ?? []).length === 0 && <p>Nenhum adicional disponível.</p>}
            {(options?.extras ?? []).map((extra) => (
              <label key={extra.id} className="checkbox-row">
                <input
                  type="checkbox"
                  checked={extraIds.includes(extra.id)}
                  onChange={() => setExtraIds((current) => toggle(current, extra.id))}
                />
                {extra.name} — + {formatPrice(extra.price)}
              </label>
            ))}
          </fieldset>

          {removableIngredients.length > 0 && (
            <fieldset>
              <legend>Retirar ingredientes (grátis)</legend>
              {removableIngredients.map((ingredient) => (
                <label key={ingredient} className="checkbox-row">
                  <input
                    type="checkbox"
                    checked={activeRemoved.includes(ingredient)}
                    onChange={() => setRemoved((current) => toggle(current, ingredient))}
                  />
                  Sem {ingredient}
                </label>
              ))}
            </fieldset>
          )}

          <div className="form-field">
            <label htmlFor="builder-notes">Observações</label>
            <textarea
              id="builder-notes"
              value={notes}
              onChange={(event) => setNotes(event.target.value)}
              placeholder="Ex.: ponto da massa, cortar em 4 pedaços…"
              rows={2}
            />
          </div>

          <div className="form-field">
            <label htmlFor="builder-quantity">Quantidade</label>
            <input
              id="builder-quantity"
              type="number"
              min={1}
              max={20}
              value={quantityDraft ?? String(quantity)}
              onChange={(event) => {
                const text = event.target.value
                setQuantityDraft(text)
                const value = Number(text)
                if (Number.isInteger(value) && value >= 1 && value <= 20) {
                  setQuantity(value)
                }
              }}
              onBlur={() => setQuantityDraft(null)}
            />
          </div>

          <p className="live-price" data-testid="live-price">
            Estimativa: <strong>{formatPrice(estimate)}</strong>
            {quantity > 1 ? ` (${quantity} pizzas)` : ''}
          </p>
          <p className="price-note">
            Estimativa — o total final é confirmado pelo servidor ao adicionar ao carrinho.
          </p>

          {error && (
            <p className="error-message" role="alert">
              {error}
            </p>
          )}
          {success && (
            <p className="success-message" role="status">
              {success}
            </p>
          )}

          <button
            type="button"
            className="primary-button"
            onClick={() => void handleAddPizza()}
            disabled={adding || selectedFlavors.length === 0}
          >
            {adding ? 'Adicionando…' : 'Adicionar ao carrinho'}
          </button>
        </>
      )}

      {products.length > 0 && (
        <div className="builder-products">
          <h3>Bebidas e acompanhamentos</h3>
          <ul className="menu-list">
            {products.map((product) => (
              <li key={product.id} className="menu-item">
                <div>
                  <h4>{product.name}</h4>
                  {product.description ? <p>{product.description}</p> : null}
                </div>
                <div className="product-buy">
                  <strong className="price">{formatPrice(product.price)}</strong>
                  <button
                    type="button"
                    className="secondary-button"
                    onClick={() => void handleAddProduct(product.id)}
                    disabled={addingProductId === product.id}
                  >
                    {addingProductId === product.id ? 'Adicionando…' : 'Adicionar'}
                  </button>
                </div>
              </li>
            ))}
          </ul>
        </div>
      )}
    </section>
  )
}
