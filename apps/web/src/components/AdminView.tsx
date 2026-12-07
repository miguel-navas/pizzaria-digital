// Admin da loja (Sprint S4 — US-1002/US-1003).
//
// Gerencia o cardápio (criar/editar item e preço) e as promoções
// (criar/editar: desconto e validade), por loja. O botão Pausar/Ativar
// (US-1003) usa o endpoint que já existia desde a S1 e dá feedback
// imediato (otimista, com reversão se o BFF falhar).
//
// Papéis (US-1002): admin da loja (`role === "store_admin"`) só vê a
// própria loja (seletor travado em `user.storeId`); admin da rede
// (`role === "network_admin"` ou sem papel informado pelo BFF) escolhe
// a loja no seletor. O servidor continua sendo a fonte de verdade da
// autorização — 403 vira mensagem pt-BR.

import { useEffect, useState } from 'react'
import {
  MENU_CATEGORIES,
  formatPrice,
  type MenuCategory,
  type Store,
} from '../data/menu'
import type { User } from '../lib/auth'
import {
  createMenuItem,
  createPromotion,
  fetchAdminMenu,
  friendlyS4Error,
  listPromotions,
  toggleMenuItemAvailability,
  updateMenuItem,
  updatePromotion,
  type AdminMenuItem,
  type Promotion,
} from '../lib/s4'
import {
  WEEKDAYS,
  defaultReportRange,
  emptyHoursJson,
  fetchStoreHours,
  friendlyS6Error,
  getReportsSummary,
  getSalesReport,
  updateStoreHours,
  type ReportsSummary,
  type SalesReport,
  type StoreHoursJson,
} from '../lib/s6'

const CATEGORY_LABELS: Record<MenuCategory, string> = {
  salgada: 'Salgada',
  doce: 'Doce',
  vegetariana: 'Vegetariana',
}

type AdminTab = 'menu' | 'promotions' | 'hours' | 'reports'

/** Preço digitado como "49,90", "49.90" ou "1.234,56" → número em reais. */
export function parsePriceInput(value: string): number | null {
  const trimmed = value.trim()
  if (!trimmed) return null
  // Com vírgula decimal, o ponto é separador de milhar ("1.234,56").
  const normalized = trimmed.includes(',')
    ? trimmed.replace(/\./g, '').replace(',', '.')
    : trimmed
  const parsed = Number(normalized)
  return Number.isFinite(parsed) && parsed > 0 ? parsed : null
}

function formatDateInput(value: string | null | undefined): string {
  if (!value) return ''
  return value.slice(0, 10)
}

