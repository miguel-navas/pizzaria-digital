// Checkout (Sprint S3 — US-402/501/502/503/504).
//
// Fluxo em passos: (1) entrega ou retirada, (2) pagamento, (3) revisão,
// (4) confirmação / aguardando pagamento.
//
// - O preview (POST /api/checkout/preview) é chamado a cada mudança
//   relevante e é a fonte dos valores exibidos (frete, pedido mínimo,
//   ETA, bloqueios). Se `blocked` não estiver vazio, o motivo é exibido
//   e "Confirmar pedido" fica desabilitado.
// - Se o total mudar enquanto o usuário está na revisão, o novo total é
//   exibido e a confirmação é pedida de novo.
// - Pix (US-501): QR gerado a partir do copia-e-cola com a lib `qrcode`
//   (nunca um QR desenhado à mão), contagem regressiva da expiração e
//   polling do status do pedido a cada 5 s — a fonte de verdade é o BFF
//   (US-503); nenhum callback local decide o pagamento.
// - Cartão online (US-502): os dados do cartão NUNCA saem do aparelho —
//   no modo real vão só para os campos seguros do MercadoPago.js (ver
//   src/lib/cardTokenize.ts) e o BFF recebe apenas o token; sem public
//   key o modo é fake/dev (token local de demonstração). VR/VA (D7) é
//   uma opção do cartão: o usuário marca "vale-refeição/alimentação" e
//   o front não diferencia os dados.
// - Pagamento na entrega (US-504): dinheiro com "troco para quanto?"
//   (validado: troco >= total) ou cartão na maquininha (sem dados de
//   cartão no front).

import { useCallback, useEffect, useRef, useState } from 'react'
import QRCode from 'qrcode'
import { formatPrice } from '../data/menu'
import { fetchMe, listAddresses, type Address } from '../lib/auth'
import type { Cart } from '../lib/cart'
import DeliveryZones from './DeliveryZones'
import {
  blockMessage,
  createOrder,
  fetchCheckoutPreview,
  friendlyCheckoutError,
  getOrder,
  orderStatusLabel,
  paymentMethodLabel,
  type CheckoutPreview,
  type Fulfillment,
  type Order,
  type PaymentMethod,
} from '../lib/checkout'
import {
  CARD_TOKENIZE_MODE,
  formatCardNumber,
  formatExpiry,
  initMercadoPagoCardFields,
  tokenizeCard,
  validateCardForm,
  type CardFormInput,
  type CardValidationErrors,
  type MercadoPagoCardFields,
} from '../lib/cardTokenize'
import {
  couponReasonMessage,
  discountLineLabel,
  fetchLoyalty,
  validateCoupon,
} from '../lib/s5'
import { isRedeemEligibleCart } from '../lib/s6'

export const POLL_INTERVAL_MS = 5000
const PREVIEW_DEBOUNCE_MS = 400

export interface CheckoutProps {
  storeId: string | null
  storeName?: string
  cart: Cart | null
  onCartChanged: () => void
  onGoAddresses: () => void
  onViewOrders: () => void
  onBackToMenu: () => void
}

type Step = 1 | 2 | 3

const PAYMENT_OPTIONS: { id: PaymentMethod; label: string; hint: string }[] = [
  { id: 'pix', label: 'Pix', hint: 'QR Code e copia e cola, com expiração.' },
  { id: 'card', label: 'Cartão online', hint: 'Crédito, débito ou vale-refeição/alimentação (VR/VA).' },
  { id: 'cash_on_delivery', label: 'Dinheiro na entrega', hint: 'Pague ao receber, com troco.' },
  { id: 'card_on_delivery', label: 'Cartão na maquininha', hint: 'Pague ao receber, na maquininha.' },
]

function formatCountdown(totalSeconds: number): string {
  const safe = Math.max(0, totalSeconds)
  const minutes = Math.floor(safe / 60)
  const seconds = safe % 60
  return `${String(minutes).padStart(2, '0')}:${String(seconds).padStart(2, '0')}`
}

