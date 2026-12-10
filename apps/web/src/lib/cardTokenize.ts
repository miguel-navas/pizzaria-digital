// Tokenização do cartão (Sprint S3 — US-502, D4 + D7).
//
// O front NUNCA envia número, CVV ou validade ao BFF: o BFF recebe só o
// token devolvido pela tokenização. A tokenização vive atrás desta
// abstração para que o SDK real do Mercado Pago (MercadoPago.js) possa ser
// plugado aqui sem mudar o Checkout.
//
// Dois modos (definidos pela presença da public key em build):
// - "real": MercadoPago.js v2 (Core Methods / Secure Fields) — os dados do
//   cartão são digitados em iframes do Mercado Pago (`initMercadoPagoCardFields`)
//   e o token é criado por `mp.fields.createCardToken`. É esse caminho que
//   dá ao Mercado Pago o contexto de dispositivo/sessão do navegador. A
//   public key vem de `VITE_MERCADOPAGO_PUBLIC_KEY` (pública por design).
// - "fake" (dev, sem a variável): o token é gerado localmente a partir dos
//   4 últimos dígitos digitados ("tok_dev_<last4>_<aleatório>") e marcado
//   como fake; o BFF da S3 o trata como pagamento de demonstração.
// Nenhum dado do cartão é persistido (nem em localStorage): no modo real os
// campos vivem nos iframes do Mercado Pago; no modo fake, só no estado do
// formulário, limpos após a tokenização.

export type CardTokenizeMode = 'fake' | 'real'

/** Public key do Mercado Pago (Vite) — pública por design; ausente = modo fake. */
export const MERCADOPAGO_PUBLIC_KEY: string | undefined =
  import.meta.env.VITE_MERCADOPAGO_PUBLIC_KEY || undefined

/** Modo de tokenização em uso: "real" quando há public key, "fake" sem ela. */
export const CARD_TOKENIZE_MODE: CardTokenizeMode = MERCADOPAGO_PUBLIC_KEY
  ? 'real'
  : 'fake'

export interface CardFormInput {
  number: string
  holderName: string
  expiry: string // MM/AA
  cvv: string
  /** Vale-refeição / vale-alimentação (D7): o usuário marca a opção; o
   *  front não diferencia os dados do cartão — o token é o mesmo. */
  mealVoucher?: boolean
}

export interface CardToken {
  token: string
  last4: string
  brand: string
  mealVoucher: boolean
  /** true quando o token é de demonstração (modo fake/dev). */
  fake: boolean
}

export function detectBrand(number: string): string {
  const digits = number.replace(/\D/g, '')
  if (/^4/.test(digits)) return 'Visa'
  if (/^(5[1-5]|2[2-7])/.test(digits)) return 'Mastercard'
  if (/^3[47]/.test(digits)) return 'American Express'
  if (/^(606282|3841|637095)/.test(digits)) return 'Hipercard'
  if (/^6/.test(digits)) return 'Elo'
  return 'Cartão'
}

/** Validação de Luhn do número do cartão. */
export function isValidCardNumber(number: string): boolean {
  const digits = number.replace(/\D/g, '')
  if (digits.length < 13 || digits.length > 19) return false
  let sum = 0
  let doubleDigit = false
  for (let i = digits.length - 1; i >= 0; i--) {
    let digit = Number(digits[i])
    if (doubleDigit) {
      digit *= 2
      if (digit > 9) digit -= 9
    }
    sum += digit
    doubleDigit = !doubleDigit
  }
  return sum % 10 === 0
}

/** Valida a validade MM/AA: formato e mês futuro (ou o mês atual). */
export function isValidExpiry(expiry: string, now: Date = new Date()): boolean {
  const match = /^(\d{2})\/(\d{2})$/.exec(expiry.trim())
  if (!match) return false
  const month = Number(match[1])
  const year = 2000 + Number(match[2])
  if (month < 1 || month > 12) return false
  const endOfMonth = new Date(year, month, 0, 23, 59, 59)
  return endOfMonth >= now
}

/** CVV: 3 dígitos (4 para Amex). */
export function isValidCvv(cvv: string, brand?: string): boolean {
  const digits = cvv.replace(/\D/g, '')
  if (brand === 'American Express') return digits.length === 4
  return digits.length === 3
}

export interface CardValidationErrors {
  number?: string
  holderName?: string
  expiry?: string
  cvv?: string
}

