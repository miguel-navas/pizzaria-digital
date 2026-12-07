import { useEffect, useState } from 'react'
import {
  DEMO_MENU,
  MENU_CATEGORIES,
  STORES,
  formatDistance,
  formatPrice,
  type MenuCategory,
  type MenuItem,
  type Store,
} from './data/menu'
import { fetchStoreHome, fetchStores, type StoreHome } from './lib/api'
import { fetchMe, getRefreshToken, logout, type User } from './lib/auth'
import { ForgotPasswordForm, LoginForm, RegisterForm } from './components/AuthForms'
import { AddressesScreen, ProfileScreen } from './components/AccountScreens'
import PizzaBuilder from './components/PizzaBuilder'
import CartView from './components/CartView'
import Checkout from './components/Checkout'
import OrdersView from './components/OrdersView'
import DeliveryZones from './components/DeliveryZones'
import KitchenView from './components/KitchenView'
import PickupConfirmView from './components/PickupConfirmView'
import AdminView from './components/AdminView'
import LoyaltyView, { LoyaltySummary } from './components/LoyaltyView'
import { getMenu } from './lib/menuCache'
import {
  clearCart,
  clearGuestCart,
  fallbackBuilderOptions,
  fetchBuilderOptions,
  getCart,
  guestCartItemCount,
  loadGuestCart,
  syncCart,
  type BuilderOptions,
  type Cart,
  type GuestCartItem,
} from './lib/cart'
import './App.css'

type AccountView = 'home' | 'login' | 'register' | 'forgot' | 'profile' | 'addresses'

type ShopView = 'menu' | 'builder' | 'cart' | 'checkout' | 'orders' | 'kitchen' | 'pickup' | 'admin' | 'loyalty'

type CategoryFilter = 'todas' | MenuCategory

const CATEGORY_LABELS: Record<MenuCategory, string> = {
  salgada: 'Salgada',
  doce: 'Doce',
  vegetariana: 'Vegetariana',
}

const SEARCH_DEBOUNCE_MS = 300

function demoHome(store: Store): StoreHome {
  return {
    store,
    promotions: [],
    categories: [...MENU_CATEGORIES],
    stamps: { current: 0, goal: 10 },
    lastOrder: null,
  }
}

function matchesSearch(item: MenuItem, query: string): boolean {
  const needle = query.trim().toLocaleLowerCase('pt-BR')
  if (!needle) return true
  const haystack = [item.name, item.description, ...(item.ingredients ?? [])]
    .join(' ')
    .toLocaleLowerCase('pt-BR')
  return haystack.includes(needle)
}