/** Tela de aguardando pagamento (Pix ou cartão online) — US-501/503. */
function AwaitingPaymentScreen({
  order,
  onOrderUpdate,
  onViewOrders,
}: {
  order: Order
  onOrderUpdate: (order: Order) => void
  onViewOrders: () => void
}) {
  const [qrDataUrl, setQrDataUrl] = useState<string | null>(null)
  const [qrError, setQrError] = useState(false)
  const [copied, setCopied] = useState(false)
  const [checking, setChecking] = useState(false)
  const [checkError, setCheckError] = useState<string | null>(null)
  const [remainingSeconds, setRemainingSeconds] = useState<number | null>(null)
  const expired = order.payment.method === 'pix' && remainingSeconds !== null && remainingSeconds <= 0

  const copyPaste = order.payment.pixCopyPaste ?? null
  const pixQrCode = order.payment.pixQrCode ?? null
  const expiresAt = order.payment.pixExpiresAt ?? null

  // QR Code gerado a partir do copia-e-cola (ou do QR do servidor, se ele
  // já vier como imagem data:). Sem código, não há QR — nada de QR falso.
  useEffect(() => {
    if (order.payment.method !== 'pix') return
    if (pixQrCode && pixQrCode.startsWith('data:image')) {
      setQrDataUrl(pixQrCode)
      return
    }
    if (!copyPaste) {
      setQrError(true)
      return
    }
    let cancelled = false
    QRCode.toDataURL(copyPaste, { margin: 1, width: 256 })
      .then((url) => {
        if (!cancelled) setQrDataUrl(url)
      })
      .catch(() => {
        if (!cancelled) setQrError(true)
      })
    return () => {
      cancelled = true
    }
  }, [order.payment.method, copyPaste, pixQrCode])

  // Contagem regressiva da expiração do Pix.
  useEffect(() => {
    if (!expiresAt) {
      setRemainingSeconds(null)
      return
    }
    const update = () => {
      setRemainingSeconds(
        Math.max(0, Math.floor((new Date(expiresAt).getTime() - Date.now()) / 1000)),
      )
    }
    update()
    const timer = window.setInterval(update, 1000)
    return () => window.clearInterval(timer)
  }, [expiresAt])

  const checkStatus = useCallback(async () => {
    setChecking(true)
    setCheckError(null)
    try {
      const updated = await getOrder(order.orderId)
      onOrderUpdate(updated)
    } catch (err) {
      setCheckError(friendlyCheckoutError(err))
    } finally {
      setChecking(false)
    }
  }, [order.orderId, onOrderUpdate])

  // Polling do status no BFF (US-503): só o BFF diz se foi pago.
  useEffect(() => {
    if (order.status !== 'awaiting_payment' || expired) return
    const timer = window.setInterval(() => {
      void checkStatus()
    }, POLL_INTERVAL_MS)
    return () => window.clearInterval(timer)
  }, [order.status, expired, checkStatus])

  const handleCopy = async () => {
    if (!copyPaste) return
    try {
      await navigator.clipboard.writeText(copyPaste)
      setCopied(true)
    } catch {
      setCheckError('Não foi possível copiar automaticamente — selecione o código e copie manualmente.')
    }
  }

  return (
    <section className="checkout-waiting" aria-label="Aguardando pagamento">
      <h2>Aguardando pagamento</h2>
      <p data-testid="waiting-order-number">
        Pedido #{String(order.number)} · {formatPrice(order.total)}
      </p>
      <p role="status">
        Estamos aguardando a confirmação do pagamento. Esta tela atualiza
        automaticamente — não é preciso fazer mais nada.
      </p>

      {order.payment.method === 'pix' && (
        <>
          {qrDataUrl && !qrError && (
            <img src={qrDataUrl} alt="QR Code do Pix" width={256} height={256} />
          )}
          {qrError && (
            <p className="error-message" role="alert">
              Não foi possível gerar o QR Code — use o código copia e cola abaixo.
            </p>
          )}
          {copyPaste && (
            <div>
              <label htmlFor="pix-copy-paste">Pix copia e cola</label>
              <textarea
                id="pix-copy-paste"
                readOnly
                value={copyPaste}
                rows={3}
                data-testid="pix-copy-paste"
              />
              <button type="button" className="secondary-button" onClick={() => void handleCopy()}>
                {copied ? 'Código copiado!' : 'Copiar código'}
              </button>
            </div>
          )}
          {!copyPaste && !qrDataUrl && (
            <p className="error-message" role="alert">
              O código Pix não veio na resposta do servidor. Verifique o status
              do pedido em "Meus pedidos".
            </p>
          )}
          {remainingSeconds !== null && (
            <p data-testid="pix-countdown" role="timer">
              {expired
                ? 'O código Pix expirou.'
                : `O código expira em ${formatCountdown(remainingSeconds)}`}
            </p>
          )}
          {expired && (
            <p className="error-message" role="alert">
              O prazo do Pix acabou e o pagamento não foi confirmado. Se você já
              pagou, toque em "Já paguei? Verificar status" — se o pagamento for
              confirmado pelo Mercado Pago, o pedido avança. Caso contrário,
              faça um novo pedido.
            </p>
          )}
        </>
      )}

      {order.payment.method === 'card' && (
        <p>
          Pagamento com cartão em processamento
          {CARD_TOKENIZE_MODE === 'fake'
            ? ' (demonstração: o token é de teste e nenhum pagamento real é feito)'
            : ''}
          . Assim que o Mercado Pago confirmar, o pedido avança automaticamente.
        </p>
      )}

      {checkError && (
        <p className="error-message" role="alert">
          {checkError}
        </p>
      )}
      <div className="cart-actions">
        <button
          type="button"
          className="secondary-button"
          onClick={() => void checkStatus()}
          disabled={checking || order.status !== 'awaiting_payment'}
        >
          {checking ? 'Verificando…' : 'Já paguei? Verificar status'}
        </button>
        <button type="button" className="link-button" onClick={onViewOrders}>
          Ver meus pedidos
        </button>
      </div>
    </section>
  )
}