/** Validação básica do formulário (não envia nada ao servidor). */
export function validateCardForm(input: CardFormInput, now: Date = new Date()): CardValidationErrors {
  const errors: CardValidationErrors = {}
  if (!isValidCardNumber(input.number)) {
    errors.number = 'Número do cartão inválido.'
  }
  if (input.holderName.trim().length < 2) {
    errors.holderName = 'Informe o nome impresso no cartão.'
  }
  if (!isValidExpiry(input.expiry, now)) {
    errors.expiry = 'Validade inválida ou vencida (use MM/AA).'
  }
  if (!isValidCvv(input.cvv, detectBrand(input.number))) {
    errors.cvv = 'CVV inválido.'
  }
  return errors
}

/**
 * Tokeniza o cartão. No modo "fake" gera um token local de demonstração
 * a partir dos 4 últimos dígitos — o BFF recebe SÓ este token. No modo
 * "real" esta função NÃO é usada: os dados vivem nos iframes do Mercado
 * Pago e o token sai de `initMercadoPagoCardFields(...).createToken(...)`.
 */
export async function tokenizeCard(input: CardFormInput): Promise<CardToken> {
  const errors = validateCardForm(input)
  if (Object.keys(errors).length > 0) {
    throw new Error(Object.values(errors)[0])
  }
  if (CARD_TOKENIZE_MODE === 'real') {
    // Os dados do cartão estão nos campos seguros do Mercado Pago, não
    // neste formulário — use `initMercadoPagoCardFields` + `createToken`.
    throw new Error(
      'No modo real, tokenize o cartão pelos campos seguros do Mercado Pago.',
    )
  }
  const digits = input.number.replace(/\D/g, '')
  const last4 = digits.slice(-4)
  const suffix = Math.random().toString(36).slice(2, 10)
  return {
    token: `tok_dev_${last4}_${suffix}`,
    last4,
    brand: detectBrand(input.number),
    mealVoucher: input.mealVoucher ?? false,
    fake: true,
  }
}

/** Formata o número do cartão em grupos de 4 dígitos (só exibição). */
export function formatCardNumber(value: string): string {
  return value
    .replace(/\D/g, '')
    .slice(0, 19)
    .replace(/(\d{4})(?=\d)/g, '$1 ')
}

/** Formata a validade como MM/AA enquanto o usuário digita. */
export function formatExpiry(value: string): string {
  const digits = value.replace(/\D/g, '').slice(0, 4)
  if (digits.length <= 2) return digits
  return `${digits.slice(0, 2)}/${digits.slice(2)}`
}

// ---------------------------------------------------------------------------
// Modo real — MercadoPago.js v2 (Core Methods / Secure Fields).
//
// Documentação: "Integration via Core Methods" (Mercado Pago Developers):
// carrega https://sdk.mercadopago.com/js/v2, instancia
// `new MercadoPago(publicKey, { locale: 'pt-BR' })`, monta os campos
// seguros (`cardNumber`, `expirationDate`, `securityCode`) em divs do
// checkout e cria o token com `mp.fields.createCardToken(...)`. Os dados
// do cartão nunca tocam o DOM da aplicação nem o BFF — só o token.
// ---------------------------------------------------------------------------

/** Tipos mínimos do MercadoPago.js v2 usados aqui (Core Methods). */
export interface MercadoPagoField {
  mount(containerId: string): MercadoPagoField
  unmount(): void
}

export interface MercadoPagoFields {
  create(
    type: 'cardNumber' | 'expirationDate' | 'securityCode',
    options: { placeholder?: string },
  ): MercadoPagoField
  createCardToken(options: {
    cardholderName: string
    identificationType?: string
    identificationNumber?: string
  }): Promise<{
    id: string
    last_four_digits?: string
    first_six_digits?: string
    status?: string
  }>
}

export interface MercadoPagoInstance {
  fields: MercadoPagoFields
}

export type MercadoPagoConstructor = new (
  publicKey: string,
  options?: { locale?: string },
) => MercadoPagoInstance

declare global {
  interface Window {
    MercadoPago?: MercadoPagoConstructor
  }
}

const MP_SDK_URL = 'https://sdk.mercadopago.com/js/v2'

let sdkLoadPromise: Promise<MercadoPagoConstructor> | null = null

/**
 * Carrega o SDK do Mercado Pago (uma única vez por página). Se o SDK já
 * estiver presente (ex.: testes com `window.MercadoPago` mockado), resolve
 * sem injetar o script.
 */