function App() {
  const [stores, setStores] = useState<Store[]>([])
  const [storesStatus, setStoresStatus] = useState<'loading' | 'ready' | 'fallback' | 'empty'>(
    'loading',
  )
  const [storeId, setStoreId] = useState<string | null>(null)
  const [locating, setLocating] = useState(false)
  const [locationMessage, setLocationMessage] = useState<string | null>(null)
  const [nearestStoreId, setNearestStoreId] = useState<string | null>(null)

  const [home, setHome] = useState<StoreHome | null>(null)
  const [homeLoading, setHomeLoading] = useState(false)

  const [menu, setMenu] = useState<MenuItem[]>([])
  const [menuOffline, setMenuOffline] = useState(false)
  const [menuLoading, setMenuLoading] = useState(false)

  const [category, setCategory] = useState<CategoryFilter>('todas')
  const [query, setQuery] = useState('')
  const [debouncedQuery, setDebouncedQuery] = useState('')

  // Conta (US-101/102/103): sessão restaurada do localStorage; sem login,
  // o fluxo de loja/catálogo continua funcionando como antes.
  const [user, setUser] = useState<User | null>(null)
  const [view, setView] = useState<AccountView>('home')

  // Montador e carrinho (S2): visão da loja, carrinho do servidor (logado)
  // e carrinho de convidado (localStorage, sem preços).
  const [shopView, setShopView] = useState<ShopView>('menu')
  const [cart, setCart] = useState<Cart | null>(null)
  const [guestItems, setGuestItems] = useState<GuestCartItem[]>(() => loadGuestCart())
  const [builderOptions, setBuilderOptions] = useState<BuilderOptions | null>(null)
  const [builderOptionsOffline, setBuilderOptionsOffline] = useState(false)
  const [syncNotice, setSyncNotice] = useState<string | null>(null)

  // Restaura a sessão ao abrir o app (o /me tenta um refresh se o token expirou).
  useEffect(() => {
    if (!getRefreshToken()) return
    let cancelled = false
    fetchMe()
      .then((me) => {
        if (!cancelled) setUser(me)
      })
      .catch(() => {
        // Sem sessão válida: segue sem login (tokens já limpos pelo cliente).
      })
    return () => {
      cancelled = true
    }
  }, [])

  const handleAuthSuccess = (loggedUser: User) => {
    setUser(loggedUser)
    setView('home')
    // Sincroniza o carrinho de convidado (se houver) e carrega o carrinho
    // do servidor; o localStorage só é esvaziado após o sync com sucesso.
    const local = loadGuestCart()
    if (local.length === 0) {
      getCart()
        .then((serverCart) => setCart(serverCart))
        .catch(() => undefined)
      return
    }
    const syncStoreId = local[0].storeId
    syncCart(syncStoreId, local)
      .then((result) => {
        clearGuestCart()
        setGuestItems([])
        setCart(result.cart)
        if (result.skipped.length > 0) {
          setSyncNotice(
            `Carrinho sincronizado, mas ${result.skipped.length} ${result.skipped.length === 1 ? 'item não pôde' : 'itens não puderam'} ser aproveitados: ${result.skipped.map((s) => s.reason).join('; ')}`,
          )
        } else {
          setSyncNotice(`Carrinho sincronizado com ${result.cart.items.length} ${result.cart.items.length === 1 ? 'item' : 'itens'} da sua visita anterior.`)
        }
      })
      .catch(() => {
        setSyncNotice(
          'Não foi possível sincronizar seu carrinho com a conta — ele continua salvo no aparelho.',
        )
      })
  }

  const handleLogout = () => {
    void logout().finally(() => {
      setUser(null)
      setCart(null)
      setView('home')
      setShopView('menu')
    })
  }

  // Recarrega o carrinho do servidor quando há sessão (restauração ou login).
  useEffect(() => {
    if (!user) return
    let cancelled = false
    getCart()
      .then((serverCart) => {
        if (!cancelled) setCart(serverCart)
      })
      .catch(() => undefined)
    return () => {
      cancelled = true
    }
  }, [user])

  /** Recarrega convidado + servidor (após adicionar/remover/editar item). */
  const refreshCart = () => {
    setGuestItems(loadGuestCart())
    if (user) {
      getCart()
        .then((serverCart) => setCart(serverCart))
        .catch(() => undefined)
    }
  }

  // S6 — US-903: resgate de fidelidade — abrir o montador com a pizza
  // grátis pré-configurada (tamanho G + borda de requeijão). O `key`
  // força o montador a remontar com a pré-seleção.
  const [redeemPreset, setRedeemPreset] = useState(0)
  const handleRedeemPizza = () => {
    setRedeemPreset((current) => current + 1)
    setShopView('builder')
  }

  // Opções do montador da loja selecionada; offline, usa o fallback do
  // contrato (ver src/lib/cart.ts) e avisa no montador.
  useEffect(() => {
    if (!storeId) return
    let cancelled = false
    fetchBuilderOptions(storeId)
      .then((options) => {
        if (cancelled) return
        setBuilderOptions(options)
        setBuilderOptionsOffline(false)
      })
      .catch(() => {
        if (cancelled) return
        setBuilderOptions(fallbackBuilderOptions(storeId))
        setBuilderOptionsOffline(true)
      })
    return () => {
      cancelled = true
    }
  }, [storeId])

  const cartCount = user
    ? (cart?.items.reduce((sum, item) => sum + item.quantity, 0) ?? 0)
    : guestCartItemCount(guestItems)
  const cartStoreId = user
    ? (cart?.storeId ?? null)
    : (guestItems[0]?.storeId ?? null)
  const cartHasItems = user ? (cart?.items.length ?? 0) > 0 : guestItems.length > 0
  // O carrinho é por loja: trocar de loja com carrinho ativo de outra loja
  // mostra o aviso (a API responderia store_mismatch ao adicionar).
  const storeMismatchWarning =
    storeId !== null && cartStoreId !== null && cartStoreId !== storeId && cartHasItems
  const cartStoreName =
    stores.find((s) => s.id === cartStoreId)?.name ?? cartStoreId ?? ''

  const handleClearCartForStoreSwitch = () => {
    if (user) {
      clearCart()
        .catch(() => undefined)
        .finally(() => setCart(null))
    } else {
      clearGuestCart()
      setGuestItems([])
    }
    setSyncNotice(null)
  }

  const firstName = user?.name.split(' ')[0] ?? ''

  const store = stores.find((s) => s.id === storeId) ?? null

  // S6 — US-1004: horário da loja. `openNow`/`isPaused` vêm do BFF;
  // sem eles, vale o `status` antigo ("Fechada"). Loja fechada ou
  // pausada não aceita pedidos (o botão de checkout é desabilitado).
  const storeIsPaused = store?.isPaused === true
  const storeClosed =
    store !== null &&
    (storeIsPaused ||
      store.openNow === false ||
      (store.openNow === undefined && store.status === 'Fechada'))
  const storeClosedReason = storeClosed
    ? storeIsPaused
      ? 'Loja pausada — a loja não está aceitando pedidos no momento.'
      : 'Loja fechada no momento — a loja não está aceitando pedidos agora.'
    : null
  const storePeak = store?.peak === true

  // Lojas: busca no BFF; em caso de erro, usa as lojas demo locais.
  useEffect(() => {
    let cancelled = false
    fetchStores()
      .then((list) => {
        if (cancelled) return
        if (list.length === 0) {
          setStores([])
          setStoresStatus('empty')
          return
        }
        setStores(list)
        setStoresStatus('ready')
        setStoreId((current) => current ?? list[0].id)
      })
      .catch(() => {
        if (cancelled) return
        setStores(STORES)
        setStoresStatus('fallback')
        setStoreId((current) => current ?? STORES[0].id)
      })
    return () => {
      cancelled = true
    }
  }, [])

  // Home da loja + cardápio, sempre que a loja selecionada muda.
  useEffect(() => {
    if (!storeId) return
    let cancelled = false
    setHomeLoading(true)
    setMenuLoading(true)
    fetchStoreHome(storeId)
      .then((result) => {
        if (!cancelled) setHome(result)
      })
      .catch(() => {
        if (cancelled) return
        // Sem home do BFF (offline): mostra a home demo da loja selecionada.
        const fallbackStore = stores.find((s) => s.id === storeId) ?? STORES[0]
        setHome(demoHome(fallbackStore))
      })
      .finally(() => {
        if (!cancelled) setHomeLoading(false)
      })
    getMenu(storeId)
      .then((result) => {
        if (cancelled) return
        setMenu(result.items)
        setMenuOffline(result.source !== 'network')
      })
      .catch(() => {
        if (!cancelled) {
          setMenu(DEMO_MENU)
          setMenuOffline(true)
        }
      })
      .finally(() => {
        if (!cancelled) setMenuLoading(false)
      })
    return () => {
      cancelled = true
    }
  }, [storeId, stores])

  // Busca com debounce simples: só filtra 300 ms após a última tecla.
  useEffect(() => {
    const timer = window.setTimeout(() => setDebouncedQuery(query), SEARCH_DEBOUNCE_MS)
    return () => window.clearTimeout(timer)
  }, [query])

  const handleUseLocation = () => {
    if (!('geolocation' in navigator)) {
      setLocationMessage(
        'Não foi possível usar sua localização — mostrando as lojas sem ordenar por distância.',
      )
      return
    }
    setLocating(true)
    setLocationMessage(null)
    navigator.geolocation.getCurrentPosition(
      (position) => {
        const { latitude, longitude } = position.coords
        fetchStores(latitude, longitude)
          .then((list) => {
            if (list.length === 0) return
            setStores(list)
            setStoresStatus('ready')
            const withDistance = list.filter((s) => s.distanceKm !== null && s.distanceKm !== undefined)
            const nearest =
              withDistance.length > 0
                ? withDistance.reduce((a, b) =>
                    (a.distanceKm ?? Infinity) <= (b.distanceKm ?? Infinity) ? a : b,
                  )
                : list[0]
            setNearestStoreId(nearest.id)
            setStoreId(nearest.id)
          })
          .catch(() => {
            setLocationMessage(
              'Não foi possível usar sua localização — mostrando as lojas sem ordenar por distância.',
            )
          })
          .finally(() => setLocating(false))
      },
      () => {
        setLocating(false)
        setLocationMessage(
          'Não foi possível usar sua localização — mostrando as lojas sem ordenar por distância.',
        )
      },
    )
  }

  const visibleMenu = menu.filter(
    (item) =>
      (category === 'todas' || item.category === category) && matchesSearch(item, debouncedQuery),
  )

  return (
    <div className="app">
      <header className="header">
        <h1>Pizzaria Digital</h1>
        <p className="tagline">Pizza boa, pedido fácil — retire no balcão ou receba em casa.</p>
        <nav className="account-nav" aria-label="Conta">
          {user ? (
            <>
              <span data-testid="user-greeting">Olá, {firstName}</span>
              <button type="button" className="link-button" onClick={() => setView('profile')}>
                Minha conta
              </button>
              <button
                type="button"
                className="link-button"
                onClick={() => setView('addresses')}
              >
                Meus endereços
              </button>
              <button type="button" className="link-button" onClick={handleLogout}>
                Sair
              </button>
            </>
          ) : (
            <>
              <button type="button" className="link-button" onClick={() => setView('login')}>
                Entrar
              </button>
              <button
                type="button"
                className="link-button"
                onClick={() => setView('register')}
              >
                Criar conta
              </button>
            </>
          )}
        </nav>
      </header>

      {view !== 'home' && (
        <p>
          <button type="button" className="link-button" onClick={() => setView('home')}>
            ← Voltar ao cardápio
          </button>
        </p>
      )}

      {view === 'login' && (
        <LoginForm
          onSuccess={handleAuthSuccess}
          onGoRegister={() => setView('register')}
          onGoForgot={() => setView('forgot')}
        />
      )}
      {view === 'register' && (
        <RegisterForm onSuccess={handleAuthSuccess} onGoLogin={() => setView('login')} />
      )}
      {view === 'forgot' && <ForgotPasswordForm onGoLogin={() => setView('login')} />}
      {view === 'profile' && user && (
        <ProfileScreen
          user={user}
          onUserChange={setUser}
          onLogout={handleLogout}
          onGoAddresses={() => setView('addresses')}
        />
      )}
      {view === 'addresses' && user && <AddressesScreen />}

      {view === 'home' && (
      <main>
        <section className="store-picker" aria-label="Seleção de loja">
          <label htmlFor="store-select">Escolha a loja</label>
          {storesStatus === 'loading' && <p role="status">Carregando lojas…</p>}
          {storesStatus === 'empty' && (
            <p role="status">Nenhuma loja encontrada no momento.</p>
          )}
          {storesStatus === 'fallback' && (
            <p className="offline-note" role="status">
              Não foi possível carregar as lojas — mostrando as lojas de demonstração.
            </p>
          )}
          {stores.length > 0 && store && (
            <>
              <select
                id="store-select"
                value={store.id}
                onChange={(event) => setStoreId(event.target.value)}
              >
                {stores.map((s) => (
                  <option key={s.id} value={s.id}>
                    {s.name}
                    {s.id === nearestStoreId ? ' (mais próxima)' : ''}
                  </option>
                ))}
              </select>
              <p className="store-info" data-testid="store-info">
                {store.address} · {store.hours} · {store.status ?? 'Aberta'}
                {formatDistance(store.distanceKm)
                  ? ` · ${formatDistance(store.distanceKm)} de você`
                  : ''}
                {store.id === nearestStoreId ? ' · Loja mais próxima' : ''}
              </p>
              {/* S6 — US-1004: loja fechada/pausada ou em pico de movimento. */}
              {storeClosed && (
                <p className="closed-warning" role="alert">
                  {storeIsPaused
                    ? 'Loja pausada — você pode ver o cardápio, mas a loja não está aceitando pedidos agora.'
                    : 'Esta loja está fechada no momento — você pode ver o cardápio, mas a loja não está aceitando pedidos agora.'}
                  {store.hours ? ` Horário: ${store.hours}.` : ''}
                </p>
              )}
              {storePeak && !storeClosed && (
                <p className="closed-warning" role="status">
                  Fila cheia — o prazo de entrega está maior.
                </p>
              )}
            </>
          )}
          {stores.length === 0 && (
            <select id="store-select" disabled aria-label="Escolha a loja">
              <option>Carregando lojas…</option>
            </select>
          )}
          <button
            type="button"
            className="location-button"
            onClick={handleUseLocation}
            disabled={locating || storesStatus === 'loading'}
          >
            {locating ? 'Buscando sua localização…' : 'Usar minha localização'}
          </button>
          {locationMessage && (
            <p className="location-message" role="status">
              {locationMessage}
            </p>
          )}
          {/* S4 — US-601: zonas e taxas de entrega da loja selecionada. */}
          {store && (
            <DeliveryZones storeId={store.id} distanceKm={store.distanceKm} />
          )}
        </section>

        {syncNotice && (
          <p className="success-message" role="status">
            {syncNotice}
          </p>
        )}
        {storeMismatchWarning && (
          <p className="closed-warning" role="alert">
            Seu carrinho pertence à loja {cartStoreName}. O carrinho é por loja: novos itens
            só podem ser dessa loja — a loja atual não aceita itens de outro carrinho.
            <br />
            <button
              type="button"
              className="link-button danger"
              onClick={handleClearCartForStoreSwitch}
            >
              Esvaziar carrinho e trocar de loja
            </button>
          </p>
        )}

        <nav className="shop-tabs" aria-label="Loja">
          <button
            type="button"
            aria-pressed={shopView === 'menu'}
            className={shopView === 'menu' ? 'filter-button active' : 'filter-button'}
            onClick={() => setShopView('menu')}
          >
            Cardápio
          </button>
          <button
            type="button"
            aria-pressed={shopView === 'builder'}
            className={shopView === 'builder' ? 'filter-button active' : 'filter-button'}
            onClick={() => setShopView('builder')}
          >
            Montar pizza
          </button>
          <button
            type="button"
            aria-pressed={shopView === 'cart'}
            className={shopView === 'cart' ? 'filter-button active' : 'filter-button'}
            onClick={() => setShopView('cart')}
          >
            Carrinho ({cartCount})
          </button>
          {user && (
            <button
              type="button"
              aria-pressed={shopView === 'orders'}
              className={shopView === 'orders' ? 'filter-button active' : 'filter-button'}
              onClick={() => setShopView('orders')}
            >
              Meus pedidos
            </button>
          )}
          {/* S5 — US-901/902: fidelidade (selos e extrato). */}
          {user && (
            <button
              type="button"
              aria-pressed={shopView === 'loyalty'}
              className={shopView === 'loyalty' ? 'filter-button active' : 'filter-button'}
              onClick={() => setShopView('loyalty')}
            >
              Fidelidade
            </button>
          )}
        </nav>

        {/* S4 — Operação da loja (KDS, retirada e admin): telas da equipe. */}
        {user && (
          <nav className="shop-tabs" aria-label="Operação da loja">
            <button
              type="button"
              aria-pressed={shopView === 'kitchen'}
              className={shopView === 'kitchen' ? 'filter-button active' : 'filter-button'}
              onClick={() => setShopView('kitchen')}
            >
              Cozinha (KDS)
            </button>
            <button
              type="button"
              aria-pressed={shopView === 'pickup'}
              className={shopView === 'pickup' ? 'filter-button active' : 'filter-button'}
              onClick={() => setShopView('pickup')}
            >
              Retirada no balcão
            </button>
            <button
              type="button"
              aria-pressed={shopView === 'admin'}
              className={shopView === 'admin' ? 'filter-button active' : 'filter-button'}
              onClick={() => setShopView('admin')}
            >
              Administração
            </button>
          </nav>
        )}

        {shopView === 'builder' && store && (
          <PizzaBuilder
            key={`builder-${redeemPreset}`}
            storeId={store.id}
            menu={menu}
            options={builderOptions}
            optionsOffline={builderOptionsOffline}
            isLoggedIn={user !== null}
            cartStoreId={cartStoreId}
            onCartChanged={refreshCart}
            initialSize={redeemPreset > 0 ? 'G' : undefined}
            initialCrust={redeemPreset > 0 ? 'requeijao' : undefined}
          />
        )}

        {shopView === 'cart' && (
          <CartView
            storeId={storeId}
            cart={cart}
            guestItems={guestItems}
            isLoggedIn={user !== null}
            menu={menu}
            options={builderOptions}
            onCartChanged={refreshCart}
            onCheckout={() => setShopView('checkout')}
            storeClosedReason={storeClosedReason}
          />
        )}

        {shopView === 'checkout' && user && (
          <Checkout
            storeId={storeId}
            storeName={store?.name}
            cart={cart}
            onCartChanged={refreshCart}
            onGoAddresses={() => setView('addresses')}
            onViewOrders={() => setShopView('orders')}
            onBackToMenu={() => setShopView('menu')}
          />
        )}

        {shopView === 'checkout' && !user && (
          <section className="checkout" aria-label="Checkout">
            <h2>Finalizar pedido</h2>
            <p role="status">
              Faça login para finalizar o pedido.
            </p>
            <button type="button" className="link-button" onClick={() => setView('login')}>
              Entrar
            </button>
          </section>
        )}

        {shopView === 'orders' && user && <OrdersView />}

        {shopView === 'loyalty' && user && <LoyaltyView onRedeem={handleRedeemPizza} />}

        {shopView === 'kitchen' && user && (
          <KitchenView stores={stores} initialStoreId={storeId} />
        )}

        {shopView === 'pickup' && user && (
          <PickupConfirmView stores={stores} initialStoreId={storeId} />
        )}

        {shopView === 'admin' && user && <AdminView user={user} stores={stores} />}

        {shopView === 'menu' && store && (
          <section className="store-home" aria-label="Home da loja">
            <h2>{store.name}</h2>
            {homeLoading && <p role="status">Carregando dados da loja…</p>}
            {home && !homeLoading && (
              <>
                <p>
                  Categorias:{' '}
                  {home.categories.map((c) => CATEGORY_LABELS[c]).join(' · ')}
                </p>
                <p data-testid="stamps-progress">
                  Selos de fidelidade: {home.stamps.current}/{home.stamps.goal}
                </p>
                {/* S5 — US-901: resumo compacto de selos da conta (quando logado). */}
                {user && <LoyaltySummary onOpenLoyalty={() => setShopView('loyalty')} />}
                <progress
                  value={home.stamps.current}
                  max={home.stamps.goal}
                  aria-label={`Selos de fidelidade: ${home.stamps.current} de ${home.stamps.goal}`}
                >
                  {home.stamps.current}/{home.stamps.goal}
                </progress>
                <div className="last-order">
                  <h3>Último pedido</h3>
                  {home.lastOrder === null || home.lastOrder === undefined ? (
                    <p>Faça login para ver seus pedidos.</p>
                  ) : (
                    <p>Seu último pedido está a caminho.</p>
                  )}
                </div>
                <div className="promotions">
                  <h3>Promoções</h3>
                  {home.promotions.length === 0 ? (
                    <p>Sem promoções no momento.</p>
                  ) : (
                    <ul>
                      {home.promotions.map((promo) => (
                        <li key={promo.id}>
                          <strong>{promo.title}</strong>
                          {promo.description ? <p>{promo.description}</p> : null}
                        </li>
                      ))}
                    </ul>
                  )}
                </div>
              </>
            )}
          </section>
        )}

        {shopView === 'menu' && (
        <section className="menu" aria-label="Cardápio">
          <h2>Cardápio</h2>
          <div className="menu-filters" role="group" aria-label="Filtrar por categoria">
            {(['todas', ...MENU_CATEGORIES] as CategoryFilter[]).map((c) => (
              <button
                key={c}
                type="button"
                aria-pressed={category === c}
                className={category === c ? 'filter-button active' : 'filter-button'}
                onClick={() => setCategory(c)}
              >
                {c === 'todas' ? 'Todas' : CATEGORY_LABELS[c]}
              </button>
            ))}
          </div>
          <label htmlFor="menu-search">Buscar no cardápio</label>
          <input
            id="menu-search"
            type="search"
            value={query}
            onChange={(event) => setQuery(event.target.value)}
            placeholder="Busque por nome ou ingrediente"
          />
          {menuLoading && menu.length === 0 && <p role="status">Carregando cardápio…</p>}
          {menuOffline && (
            <p className="offline-note" role="status">
              Você está vendo o cardápio salvo no aparelho — sem conexão no momento.
            </p>
          )}
          {visibleMenu.length === 0 && !menuLoading ? (
            <p role="status">Nenhum item encontrado para essa busca.</p>
          ) : (
            <ul className="menu-list">
              {visibleMenu.map((item) => {
                // S5 — US-801: preço riscado quando há promoção ativa.
                const hasPromo =
                  item.promotionalPrice !== null && item.promotionalPrice !== undefined
                const showOriginal =
                  hasPromo &&
                  item.originalPrice !== null &&
                  item.originalPrice !== undefined &&
                  item.originalPrice > item.promotionalPrice
                return (
                  <li key={item.id} className="menu-item">
                    <div>
                      <h3>{item.name}</h3>
                      <p>{item.description}</p>
                      <span className="category">{CATEGORY_LABELS[item.category]}</span>
                    </div>
                    <div className="menu-item-price">
                      {showOriginal && (
                        <s className="original-price">
                          {formatPrice(item.originalPrice as number)}
                        </s>
                      )}{' '}
                      <strong className="price">
                        {formatPrice(hasPromo ? (item.promotionalPrice as number) : item.price)}
                      </strong>
                      {hasPromo && item.promotionName && (
                        <span className="promotion-name">{item.promotionName}</span>
                      )}
                    </div>
                  </li>
                )
              })}
            </ul>
          )}
        </section>
        )}
      </main>
      )}

      <footer className="footer">
        <p>Pizzaria Digital — Sprint S6 · Resgate de fidelidade, LGPD, horário e relatórios</p>
      </footer>
    </div>
  )
}

export default App