/** Tela de pedido confirmado (pagamento na entrega/retirada ou pago). */
function ConfirmedOrderScreen({
  order,
  onViewOrders,
  onBackToMenu,
}: {
  order: Order
  onViewOrders: () => void
  onBackToMenu: () => void
}) {
  const changeFor = order.payment.changeFor
  const change = changeFor !== undefined && changeFor !== null ? changeFor - order.total : null
  return (
    <section className="checkout-confirmed" aria-label="Pedido confirmado">
      <h2>Pedido confirmado!</h2>
      <p data-testid="confirmed-order-number">
        Pedido #{String(order.number)} · {orderStatusLabel(order.status)}
      </p>
      <p>
        {order.fulfillment === 'delivery' ? 'Entrega' : 'Retirada no balcão'}
        {order.etaLabel
          ? ` · ${order.etaLabel}`
          : order.etaMinutes !== null
            ? ` · previsão de ${order.etaMinutes} min`
            : ''}
      </p>
      <p>
        Pagamento: {paymentMethodLabel(order.payment.method)}
        {order.payment.method === 'cash_on_delivery' && changeFor !== undefined && changeFor !== null
          ? ` · troco para ${formatPrice(changeFor)}${change !== null ? ` (troco de ${formatPrice(change)})` : ''}`
          : ''}
      </p>
      <p>
        <strong>Total: {formatPrice(order.total)}</strong>
      </p>
      <div className="cart-actions">
        <button type="button" className="secondary-button" onClick={onViewOrders}>
          Ver meus pedidos
        </button>
        <button type="button" className="link-button" onClick={onBackToMenu}>
          Voltar ao cardápio
        </button>
      </div>
    </section>
  )
}

const EMPTY_CARD: CardFormInput = {
  number: '',
  holderName: '',
  expiry: '',
  cvv: '',
  mealVoucher: false,
}