export function loadMercadoPagoSdk(): Promise<MercadoPagoConstructor> {
  if (typeof window !== 'undefined' && window.MercadoPago) {
    return Promise.resolve(window.MercadoPago)
  }
  if (sdkLoadPromise) return sdkLoadPromise
  sdkLoadPromise = new Promise<MercadoPagoConstructor>((resolve, reject) => {
    const script = document.createElement('script')
    script.src = MP_SDK_URL
    script.async = true
    script.onload = () => {
      const MP = window.MercadoPago
      if (MP) resolve(MP)
      else reject(new Error('O SDK do Mercado Pago não carregou corretamente.'))
    }
    script.onerror = () => {
      sdkLoadPromise = null
      reject(
        new Error(
          'Não foi possível carregar o formulário seguro do Mercado Pago. Verifique sua conexão e tente novamente.',
        ),
      )
    }
    document.head.appendChild(script)
  })
  return sdkLoadPromise
}

/** Ids dos containers (divs) onde os campos seguros são montados. */
export interface MercadoPagoFieldContainers {
  cardNumber: string
  expirationDate: string
  securityCode: string
}

/** Campos seguros montados: criam o token e desmontam os iframes. */
export interface MercadoPagoCardFields {
  createToken(input: {
    cardholderName: string
    identificationType?: string
    identificationNumber?: string
    mealVoucher?: boolean
  }): Promise<CardToken>
  unmount(): void
}

/** Mensagem amigável para erros de `createCardToken` do SDK. */
export function friendlyMercadoPagoTokenError(error: unknown): string {
  if (typeof error === 'object' && error !== null) {
    const cause = (error as { cause?: unknown }).cause
    if (Array.isArray(cause)) {
      const descriptions = cause
        .map((item) =>
          typeof item === 'object' && item !== null
            ? (item as { description?: unknown }).description
            : undefined,
        )
        .filter((d): d is string => typeof d === 'string' && d.length > 0)
      for (const description of descriptions) {
        const lower = description.toLowerCase()
        if (lower.includes('cardholder')) return 'Confira o nome impresso no cartão.'
        if (lower.includes('identification')) return 'Confira o CPF do titular do cartão.'
        if (lower.includes('security')) return 'Confira o CVV do cartão.'
        if (lower.includes('expiration')) return 'Confira a validade do cartão.'
        if (lower.includes('card_number') || lower.includes('card number')) {
          return 'Confira o número do cartão.'
        }
      }
      if (descriptions.length > 0) return descriptions[0]
    }
  }
  return 'Não foi possível validar os dados do cartão. Confira os campos e tente novamente.'
}

/**
 * Monta os campos seguros do Mercado Pago nos containers informados.
 * Exige `VITE_MERCADOPAGO_PUBLIC_KEY` em build (modo real).
 */
export async function initMercadoPagoCardFields(
  containers: MercadoPagoFieldContainers,
): Promise<MercadoPagoCardFields> {
  const publicKey = MERCADOPAGO_PUBLIC_KEY
  if (!publicKey) {
    throw new Error(
      'Tokenização real do Mercado Pago ainda não configurada (falta a public key).',
    )
  }
  const MP = await loadMercadoPagoSdk()
  const mp = new MP(publicKey, { locale: 'pt-BR' })
  // Limpa restos de uma montagem anterior no mesmo container (ex.:
  // StrictMode em dev monta o efeito duas vezes).
  for (const id of Object.values(containers)) {
    document.getElementById(id)?.replaceChildren()
  }
  const cardNumber = mp.fields
    .create('cardNumber', { placeholder: '0000 0000 0000 0000' })
    .mount(containers.cardNumber)
  const expirationDate = mp.fields
    .create('expirationDate', { placeholder: 'MM/AA' })
    .mount(containers.expirationDate)
  const securityCode = mp.fields
    .create('securityCode', { placeholder: 'CVV' })
    .mount(containers.securityCode)
  return {
    async createToken(input) {
      let raw
      try {
        raw = await mp.fields.createCardToken({
          cardholderName: input.cardholderName,
          ...(input.identificationType && input.identificationNumber
            ? {
                identificationType: input.identificationType,
                identificationNumber: input.identificationNumber,
              }
            : {}),
        })
      } catch (error) {
        throw new Error(friendlyMercadoPagoTokenError(error), { cause: error })
      }
      const last4 = raw.last_four_digits ?? ''
      const firstSix = raw.first_six_digits ?? ''
      return {
        token: raw.id,
        last4,
        brand: firstSix ? detectBrand(firstSix) : 'Cartão',
        mealVoucher: input.mealVoucher ?? false,
        fake: false,
      }
    },
    unmount() {
      for (const field of [cardNumber, expirationDate, securityCode]) {
        try {
          field.unmount()
        } catch {
          // Campo já desmontado: nada a fazer.
        }
      }
    },
  }
}
