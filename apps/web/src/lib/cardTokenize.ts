// Tokenização do cartão (Sprint S3 — US-502, D4 + D7).
//
// O front NUNCA envia número, CVV ou validade ao BFF: o BFF recebe só o
// token devolvido por `tokenizeCard`. A tokenização vive atrás desta
// abstração para que o SDK real do Mercado Pago (MercadoPago.js) possa ser
// plugado aqui sem mudar o Checkout — basta trocar a implementação do modo
// "real" por uma chamada ao `mp.createCardToken` com a public key.
//
// Modo atual: "fake" (dev) — NÃO HÁ credencial do Mercado Pago. O token é
// gerado localmente a partir dos 4 últimos dígitos digitados
// ("tok_dev_<last4>_<aleatório>") e marcado como fake; o BFF da S3 o trata
// como pagamento de demonstração. Nenhum dado do cartão é persistido
// (nem em localStorage): os campos vivem só no estado do formulário e são
// limpos após a tokenização.

export type CardTokenizeMode = 'fake' | 'real'

/** Modo de tokenização em uso. "fake" até haver public key do Mercado Pago. */
export const CARD_TOKENIZE_MODE: CardTokenizeMode = 'fake'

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
 * "real" (a implementar com a public key do Mercado Pago) esta função deve
 * chamar o SDK do Mercado Pago e nunca tocar nos dados brutos.
 */
export async function tokenizeCard(input: CardFormInput): Promise<CardToken> {
  const errors = validateCardForm(input)
  if (Object.keys(errors).length > 0) {
    throw new Error(Object.values(errors)[0])
  }
  if (CARD_TOKENIZE_MODE === 'real') {
    // Ponto de integração do MercadoPago.js — exige a public key (ainda não
    // existe). Não implementar aqui sem credencial.
    throw new Error('Tokenização real do Mercado Pago ainda não configurada (falta a public key).')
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