export default function Checkout({
  storeId,
  storeName,
  cart,
  onCartChanged,
  onGoAddresses,
  onViewOrders,
  onBackToMenu,
}: CheckoutProps) {
  const [step, setStep] = useState<Step>(1)
  const [fulfillment, setFulfillment] = useState<Fulfillment>('delivery')
  const [addresses, setAddresses] = useState<Address[]>([])
  const [addressesLoading, setAddressesLoading] = useState(true)
  const [addressesError, setAddressesError] = useState<string | null>(null)
  const [addressId, setAddressId] = useState<string | undefined>(undefined)
  const [paymentMethod, setPaymentMethod] = useState<PaymentMethod>('pix')
  const [changeFor, setChangeFor] = useState('')
  const [card, setCard] = useState<CardFormInput>(EMPTY_CARD)
  const [cardErrors, setCardErrors] = useState<CardValidationErrors>({})
  // Modo real — MercadoPago.js (US-502): campos seguros do cartão. O
  // handle vive num ref (o efeito de montagem/desmontagem o gerencia);
  // `mpFieldsReady`/`mpFieldsError` alimentam a UI e a confirmação.
  const mpFieldsRef = useRef<MercadoPagoCardFields | null>(null)
  const [mpFieldsReady, setMpFieldsReady] = useState(false)
  const [mpFieldsError, setMpFieldsError] = useState<string | null>(null)
  // CPF do perfil (US-102) para a identificação do titular no token.
  const [payerCpf, setPayerCpf] = useState<string | null>(null)

  const [preview, setPreview] = useState<CheckoutPreview | null>(null)
  const [previewLoading, setPreviewLoading] = useState(false)
  const [previewError, setPreviewError] = useState<string | null>(null)
  // Total que o usuário já viu e confirmou na revisão; se o preview mudar
  // o total depois disso, a confirmação é pedida de novo.
  const [acknowledgedTotal, setAcknowledgedTotal] = useState<number | null>(null)
  const [priceChanged, setPriceChanged] = useState(false)

  const [submitting, setSubmitting] = useState(false)
  const [submitError, setSubmitError] = useState<string | null>(null)
  const [order, setOrder] = useState<Order | null>(null)

  // S5 — US-802: cupom de desconto (validado no BFF, enviado no preview/create).
  const [couponInput, setCouponInput] = useState('')
  const [appliedCoupon, setAppliedCoupon] = useState<string | null>(null)
  const [couponError, setCouponError] = useState<string | null>(null)
  const [couponBusy, setCouponBusy] = useState(false)

  // S6 — US-903: resgate de fidelidade (10 selos = 1 pizza grátis).
  // O toggle só aparece com ≥ 10 selos E carrinho elegível (1 pizza G,
  // 1 sabor, borda de requeijão) — quem decide é o BFF no preview.
  const [loyaltyStamps, setLoyaltyStamps] = useState<number | null>(null)
  const [redeemLoyalty, setRedeemLoyalty] = useState(false)
  const redeemEligible =
    loyaltyStamps !== null && loyaltyStamps >= 10 && isRedeemEligibleCart(cart)

  const previewRequestRef = useRef(0)
  const lastPreviewTotalRef = useRef<number | null>(null)
  const acknowledgedTotalRef = useRef<number | null>(null)

  const cartEmpty = !cart || cart.items.length === 0

  // Endereços do usuário; o padrão já vem pré-selecionado.
  useEffect(() => {
    let cancelled = false
    setAddressesLoading(true)
    listAddresses()
      .then((list) => {
        if (cancelled) return
        setAddresses(list)
        const preferred = list.find((a) => a.isDefault) ?? list[0]
        if (preferred) setAddressId(preferred.id)
      })
      .catch((err: unknown) => {
        if (!cancelled) setAddressesError(friendlyCheckoutError(err))
      })
      .finally(() => {
        if (!cancelled) setAddressesLoading(false)
      })
    return () => {
      cancelled = true
    }
  }, [])

  // S6 — US-903: selos da conta para decidir se o toggle de resgate
  // aparece. Sem fidelidade disponível, o checkout segue sem resgate.
  useEffect(() => {
    let cancelled = false
    fetchLoyalty()
      .then((progress) => {
        if (!cancelled) setLoyaltyStamps(progress.stamps)
      })
      .catch(() => {
        if (!cancelled) setLoyaltyStamps(null)
      })
    return () => {
      cancelled = true
    }
  }, [])

  // Se o carrinho deixar de ser elegível, o resgate desliga sozinho.
  useEffect(() => {
    if (!redeemEligible) setRedeemLoyalty(false)
  }, [redeemEligible])

  // Modo real — MercadoPago.js (US-502): monta os campos seguros quando o
  // pagamento é cartão. Os campos ficam montados enquanto o método for
  // cartão (o fieldset fica oculto na revisão, passo 3) para o token ser
  // criado na confirmação; desmonta ao trocar de método. O CPF do perfil
  // vai como identificação do titular no token (sem ele, só o nome).
  useEffect(() => {
    if (CARD_TOKENIZE_MODE !== 'real' || paymentMethod !== 'card') return
    let cancelled = false
    setMpFieldsReady(false)
    setMpFieldsError(null)
    fetchMe()
      .then((user) => {
        if (!cancelled && user.cpf) setPayerCpf(user.cpf)
      })
      .catch(() => {
        // Sem CPF o token é criado só com o nome do titular.
      })
    initMercadoPagoCardFields({
      cardNumber: 'mp-card-number',
      expirationDate: 'mp-card-expiry',
      securityCode: 'mp-card-cvv',
    })
      .then((fields) => {
        if (cancelled) {
          fields.unmount()
          return
        }
        mpFieldsRef.current = fields
        setMpFieldsReady(true)
      })
      .catch((err: unknown) => {
        if (!cancelled) {
          setMpFieldsError(
            err instanceof Error
              ? err.message
              : 'Não foi possível carregar o formulário seguro do Mercado Pago.',
          )
        }
      })
    return () => {
      cancelled = true
      mpFieldsRef.current?.unmount()
      mpFieldsRef.current = null
      setMpFieldsReady(false)
    }
  }, [paymentMethod])

  const changeForValue = (() => {
    const parsed = Number(changeFor.replace(',', '.'))
    return Number.isFinite(parsed) && parsed > 0 ? parsed : undefined
  })()
  const changeForInvalid =
    paymentMethod === 'cash_on_delivery' &&
    changeFor.trim() !== '' &&
    (changeForValue === undefined ||
      (preview !== null && changeForValue < preview.total))

  const previewInput = {
    fulfillment,
    addressId,
    paymentMethod,
    changeFor: changeForValue,
    // S5 — US-802: o cupom aplicado vai no preview (e no create).
    couponCode: appliedCoupon ?? undefined,
    // S6 — US-903: o resgate de fidelidade vai no preview (e no create).
    redeemLoyalty: redeemLoyalty ? true : undefined,
  }

  const refreshPreview = useCallback(() => {
    if (cartEmpty) return
    const requestId = ++previewRequestRef.current
    setPreviewLoading(true)
    setPreviewError(null)
    fetchCheckoutPreview(previewInput)
      .then((result) => {
        if (previewRequestRef.current !== requestId) return
        // O total mudou depois de o usuário já ter visto um total na
        // revisão: avisa e pede confirmação de novo.
        if (
          lastPreviewTotalRef.current !== null &&
          acknowledgedTotalRef.current !== null &&
          result.total !== acknowledgedTotalRef.current
        ) {
          setPriceChanged(true)
        }
        lastPreviewTotalRef.current = result.total
        setPreview(result)
        if (acknowledgedTotalRef.current === null) {
          acknowledgedTotalRef.current = result.total
          setAcknowledgedTotal(result.total)
        }
      })
      .catch((err: unknown) => {
        if (previewRequestRef.current !== requestId) return
        setPreviewError(friendlyCheckoutError(err))
      })
      .finally(() => {
        if (previewRequestRef.current !== requestId) return
        setPreviewLoading(false)
      })
  }, [
    cartEmpty,
    fulfillment,
    addressId,
    paymentMethod,
    changeForValue,
    appliedCoupon,
    redeemLoyalty,
  ])

  // Preview a cada mudança relevante (com debounce p/ o campo de troco).
  useEffect(() => {
    if (cartEmpty) return
    const timer = window.setTimeout(() => refreshPreview(), PREVIEW_DEBOUNCE_MS)
    return () => window.clearTimeout(timer)
  }, [cartEmpty, refreshPreview])

  // Ao entrar na revisão, o total exibido passa a ser o total confirmado.
  useEffect(() => {
    if (step === 3 && preview !== null && acknowledgedTotal === null) {
      setAcknowledgedTotal(preview.total)
    }
  }, [step, preview, acknowledgedTotal])

  const handleAcknowledgeNewTotal = () => {
    if (preview) {
      acknowledgedTotalRef.current = preview.total
      setAcknowledgedTotal(preview.total)
    }
    setPriceChanged(false)
  }

  // S5 — US-802: valida o cupom no BFF; válido, entra no preview (que é
  // refeito com o couponCode) e no create. Inválido, mostra o motivo.
  const handleApplyCoupon = async () => {
    const code = couponInput.trim()
    if (!code) {
      setCouponError('Informe o código do cupom.')
      return
    }
    setCouponBusy(true)
    setCouponError(null)
    try {
      const result = await validateCoupon(code)
      if (result.valid) {
        setAppliedCoupon(result.code)
        setCouponInput(result.code)
      } else {
        setAppliedCoupon(null)
        setCouponError(couponReasonMessage(result.reason))
      }
    } catch (err) {
      setCouponError(friendlyCheckoutError(err))
    } finally {
      setCouponBusy(false)
    }
  }

  const handleRemoveCoupon = () => {
    setAppliedCoupon(null)
    setCouponInput('')
    setCouponError(null)
  }

  const handleConfirm = async () => {
    if (!preview || preview.blocked.length > 0 || !preview.canCheckout) return
    if (priceChanged) return
    if (paymentMethod === 'cash_on_delivery') {
      if (changeForValue === undefined) {
        setSubmitError('Informe o valor do troco (quanto você vai pagar em dinheiro).')
        return
      }
      if (changeForValue < preview.total) {
        setSubmitError(
          `O troco precisa ser de pelo menos ${formatPrice(preview.total)} (o total do pedido).`,
        )
        return
      }
    }
    setSubmitError(null)
    setSubmitting(true)
    try {
      let cardToken: string | undefined
      if (paymentMethod === 'card') {
        if (CARD_TOKENIZE_MODE === 'real') {
          // Os dados vivem nos iframes do Mercado Pago: só o nome do
          // titular é validado aqui; o token sai dos campos seguros.
          if (card.holderName.trim().length < 2) {
            setCardErrors({ holderName: 'Informe o nome impresso no cartão.' })
            setStep(2)
            setSubmitting(false)
            return
          }
          const fields = mpFieldsRef.current
          if (!fields || !mpFieldsReady) {
            setSubmitError(
              mpFieldsError ??
                'O formulário seguro do Mercado Pago ainda está carregando. Aguarde um instante e tente novamente.',
            )
            setSubmitting(false)
            return
          }
          try {
            // Só o token vai ao BFF — número/CVV/validade nunca saem daqui.
            const token = await fields.createToken({
              cardholderName: card.holderName.trim(),
              identificationType: payerCpf ? 'CPF' : undefined,
              identificationNumber: payerCpf ?? undefined,
              mealVoucher: card.mealVoucher ?? false,
            })
            cardToken = token.token
          } catch (err) {
            // Erro de validação do token: volta ao passo do cartão para
            // corrigir os campos (o token é descartado; um novo é criado
            // na próxima tentativa).
            setSubmitError(
              err instanceof Error
                ? err.message
                : 'Não foi possível validar os dados do cartão.',
            )
            setStep(2)
            setSubmitting(false)
            return
          }
        } else {
          const errors = validateCardForm(card)
          setCardErrors(errors)
          if (Object.keys(errors).length > 0) {
            setStep(2)
            setSubmitting(false)
            return
          }
          // Só o token vai ao BFF — número/CVV/validade nunca saem daqui.
          const token = await tokenizeCard(card)
          cardToken = token.token
          setCard(EMPTY_CARD)
        }
      }
      const created = await createOrder({
        fulfillment,
        addressId,
        paymentMethod,
        changeFor: changeForValue,
        cardToken,
        couponCode: appliedCoupon ?? undefined,
        redeemLoyalty: redeemLoyalty ? true : undefined,
      })
      setOrder(created)
      onCartChanged()
    } catch (err) {
      setSubmitError(friendlyCheckoutError(err))
    } finally {
      setSubmitting(false)
    }
  }

  if (order) {
    if (order.status === 'awaiting_payment') {
      return (
        <AwaitingPaymentScreen
          order={order}
          onOrderUpdate={setOrder}
          onViewOrders={onViewOrders}
        />
      )
    }
    return (
      <ConfirmedOrderScreen
        order={order}
        onViewOrders={onViewOrders}
        onBackToMenu={onBackToMenu}
      />
    )
  }

  if (storeId === null) {
    return (
      <section className="checkout" aria-label="Checkout">
        <h2>Finalizar pedido</h2>
        <p role="status">Escolha uma loja para finalizar o pedido.</p>
      </section>
    )
  }

  if (cartEmpty) {
    return (
      <section className="checkout" aria-label="Checkout">
        <h2>Finalizar pedido</h2>
        <p role="status">Seu carrinho está vazio.</p>
        <button type="button" className="link-button" onClick={onBackToMenu}>
          Voltar ao cardápio
        </button>
      </section>
    )
  }

  const blocked = preview?.blocked ?? []
  const canConfirm =
    preview !== null &&
    preview.canCheckout &&
    blocked.length === 0 &&
    !priceChanged &&
    !previewLoading &&
    !changeForInvalid

  return (
    <section className="checkout" aria-label="Checkout">
      <h2>Finalizar pedido</h2>
      {storeName && <p>Loja: {storeName}</p>}
      <ol className="checkout-steps" aria-label="Passos do checkout">
        <li aria-current={step === 1 ? 'step' : undefined} className={step === 1 ? 'active' : ''}>
          1. Entrega
        </li>
        <li aria-current={step === 2 ? 'step' : undefined} className={step === 2 ? 'active' : ''}>
          2. Pagamento
        </li>
        <li aria-current={step === 3 ? 'step' : undefined} className={step === 3 ? 'active' : ''}>
          3. Revisão
        </li>
      </ol>

      {step === 1 && (
        <div>
          <fieldset>
            <legend>Como você quer receber?</legend>
            <label>
              <input
                type="radio"
                name="fulfillment"
                value="delivery"
                checked={fulfillment === 'delivery'}
                onChange={() => setFulfillment('delivery')}
              />
              Entrega em casa
            </label>
            <label>
              <input
                type="radio"
                name="fulfillment"
                value="pickup"
                checked={fulfillment === 'pickup'}
                onChange={() => setFulfillment('pickup')}
              />
              Retirada no balcão
            </label>
          </fieldset>

          {fulfillment === 'delivery' && (
            <div>
              {addressesLoading && <p role="status">Carregando endereços…</p>}
              {addressesError && (
                <p className="error-message" role="alert">
                  {addressesError}
                </p>
              )}
              {!addressesLoading && addresses.length === 0 && (
                <p role="status">
                  Você ainda não tem endereço cadastrado. Cadastre um endereço em{' '}
                  <button type="button" className="link-button" onClick={onGoAddresses}>
                    Minha conta
                  </button>{' '}
                  para receber em casa — ou escolha a retirada no balcão.
                </p>
              )}
              {addresses.length > 0 && (
                <fieldset>
                  <legend>Endereço de entrega</legend>
                  {addresses.map((address) => (
                    <label key={address.id}>
                      <input
                        type="radio"
                        name="address"
                        value={address.id}
                        checked={addressId === address.id}
                        onChange={() => setAddressId(address.id)}
                      />
                      {address.label} — {address.street}, {address.number}
                      {address.complement ? `, ${address.complement}` : ''} ·{' '}
                      {address.neighborhood}, {address.city} - {address.state}
                      {address.isDefault ? ' (padrão)' : ''}
                    </label>
                  ))}
                </fieldset>
              )}
            </div>
          )}
          {fulfillment === 'delivery' && storeId && (
            <DeliveryZones storeId={storeId} />
          )}
          {fulfillment === 'pickup' && (
            <p>Você retira o pedido no balcão da loja — sem taxa de entrega.</p>
          )}
          <div className="cart-actions">
            <button
              type="button"
              className="secondary-button"
              onClick={() => setStep(2)}
              disabled={
                fulfillment === 'delivery' && !addressesLoading && addresses.length > 0 && !addressId
              }
            >
              Continuar para o pagamento
            </button>
          </div>
        </div>
      )}

      {step === 2 && (
        <div>
          <fieldset>
            <legend>Como você quer pagar?</legend>
            {PAYMENT_OPTIONS.map((option) => (
              <label key={option.id}>
                <input
                  type="radio"
                  name="paymentMethod"
                  value={option.id}
                  checked={paymentMethod === option.id}
                  onChange={() => setPaymentMethod(option.id)}
                />
                {option.label} — {option.hint}
              </label>
            ))}
          </fieldset>

          {paymentMethod === 'cash_on_delivery' && (
            <div>
              <label htmlFor="change-for">Troco para quanto? (R$)</label>
              <input
                id="change-for"
                inputMode="decimal"
                value={changeFor}
                onChange={(event) => setChangeFor(event.target.value)}
                placeholder="Ex.: 100,00"
              />
              {changeForInvalid && (
                <p className="error-message" role="alert">
                  O troco precisa ser de pelo menos{' '}
                  {preview ? formatPrice(preview.total) : 'o total do pedido'}.
                </p>
              )}
              {preview && changeForValue !== undefined && changeForValue >= preview.total && (
                <p className="success-message" role="status">
                  Troco: {formatPrice(changeForValue - preview.total)}
                </p>
              )}
            </div>
          )}

          {paymentMethod === 'card_on_delivery' && (
            <p>Você paga na maquininha ao receber o pedido — sem digitar dados do cartão aqui.</p>
          )}

          <div className="cart-actions">
            <button type="button" className="link-button" onClick={() => setStep(1)}>
              Voltar
            </button>
            <button type="button" className="secondary-button" onClick={() => setStep(3)}>
              Continuar para a revisão
            </button>
          </div>
        </div>
      )}

      {/* Cartão (US-502): o fieldset fica montado enquanto o método for
          cartão — inclusive oculto na revisão (passo 3) — para os campos
          seguros do Mercado Pago não serem destruídos antes da confirmação
          (o token só é criado em "Confirmar pedido"). */}
      {paymentMethod === 'card' && (
        <div hidden={step !== 2}>
          <fieldset>
            <legend>Dados do cartão</legend>
            {CARD_TOKENIZE_MODE === 'real' ? (
              <>
                <p className="price-note">
                  Os dados do cartão são digitados nos campos seguros do
                  Mercado Pago — o número, a validade e o CVV nunca passam
                  pelo nosso servidor.
                </p>
                {mpFieldsError && (
                  <p className="error-message" role="alert">
                    {mpFieldsError}
                  </p>
                )}
                {!mpFieldsReady && !mpFieldsError && (
                  <p role="status">Carregando formulário seguro do Mercado Pago…</p>
                )}
                <label htmlFor="mp-card-number">Número do cartão</label>
                <div id="mp-card-number" className="mp-field" />
                <label htmlFor="mp-card-expiry">Validade (MM/AA)</label>
                <div id="mp-card-expiry" className="mp-field" />
                <label htmlFor="mp-card-cvv">CVV</label>
                <div id="mp-card-cvv" className="mp-field" />
              </>
            ) : (
              <>
                <p className="price-note">
                  Os dados do cartão ficam só neste aparelho e são enviados apenas
                  para gerar o token de pagamento — nunca chegam ao nosso servidor.
                  {' (Demonstração: sem credencial do Mercado Pago, o token é gerado localmente e nenhum pagamento real é feito.)'}
                </p>
                <label htmlFor="card-number">Número do cartão</label>
                <input
                  id="card-number"
                  inputMode="numeric"
                  autoComplete="cc-number"
                  value={card.number}
                  onChange={(event) =>
                    setCard((current) => ({
                      ...current,
                      number: formatCardNumber(event.target.value),
                    }))
                  }
                  placeholder="0000 0000 0000 0000"
                />
                {cardErrors.number && (
                  <p className="error-message" role="alert">
                    {cardErrors.number}
                  </p>
                )}
                <label htmlFor="card-expiry">Validade (MM/AA)</label>
                <input
                  id="card-expiry"
                  inputMode="numeric"
                  autoComplete="cc-exp"
                  value={card.expiry}
                  onChange={(event) =>
                    setCard((current) => ({
                      ...current,
                      expiry: formatExpiry(event.target.value),
                    }))
                  }
                  placeholder="MM/AA"
                />
                {cardErrors.expiry && (
                  <p className="error-message" role="alert">
                    {cardErrors.expiry}
                  </p>
                )}
                <label htmlFor="card-cvv">CVV</label>
                <input
                  id="card-cvv"
                  inputMode="numeric"
                  autoComplete="cc-csc"
                  value={card.cvv}
                  onChange={(event) =>
                    setCard((current) => ({
                      ...current,
                      cvv: event.target.value.replace(/\D/g, '').slice(0, 4),
                    }))
                  }
                  placeholder="123"
                />
                {cardErrors.cvv && (
                  <p className="error-message" role="alert">
                    {cardErrors.cvv}
                  </p>
                )}
              </>
            )}
            <label htmlFor="card-holder">Nome impresso no cartão</label>
            <input
              id="card-holder"
              autoComplete="cc-name"
              value={card.holderName}
              onChange={(event) =>
                setCard((current) => ({ ...current, holderName: event.target.value }))
              }
            />
            {cardErrors.holderName && (
              <p className="error-message" role="alert">
                {cardErrors.holderName}
              </p>
            )}
            <label>
              <input
                type="checkbox"
                checked={card.mealVoucher ?? false}
                onChange={(event) =>
                  setCard((current) => ({ ...current, mealVoucher: event.target.checked }))
                }
              />
              Vale-refeição / vale-alimentação (VR/VA)
            </label>
          </fieldset>
        </div>
      )}

      {step === 3 && (
        <div>
          <h3>Revisão do pedido</h3>
          {/* S5 — US-802: cupom de desconto. */}
          <fieldset>
            <legend>Cupom de desconto</legend>
            {appliedCoupon ? (
              <p className="success-message" role="status">
                Cupom {appliedCoupon} aplicado.
                {' '}
                <button
                  type="button"
                  className="link-button"
                  onClick={handleRemoveCoupon}
                >
                  Remover cupom
                </button>
              </p>
            ) : (
              <>
                <label htmlFor="coupon-code">Cupom</label>
                <input
                  id="coupon-code"
                  value={couponInput}
                  onChange={(event) => setCouponInput(event.target.value)}
                  placeholder="Ex.: PIZZA10"
                  autoCapitalize="characters"
                />
                <button
                  type="button"
                  className="secondary-button"
                  onClick={() => void handleApplyCoupon()}
                  disabled={couponBusy}
                >
                  {couponBusy ? 'Aplicando…' : 'Aplicar'}
                </button>
                {couponError && (
                  <p className="error-message" role="alert">
                    {couponError}
                  </p>
                )}
              </>
            )}
          </fieldset>
          {/* S6 — US-903: resgate de fidelidade (10 selos = 1 pizza grátis).
              O toggle só aparece com ≥ 10 selos e carrinho elegível. */}
          {redeemEligible && (
            <fieldset>
              <legend>Fidelidade</legend>
              <label>
                <input
                  type="checkbox"
                  checked={redeemLoyalty}
                  onChange={(event) => setRedeemLoyalty(event.target.checked)}
                />
                Usar meus 10 selos — pizza grátis
              </label>
              <p className="price-note">
                Você tem {loyaltyStamps} selos. O resgate vale para esta pizza
                grande (G), de 1 sabor, com borda de requeijão — o frete
                continua sendo cobrado.
              </p>
              {redeemLoyalty && appliedCoupon && (
                <p className="error-message" role="alert">
                  O cupom {appliedCoupon} não pode ser combinado com o resgate
                  da pizza grátis. Remova o cupom para usar seus selos — o
                  servidor rejeita os dois juntos.
                </p>
              )}
            </fieldset>
          )}
          {previewLoading && <p role="status">Atualizando valores…</p>}
          {previewError && (
            <p className="error-message" role="alert">
              {previewError}
            </p>
          )}
          {preview && (
            <>
              <ul className="cart-list">
                {preview.items.map((item, index) => (
                  <li key={item.cartItemId ?? index} className="cart-item">
                    <div>
                      <h3>
                        {item.description ?? `Item ${index + 1}`}
                        {item.quantity ? ` × ${item.quantity}` : ''}
                      </h3>
                      {item.total !== undefined && <p>{formatPrice(item.total)}</p>}
                    </div>
                  </li>
                ))}
              </ul>
              <div className="cart-totals">
                <p data-testid="preview-subtotal">Subtotal: {formatPrice(preview.subtotal)}</p>
                <p data-testid="preview-delivery-fee">
                  Entrega: {preview.deliveryFee === 0 ? 'Grátis' : formatPrice(preview.deliveryFee)}
                </p>
                {/* S5 — US-801/802: linhas de desconto (promoção e cupom).
                    S6 — US-903: a linha de fidelidade vem de
                    `loyaltyDiscount` (ou de `discounts[]` com kind loyalty). */}
                {preview.discounts && preview.discounts.length > 0 ? (
                  preview.discounts.map((discount, index) => (
                    <p key={`${discount.kind}-${discount.code ?? discount.name}-${index}`} data-testid="preview-discount">
                      {discount.kind === 'loyalty'
                        ? 'Pizza grátis (fidelidade)'
                        : discountLineLabel(discount)}
                      : −{formatPrice(discount.amount)}
                    </p>
                  ))
                ) : (preview.discountTotal ?? 0) > 0 &&
                  (preview.loyaltyDiscount ?? 0) === 0 ? (
                  <p data-testid="preview-discount">
                    Descontos: −{formatPrice(preview.discountTotal ?? 0)}
                  </p>
                ) : null}
                {(preview.loyaltyDiscount ?? 0) > 0 &&
                  !(preview.discounts ?? []).some((d) => d.kind === 'loyalty') && (
                    <p data-testid="preview-loyalty-discount">
                      Pizza grátis (fidelidade): −{formatPrice(preview.loyaltyDiscount as number)}
                    </p>
                  )}
                <p data-testid="preview-total">
                  <strong>Total: {formatPrice(preview.total)}</strong>
                </p>
                <p data-testid="preview-min-order">
                  Pedido mínimo: {formatPrice(preview.minOrder)}
                  {preview.minOrderMet ? ' (atingido)' : ' (não atingido)'}
                </p>
                {preview.etaLabel ? (
                  <p data-testid="preview-eta">Previsão: {preview.etaLabel}</p>
                ) : preview.etaMinutes !== null ? (
                  <p data-testid="preview-eta">Previsão: {preview.etaMinutes} min</p>
                ) : null}
                <p>
                  Entrega: {fulfillment === 'delivery' ? 'Em casa' : 'Retirada no balcão'} ·
                  Pagamento: {paymentMethodLabel(paymentMethod)}
                  {paymentMethod === 'card' && card.mealVoucher ? ' (VR/VA)' : ''}
                  {paymentMethod === 'cash_on_delivery' && changeForValue !== undefined
                    ? ` · troco para ${formatPrice(changeForValue)}`
                    : ''}
                </p>
              </div>
              {priceChanged && (
                <p className="error-message" role="alert">
                  O total do pedido mudou para {formatPrice(preview.total)}. Confira os
                  valores acima antes de confirmar.
                  <br />
                  <button
                    type="button"
                    className="secondary-button"
                    onClick={handleAcknowledgeNewTotal}
                  >
                    Confirmar o novo total de {formatPrice(preview.total)}
                  </button>
                </p>
              )}
              {blocked.length > 0 && (
                <div role="alert">
                  {blocked.map((block) => (
                    <p key={block.code} className="error-message">
                      {blockMessage(block)}
                    </p>
                  ))}
                  <button
                    type="button"
                    className="secondary-button"
                    onClick={() => refreshPreview()}
                    disabled={previewLoading}
                  >
                    Atualizar valores
                  </button>
                </div>
              )}
            </>
          )}
          {submitError && (
            <p className="error-message" role="alert">
              {submitError}
            </p>
          )}
          <div className="cart-actions">
            <button
              type="button"
              className="link-button"
              onClick={() => refreshPreview()}
              disabled={previewLoading}
            >
              Atualizar valores
            </button>
            <button type="button" className="link-button" onClick={() => setStep(2)}>
              Voltar
            </button>
            <button
              type="button"
              className="secondary-button"
              onClick={() => void handleConfirm()}
              disabled={!canConfirm || submitting}
            >
              {submitting ? 'Confirmando…' : 'Confirmar pedido'}
            </button>
          </div>
        </div>
      )}
    </section>
  )
}