export default function AdminView({ user, stores }: { user: User; stores: Store[] }) {
  const isStoreAdmin = user.role === 'store_admin' && Boolean(user.storeId)
  const lockedStoreId = isStoreAdmin ? (user.storeId as string) : null
  const [storeId, setStoreId] = useState<string | null>(
    lockedStoreId ?? stores[0]?.id ?? null,
  )
  const [tab, setTab] = useState<AdminTab>('menu')

  const [menuItems, setMenuItems] = useState<AdminMenuItem[]>([])
  const [menuLoading, setMenuLoading] = useState(false)
  const [menuError, setMenuError] = useState<string | null>(null)
  const [menuNotice, setMenuNotice] = useState<string | null>(null)

  const [promotions, setPromotions] = useState<Promotion[]>([])
  const [promosLoading, setPromosLoading] = useState(false)
  const [promosError, setPromosError] = useState<string | null>(null)
  const [promosNotice, setPromosNotice] = useState<string | null>(null)

  // Formulário de item do cardápio (criar ou editar).
  const [editingItemId, setEditingItemId] = useState<string | null>(null)
  const [itemName, setItemName] = useState('')
  const [itemDescription, setItemDescription] = useState('')
  const [itemPrice, setItemPrice] = useState('')
  const [itemCategory, setItemCategory] = useState<MenuCategory>('salgada')
  const [itemBusy, setItemBusy] = useState(false)
  const [itemFormError, setItemFormError] = useState<string | null>(null)

  // Formulário de promoção (criar ou editar).
  const [editingPromoId, setEditingPromoId] = useState<string | null>(null)
  const [promoName, setPromoName] = useState('')
  const [promoDescription, setPromoDescription] = useState('')
  const [promoDiscount, setPromoDiscount] = useState('')
  const [promoValidFrom, setPromoValidFrom] = useState('')
  const [promoValidTo, setPromoValidTo] = useState('')
  const [promoBusy, setPromoBusy] = useState(false)
  const [promoFormError, setPromoFormError] = useState<string | null>(null)

  // S6 — US-1004: horário da loja (aberto/fechado, pausa, texto e dias).
  const [hoursOpen, setHoursOpen] = useState(true)
  const [hoursPaused, setHoursPaused] = useState(false)
  const [hoursText, setHoursText] = useState('')
  const [hoursJson, setHoursJson] = useState<StoreHoursJson>(() => emptyHoursJson())
  const [hoursLoading, setHoursLoading] = useState(false)
  const [hoursError, setHoursError] = useState<string | null>(null)
  const [hoursNotice, setHoursNotice] = useState<string | null>(null)
  const [hoursBusy, setHoursBusy] = useState(false)

  // S6 — US-1005: relatórios (resumo + vendas por dia/sabor/hora/loja).
  const [reportRange, setReportRange] = useState(() => defaultReportRange())
  const [reportStoreId, setReportStoreId] = useState<string>('')
  const [reportSummary, setReportSummary] = useState<ReportsSummary | null>(null)
  const [salesReport, setSalesReport] = useState<SalesReport | null>(null)
  const [reportsLoading, setReportsLoading] = useState(false)
  const [reportsError, setReportsError] = useState<string | null>(null)

  // Loja travada do admin da loja: se o usuário mudar, trava de novo.
  useEffect(() => {
    if (lockedStoreId) setStoreId(lockedStoreId)
  }, [lockedStoreId])

  // Sem loja travada: acompanha a primeira loja disponível.
  useEffect(() => {
    if (!lockedStoreId) {
      setStoreId((current) => current ?? stores[0]?.id ?? null)
    }
  }, [stores, lockedStoreId])

  useEffect(() => {
    if (!storeId) return
    setMenuLoading(true)
    setMenuError(null)
    fetchAdminMenu(storeId)
      .then((items) => setMenuItems(items))
      .catch((err: unknown) => setMenuError(friendlyS4Error(err)))
      .finally(() => setMenuLoading(false))
  }, [storeId])

  useEffect(() => {
    if (!storeId) return
    setPromosLoading(true)
    setPromosError(null)
    listPromotions(storeId)
      .then((list) => setPromotions(list))
      .catch((err: unknown) => setPromosError(friendlyS4Error(err)))
      .finally(() => setPromosLoading(false))
  }, [storeId])

  // S6 — US-1004: carrega o horário quando a aba é aberta. Sem horário
  // cadastrado (404), usa o texto de horário da loja como ponto de partida.
  useEffect(() => {
    if (tab !== 'hours' || !storeId) return
    let cancelled = false
    setHoursLoading(true)
    setHoursError(null)
    const currentStore = stores.find((s) => s.id === storeId)
    fetchStoreHours(storeId)
      .then((hours) => {
        if (cancelled) return
        if (hours) {
          setHoursOpen(hours.isOpen !== false)
          setHoursPaused(hours.isPaused === true)
          setHoursText(hours.hoursText ?? currentStore?.hours ?? '')
          setHoursJson(hours.hoursJson ?? emptyHoursJson())
        } else {
          setHoursOpen(true)
          setHoursPaused(false)
          setHoursText(currentStore?.hours ?? '')
          setHoursJson(emptyHoursJson())
        }
      })
      .catch((err: unknown) => {
        if (!cancelled) setHoursError(friendlyS6Error(err))
      })
      .finally(() => {
        if (!cancelled) setHoursLoading(false)
      })
    return () => {
      cancelled = true
    }
  }, [tab, storeId, stores])

  // S6 — US-1005: relatórios do período, por loja (ou todas, p/ o admin
  // da rede). Recarrega ao trocar de aba, loja ou período.
  useEffect(() => {
    if (tab !== 'reports') return
    // Admin da loja sem loja travada: nada para relatar ainda.
    if (isStoreAdmin && !storeId) return
    let cancelled = false
    setReportsLoading(true)
    setReportsError(null)
    // Admin da loja: sempre a própria loja. Admin da rede: a loja do
    // filtro — vazio = todas as lojas.
    const params = {
      storeId: isStoreAdmin ? storeId || undefined : reportStoreId || undefined,
      from: reportRange.from,
      to: reportRange.to,
    }
    Promise.all([getReportsSummary(params), getSalesReport(params)])
      .then(([summary, sales]) => {
        if (cancelled) return
        setReportSummary(summary)
        setSalesReport(sales)
      })
      .catch((err: unknown) => {
        if (!cancelled) setReportsError(friendlyS6Error(err))
      })
      .finally(() => {
        if (!cancelled) setReportsLoading(false)
      })
    return () => {
      cancelled = true
    }
  }, [tab, reportStoreId, storeId, reportRange])

  const store = stores.find((s) => s.id === storeId) ?? null

  const resetItemForm = () => {
    setEditingItemId(null)
    setItemName('')
    setItemDescription('')
    setItemPrice('')
    setItemCategory('salgada')
    setItemFormError(null)
  }

  const handleEditItem = (item: AdminMenuItem) => {
    setEditingItemId(item.id)
    setItemName(item.name)
    setItemDescription(item.description)
    setItemPrice(String(item.price).replace('.', ','))
    setItemCategory(item.category)
    setItemFormError(null)
  }

  const handleSaveItem = () => {
    if (!storeId) return
    const price = parsePriceInput(itemPrice)
    if (price === null) {
      setItemFormError('Informe um preço válido maior que zero (ex.: 49,90).')
      return
    }
    setItemBusy(true)
    setItemFormError(null)
    const save = editingItemId
      ? updateMenuItem(storeId, editingItemId, {
          name: itemName,
          description: itemDescription,
          price,
          category: itemCategory,
        })
      : createMenuItem(storeId, {
          name: itemName,
          description: itemDescription,
          price,
          category: itemCategory,
        })
    save
      .then((saved) => {
        setMenuItems((list) =>
          editingItemId
            ? list.map((i) => (i.id === saved.id ? saved : i))
            : [...list, saved],
        )
        setMenuNotice(
          editingItemId ? 'Item atualizado.' : `Item "${saved.name}" criado.`,
        )
        resetItemForm()
      })
      .catch((err: unknown) => setItemFormError(friendlyS4Error(err)))
      .finally(() => setItemBusy(false))
  }

  const handleToggleAvailability = (item: AdminMenuItem) => {
    if (!storeId) return
    const next = !item.available
    // Feedback imediato (otimista); o toggle do BFF inverte o Available.
    setMenuItems((list) =>
      list.map((i) => (i.id === item.id ? { ...i, available: next } : i)),
    )
    setMenuNotice(null)
    setMenuError(null)
    toggleMenuItemAvailability(storeId, item.id)
      .then((updated) => {
        setMenuItems((list) => list.map((i) => (i.id === updated.id ? updated : i)))
        setMenuNotice(
          updated.available
            ? `Item "${updated.name}" ativado — já aparece no cardápio do cliente.`
            : `Item "${updated.name}" pausado — não aparece mais no cardápio do cliente.`,
        )
      })
      .catch((err: unknown) => {
        setMenuItems((list) =>
          list.map((i) => (i.id === item.id ? { ...i, available: item.available } : i)),
        )
        setMenuError(friendlyS4Error(err))
      })
  }

  const resetPromoForm = () => {
    setEditingPromoId(null)
    setPromoName('')
    setPromoDescription('')
    setPromoDiscount('')
    setPromoValidFrom('')
    setPromoValidTo('')
    setPromoFormError(null)
  }

  const handleEditPromo = (promo: Promotion) => {
    setEditingPromoId(promo.id)
    setPromoName(promo.name)
    setPromoDescription(promo.description ?? '')
    setPromoDiscount(String(promo.discountValue))
    setPromoValidFrom(formatDateInput(promo.validFrom))
    setPromoValidTo(formatDateInput(promo.validTo))
    setPromoFormError(null)
  }

  const handleSavePromo = () => {
    if (!storeId) return
    const discount = Number(promoDiscount.replace(',', '.'))
    if (!Number.isFinite(discount) || discount <= 0 || discount > 100) {
      setPromoFormError('Informe um desconto entre 1% e 100%.')
      return
    }
    setPromoBusy(true)
    setPromoFormError(null)
    // A tela de admin trabalha com desconto percentual (discountType "percent").
    const input = {
      name: promoName,
      description: promoDescription.trim() || undefined,
      discountType: 'percent' as const,
      discountValue: discount,
      validFrom: promoValidFrom || null,
      validTo: promoValidTo || null,
    }
    const save = editingPromoId
      ? updatePromotion(storeId, editingPromoId, input)
      : createPromotion(storeId, input)
    save
      .then((saved) => {
        setPromotions((list) =>
          editingPromoId
            ? list.map((p) => (p.id === saved.id ? saved : p))
            : [...list, saved],
        )
        setPromosNotice(
          editingPromoId ? 'Promoção atualizada.' : `Promoção "${saved.name}" criada.`,
        )
        resetPromoForm()
      })
      .catch((err: unknown) => setPromoFormError(friendlyS4Error(err)))
      .finally(() => setPromoBusy(false))
  }

  // S6 — US-1004: salva o horário da loja.
  const handleSaveHours = () => {
    if (!storeId) return
    setHoursBusy(true)
    setHoursError(null)
    setHoursNotice(null)
    updateStoreHours(storeId, {
      isOpen: hoursOpen,
      isPaused: hoursPaused,
      hoursText: hoursText.trim(),
      hoursJson,
    })
      .then(() => setHoursNotice('Horário da loja salvo.'))
      .catch((err: unknown) => setHoursError(friendlyS6Error(err)))
      .finally(() => setHoursBusy(false))
  }

  const handleToggleWeekday = (key: string, open: boolean) => {
    setHoursJson((current) => ({
      ...current,
      [key]: open ? { open: '18:00', close: '23:00' } : null,
    }))
  }

  const handleWeekdayTime = (key: string, field: 'open' | 'close', value: string) => {
    setHoursJson((current) => {
      const day = current[key]
      if (!day) return current
      return { ...current, [key]: { ...day, [field]: value } }
    })
  }

  return (
    <section className="admin" aria-label="Administração da loja">
      <h2>Administração da loja</h2>

      {isStoreAdmin && store && (
        <p role="status">
          Você administra a loja {store.name}. Só é possível gerenciar esta loja.
        </p>
      )}
      {!isStoreAdmin && stores.length > 0 && (
        <label>
          Loja
          <select value={storeId ?? ''} onChange={(event) => setStoreId(event.target.value)}>
            {stores.map((s) => (
              <option key={s.id} value={s.id}>
                {s.name}
              </option>
            ))}
          </select>
        </label>
      )}

      <nav className="shop-tabs" aria-label="Administração">
        <button
          type="button"
          aria-pressed={tab === 'menu'}
          className={tab === 'menu' ? 'filter-button active' : 'filter-button'}
          onClick={() => setTab('menu')}
        >
          Cardápio
        </button>
        <button
          type="button"
          aria-pressed={tab === 'promotions'}
          className={tab === 'promotions' ? 'filter-button active' : 'filter-button'}
          onClick={() => setTab('promotions')}
        >
          Promoções
        </button>
        <button
          type="button"
          aria-pressed={tab === 'hours'}
          className={tab === 'hours' ? 'filter-button active' : 'filter-button'}
          onClick={() => setTab('hours')}
        >
          Horário da loja
        </button>
        <button
          type="button"
          aria-pressed={tab === 'reports'}
          className={tab === 'reports' ? 'filter-button active' : 'filter-button'}
          onClick={() => setTab('reports')}
        >
          Relatórios
        </button>
      </nav>

      {tab === 'menu' && (
        <div>
          <h3>Cardápio {store ? `— ${store.name}` : ''}</h3>
          {menuLoading && <p role="status">Carregando cardápio…</p>}
          {menuError && (
            <p className="error-message" role="alert">
              {menuError}
            </p>
          )}
          {menuNotice && (
            <p className="success-message" role="status">
              {menuNotice}
            </p>
          )}
          {!menuLoading && !menuError && menuItems.length === 0 && (
            <p role="status">Nenhum item no cardápio desta loja.</p>
          )}
          {menuItems.length > 0 && (
            <ul className="cart-list">
              {menuItems.map((item) => (
                <li key={item.id} className="cart-item">
                  <div>
                    <h3>
                      {item.name} {item.available ? '' : '(pausado)'}
                    </h3>
                    <p>
                      {CATEGORY_LABELS[item.category]} · {formatPrice(item.price)}
                    </p>
                    <p>{item.description}</p>
                  </div>
                  <div className="kitchen-actions">
                    <button
                      type="button"
                      onClick={() => handleToggleAvailability(item)}
                    >
                      {item.available ? 'Pausar' : 'Ativar'}
                    </button>
                    <button
                      type="button"
                      className="link-button"
                      onClick={() => handleEditItem(item)}
                    >
                      Editar
                    </button>
                  </div>
                </li>
              ))}
            </ul>
          )}

          <h3>{editingItemId ? 'Editar item' : 'Novo item'}</h3>
          <div className="admin-form">
            <label>
              Nome
              <input
                type="text"
                value={itemName}
                onChange={(event) => setItemName(event.target.value)}
              />
            </label>
            <label>
              Descrição
              <input
                type="text"
                value={itemDescription}
                onChange={(event) => setItemDescription(event.target.value)}
              />
            </label>
            <label>
              Preço (R$)
              <input
                type="text"
                inputMode="decimal"
                value={itemPrice}
                onChange={(event) => setItemPrice(event.target.value)}
                placeholder="49,90"
              />
            </label>
            <label>
              Categoria
              <select
                value={itemCategory}
                onChange={(event) => setItemCategory(event.target.value as MenuCategory)}
              >
                {MENU_CATEGORIES.map((c) => (
                  <option key={c} value={c}>
                    {CATEGORY_LABELS[c]}
                  </option>
                ))}
              </select>
            </label>
            {itemFormError && (
              <p className="error-message" role="alert">
                {itemFormError}
              </p>
            )}
            <button type="button" onClick={handleSaveItem} disabled={itemBusy}>
              {itemBusy ? 'Salvando…' : editingItemId ? 'Salvar alterações' : 'Criar item'}
            </button>
            {editingItemId && (
              <button type="button" className="link-button" onClick={resetItemForm}>
                Cancelar edição
              </button>
            )}
          </div>
        </div>
      )}

      {tab === 'promotions' && (
        <div>
          <h3>Promoções {store ? `— ${store.name}` : ''}</h3>
          {promosLoading && <p role="status">Carregando promoções…</p>}
          {promosError && (
            <p className="error-message" role="alert">
              {promosError}
            </p>
          )}
          {promosNotice && (
            <p className="success-message" role="status">
              {promosNotice}
            </p>
          )}
          {!promosLoading && !promosError && promotions.length === 0 && (
            <p role="status">Nenhuma promoção cadastrada nesta loja.</p>
          )}
          {promotions.length > 0 && (
            <ul className="cart-list">
              {promotions.map((promo) => (
                <li key={promo.id} className="cart-item">
                  <div>
                    <h3>
                      {promo.name} —{' '}
                      {promo.discountType === 'fixed'
                        ? `${formatPrice(promo.discountValue)} off`
                        : `${promo.discountValue}% off`}
                    </h3>
                    {promo.description && <p>{promo.description}</p>}
                    <p>
                      {promo.validFrom ? `De ${formatDateInput(promo.validFrom)}` : 'Sem início'} ·{' '}
                      {promo.validTo ? `até ${formatDateInput(promo.validTo)}` : 'sem fim'}
                      {promo.active ? '' : ' · inativa'}
                    </p>
                  </div>
                  <button
                    type="button"
                    className="link-button"
                    onClick={() => handleEditPromo(promo)}
                  >
                    Editar
                  </button>
                </li>
              ))}
            </ul>
          )}

          <h3>{editingPromoId ? 'Editar promoção' : 'Nova promoção'}</h3>
          <div className="admin-form">
            <label>
              Nome
              <input
                type="text"
                value={promoName}
                onChange={(event) => setPromoName(event.target.value)}
              />
            </label>
            <label>
              Descrição
              <input
                type="text"
                value={promoDescription}
                onChange={(event) => setPromoDescription(event.target.value)}
              />
            </label>
            <label>
              Desconto (%)
              <input
                type="text"
                inputMode="decimal"
                value={promoDiscount}
                onChange={(event) => setPromoDiscount(event.target.value)}
                placeholder="10"
              />
            </label>
            <label>
              Válida de
              <input
                type="date"
                value={promoValidFrom}
                onChange={(event) => setPromoValidFrom(event.target.value)}
              />
            </label>
            <label>
              Válida até
              <input
                type="date"
                value={promoValidTo}
                onChange={(event) => setPromoValidTo(event.target.value)}
              />
            </label>
            {promoFormError && (
              <p className="error-message" role="alert">
                {promoFormError}
              </p>
            )}
            <button type="button" onClick={handleSavePromo} disabled={promoBusy}>
              {promoBusy ? 'Salvando…' : editingPromoId ? 'Salvar alterações' : 'Criar promoção'}
            </button>
            {editingPromoId && (
              <button type="button" className="link-button" onClick={resetPromoForm}>
                Cancelar edição
              </button>
            )}
          </div>
        </div>
      )}
      {tab === 'hours' && (
        <div>
          <h3>Horário da loja {store ? `— ${store.name}` : ''}</h3>
          {hoursLoading && <p role="status">Carregando horário…</p>}
          {hoursError && (
            <p className="error-message" role="alert">
              {hoursError}
            </p>
          )}
          {hoursNotice && (
            <p className="success-message" role="status">
              {hoursNotice}
            </p>
          )}
          {!hoursLoading && (
            <div className="admin-form">
              <label className="checkbox-row">
                <input
                  type="checkbox"
                  checked={hoursOpen}
                  onChange={(event) => setHoursOpen(event.target.checked)}
                />
                Loja aberta (dentro do horário de funcionamento)
              </label>
              <label className="checkbox-row">
                <input
                  type="checkbox"
                  checked={hoursPaused}
                  onChange={(event) => setHoursPaused(event.target.checked)}
                />
                Loja pausada (não aceita pedidos no momento)
              </label>
              <label>
                Horário exibido aos clientes
                <input
                  type="text"
                  value={hoursText}
                  onChange={(event) => setHoursText(event.target.value)}
                  placeholder="Ter–Dom, 18h às 23h"
                />
              </label>
              <fieldset>
                <legend>Horário por dia da semana</legend>
                {WEEKDAYS.map((day) => {
                  const dayHours = hoursJson[day.key] ?? null
                  return (
                    <div key={day.key} className="form-field">
                      <label className="checkbox-row">
                        <input
                          type="checkbox"
                          checked={dayHours !== null}
                          onChange={(event) => handleToggleWeekday(day.key, event.target.checked)}
                        />
                        {day.label}
                      </label>
                      {dayHours && (
                        <>
                          <label>
                            Abertura
                            <input
                              type="time"
                              aria-label={`${day.label} — abertura`}
                              value={dayHours.open}
                              onChange={(event) =>
                                handleWeekdayTime(day.key, 'open', event.target.value)
                              }
                            />
                          </label>
                          <label>
                            Fechamento
                            <input
                              type="time"
                              aria-label={`${day.label} — fechamento`}
                              value={dayHours.close}
                              onChange={(event) =>
                                handleWeekdayTime(day.key, 'close', event.target.value)
                              }
                            />
                          </label>
                        </>
                      )}
                    </div>
                  )
                })}
              </fieldset>
              <button type="button" onClick={handleSaveHours} disabled={hoursBusy}>
                {hoursBusy ? 'Salvando…' : 'Salvar horário'}
              </button>
            </div>
          )}
        </div>
      )}

      {tab === 'reports' && (
        <div>
          <h3>Relatórios {store ? `— ${store.name}` : ''}</h3>
          <div className="admin-form">
            {!isStoreAdmin && (
              <label>
                Loja
                <select
                  aria-label="Loja do relatório"
                  value={reportStoreId}
                  onChange={(event) => setReportStoreId(event.target.value)}
                >
                  <option value="">Todas as lojas</option>
                  {stores.map((s) => (
                    <option key={s.id} value={s.id}>
                      {s.name}
                    </option>
                  ))}
                </select>
              </label>
            )}
            <label>
              De
              <input
                type="date"
                aria-label="Período — de"
                value={reportRange.from}
                onChange={(event) =>
                  setReportRange((current) => ({ ...current, from: event.target.value }))
                }
              />
            </label>
            <label>
              Até
              <input
                type="date"
                aria-label="Período — até"
                value={reportRange.to}
                onChange={(event) =>
                  setReportRange((current) => ({ ...current, to: event.target.value }))
                }
              />
            </label>
          </div>
          {reportsLoading && <p role="status">Carregando relatórios…</p>}
          {reportsError && (
            <p className="error-message" role="alert">
              {reportsError}
            </p>
          )}
          {!reportsLoading && reportSummary && (
            <>
              <div className="report-cards" role="group" aria-label="Resumo do período">
                <p data-testid="report-orders">Pedidos: {reportSummary.orders}</p>
                <p data-testid="report-revenue">
                  Receita: {formatPrice(reportSummary.revenue)}
                </p>
                <p data-testid="report-average-ticket">
                  Ticket médio: {formatPrice(reportSummary.averageTicket)}
                </p>
                <p data-testid="report-avg-prep">
                  Tempo médio de preparo:{' '}
                  {reportSummary.avgPrepMinutes !== null &&
                  reportSummary.avgPrepMinutes !== undefined
                    ? `${reportSummary.avgPrepMinutes} min`
                    : '—'}
                </p>
                <p data-testid="report-avg-delivery">
                  Tempo médio de entrega:{' '}
                  {reportSummary.avgDeliveryMinutes !== null &&
                  reportSummary.avgDeliveryMinutes !== undefined
                    ? `${reportSummary.avgDeliveryMinutes} min`
                    : '—'}
                </p>
              </div>
              {salesReport && (
                <>
                  <h4>Vendas por dia</h4>
                  {salesReport.byDay.length === 0 ? (
                    <p role="status">Sem vendas no período.</p>
                  ) : (
                    <table>
                      <thead>
                        <tr>
                          <th>Dia</th>
                          <th>Pedidos</th>
                          <th>Receita</th>
                          <th></th>
                        </tr>
                      </thead>
                      <tbody>
                        {salesReport.byDay.map((day) => {
                          const max = Math.max(
                            1,
                            ...salesReport.byDay.map((d) => d.revenue),
                          )
                          const width = Math.max(2, Math.round((day.revenue / max) * 100))
                          return (
                            <tr key={day.date}>
                              <td>{day.date}</td>
                              <td>{day.orders}</td>
                              <td>{formatPrice(day.revenue)}</td>
                              <td>
                                <div
                                  data-testid="sales-bar"
                                  aria-label={`Receita de ${day.date}: ${formatPrice(day.revenue)}`}
                                  style={{
                                    width: `${width}%`,
                                    height: '12px',
                                    background: '#c0392b',
                                  }}
                                />
                              </td>
                            </tr>
                          )
                        })}
                      </tbody>
                    </table>
                  )}
                  <h4>Vendas por sabor</h4>
                  {salesReport.byFlavor.length === 0 ? (
                    <p role="status">Sem vendas por sabor no período.</p>
                  ) : (
                    <table>
                      <thead>
                        <tr>
                          <th>Sabor</th>
                          <th>Pedidos</th>
                          <th>Receita</th>
                        </tr>
                      </thead>
                      <tbody>
                        {salesReport.byFlavor.map((row) => (
                          <tr key={row.flavor}>
                            <td>{row.flavor}</td>
                            <td>{row.orders}</td>
                            <td>{formatPrice(row.revenue)}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  )}
                  <h4>Vendas por hora</h4>
                  {salesReport.byHour.length === 0 ? (
                    <p role="status">Sem vendas por hora no período.</p>
                  ) : (
                    <table>
                      <thead>
                        <tr>
                          <th>Hora</th>
                          <th>Pedidos</th>
                        </tr>
                      </thead>
                      <tbody>
                        {salesReport.byHour.map((row) => (
                          <tr key={row.hour}>
                            <td>{String(row.hour).padStart(2, '0')}h</td>
                            <td>{row.orders}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  )}
                  <h4>Vendas por loja</h4>
                  {salesReport.byStore.length === 0 ? (
                    <p role="status">Sem vendas por loja no período.</p>
                  ) : (
                    <table>
                      <thead>
                        <tr>
                          <th>Loja</th>
                          <th>Pedidos</th>
                          <th>Receita</th>
                        </tr>
                      </thead>
                      <tbody>
                        {salesReport.byStore.map((row) => (
                          <tr key={row.storeId}>
                            <td>
                              {stores.find((s) => s.id === row.storeId)?.name ?? row.storeId}
                            </td>
                            <td>{row.orders}</td>
                            <td>{formatPrice(row.revenue)}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  )}
                </>
              )}
            </>
          )}
        </div>
      )}
    </section>
  )
}
