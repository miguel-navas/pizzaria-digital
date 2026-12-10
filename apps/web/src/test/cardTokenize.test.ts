import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  CARD_TOKENIZE_MODE,
  detectBrand,
  formatCardNumber,
  formatExpiry,
  isValidCardNumber,
  isValidCvv,
  isValidExpiry,
  tokenizeCard,
  validateCardForm,
} from '../lib/cardTokenize'

// 4242 4242 4242 4242 passa no Luhn; 4242 4242 4242 4241 não.
const VALID_CARD = {
  number: '4242 4242 4242 4242',
  holderName: 'Miguel Teste',
  expiry: '12/30',
  cvv: '123',
}

describe('tokenização do cartão (S3 — US-502)', () => {
  it('modo atual é fake/dev (sem credencial do Mercado Pago)', () => {
    expect(CARD_TOKENIZE_MODE).toBe('fake')
  })

  it('valida número por Luhn e detecta a bandeira', () => {
    expect(isValidCardNumber('4242424242424242')).toBe(true)
    expect(isValidCardNumber('4242424242424241')).toBe(false)
    expect(isValidCardNumber('123')).toBe(false)
    expect(detectBrand('4242424242424242')).toBe('Visa')
    expect(detectBrand('5555555555554444')).toBe('Mastercard')
    expect(detectBrand('378282246310005')).toBe('American Express')
  })

  it('valida validade MM/AA (mês vencido reprova)', () => {
    const now = new Date(2026, 11, 5) // 05 dez 2026
    expect(isValidExpiry('12/26', now)).toBe(true)
    expect(isValidExpiry('11/26', now)).toBe(false)
    expect(isValidExpiry('13/30', now)).toBe(false)
    expect(isValidExpiry('12/2026', now)).toBe(false)
  })

  it('valida CVV (3 dígitos; 4 para Amex)', () => {
    expect(isValidCvv('123')).toBe(true)
    expect(isValidCvv('12')).toBe(false)
    expect(isValidCvv('1234', 'American Express')).toBe(true)
    expect(isValidCvv('123', 'American Express')).toBe(false)
  })

  it('validateCardForm aponta cada campo inválido', () => {
    const errors = validateCardForm({
      number: '1111',
      holderName: '',
      expiry: '01/20',
      cvv: '1',
    })
    expect(errors.number).toBeDefined()
    expect(errors.holderName).toBeDefined()
    expect(errors.expiry).toBeDefined()
    expect(errors.cvv).toBeDefined()
    expect(validateCardForm(VALID_CARD)).toEqual({})
  })

  it('tokenizeCard gera token fake com os 4 últimos dígitos — e só ele', async () => {
    const token = await tokenizeCard(VALID_CARD)

    expect(token.token).toMatch(/^tok_dev_4242_/)
    expect(token.last4).toBe('4242')
    expect(token.brand).toBe('Visa')
    expect(token.fake).toBe(true)
    // O token NÃO contém o número completo nem o CVV.
    expect(token.token).not.toContain('4242424242424242')
    expect(token.token).not.toContain('123')
  })

  it('tokenizeCard rejeita cartão inválido sem gerar token', async () => {
    await expect(tokenizeCard({ ...VALID_CARD, number: '4242 4242 4242 4241' })).rejects.toThrow(
      'Número do cartão inválido',
    )
  })

  it('formatação de exibição (número em grupos, validade MM/AA)', () => {
    expect(formatCardNumber('4242424242424242')).toBe('4242 4242 4242 4242')
    expect(formatCardNumber('4242-4242')).toBe('4242 4242')
    expect(formatExpiry('1230')).toBe('12/30')
    expect(formatExpiry('1')).toBe('1')
  })
})

// Modo real — MercadoPago.js v2 (US-502): SDK mockado; nenhum dado real
// sai daqui e nenhum script é carregado de verdade.
describe('tokenização real via MercadoPago.js (US-502)', () => {
  const CONTAINERS = {
    cardNumber: 'mp-card-number',
    expirationDate: 'mp-card-expiry',
    securityCode: 'mp-card-cvv',
  }

  function mockMercadoPago(createCardTokenImpl: () => Promise<unknown>) {
    const fields = {
      create: vi.fn(() => {
        const field = {
          mount: vi.fn(() => field),
          unmount: vi.fn(),
        }
        return field
      }),
      createCardToken: vi.fn(createCardTokenImpl),
    }
    class MockMercadoPago {
      fields = fields
      publicKey: string
      options?: { locale?: string }
      constructor(publicKey: string, options?: { locale?: string }) {
        this.publicKey = publicKey
        this.options = options
      }
    }
    return { MockMercadoPago, fields }
  }

  function mountContainers() {
    document.body.innerHTML =
      '<div id="mp-card-number"></div>' +
      '<div id="mp-card-expiry"></div>' +
      '<div id="mp-card-cvv"></div>'
  }

  afterEach(() => {
    document.body.innerHTML = ''
    vi.unstubAllEnvs()
    vi.resetModules()
    vi.restoreAllMocks()
    delete (window as unknown as { MercadoPago?: unknown }).MercadoPago
  })

  it('modo é real quando há public key em build', async () => {
    vi.stubEnv('VITE_MERCADOPAGO_PUBLIC_KEY', 'APP_USR-test-public-key')
    vi.resetModules()
    const mod = await import('../lib/cardTokenize')
    expect(mod.MERCADOPAGO_PUBLIC_KEY).toBe('APP_USR-test-public-key')
    expect(mod.CARD_TOKENIZE_MODE).toBe('real')
  })

  it('initMercadoPagoCardFields cria o token pelos campos seguros', async () => {
    vi.stubEnv('VITE_MERCADOPAGO_PUBLIC_KEY', 'APP_USR-test-public-key')
    vi.resetModules()
    const { MockMercadoPago, fields } = mockMercadoPago(async () => ({
      id: 'tok_mp_123',
      last_four_digits: '3311',
      first_six_digits: '548083',
      status: 'active',
    }))
    ;(window as unknown as { MercadoPago?: unknown }).MercadoPago = MockMercadoPago
    mountContainers()
    const mod = await import('../lib/cardTokenize')
    const handle = await mod.initMercadoPagoCardFields(CONTAINERS)

    expect(fields.create).toHaveBeenCalledTimes(3)
    const token = await handle.createToken({
      cardholderName: 'APRO',
      identificationType: 'CPF',
      identificationNumber: '12345678909',
    })
    expect(token.token).toBe('tok_mp_123')
    expect(token.last4).toBe('3311')
    expect(token.brand).toBe('Mastercard')
    expect(token.fake).toBe(false)
    expect(fields.createCardToken).toHaveBeenCalledWith({
      cardholderName: 'APRO',
      identificationType: 'CPF',
      identificationNumber: '12345678909',
    })
    handle.unmount()
  })

  it('createToken sem CPF não envia identificação', async () => {
    vi.stubEnv('VITE_MERCADOPAGO_PUBLIC_KEY', 'APP_USR-test-public-key')
    vi.resetModules()
    const { MockMercadoPago, fields } = mockMercadoPago(async () => ({
      id: 'tok_mp_456',
      last_four_digits: '5682',
      first_six_digits: '423564',
      status: 'active',
    }))
    ;(window as unknown as { MercadoPago?: unknown }).MercadoPago = MockMercadoPago
    mountContainers()
    const mod = await import('../lib/cardTokenize')
    const handle = await mod.initMercadoPagoCardFields(CONTAINERS)
    const token = await handle.createToken({ cardholderName: 'APRO' })
    expect(token.token).toBe('tok_mp_456')
    expect(token.brand).toBe('Visa')
    expect(fields.createCardToken).toHaveBeenCalledWith({ cardholderName: 'APRO' })
    handle.unmount()
  })

  it('erro do SDK vira mensagem amigável por campo', async () => {
    vi.stubEnv('VITE_MERCADOPAGO_PUBLIC_KEY', 'APP_USR-test-public-key')
    vi.resetModules()
    const { MockMercadoPago } = mockMercadoPago(async () => {
      throw {
        message: 'Bad Request',
        cause: [{ code: 'E301', description: 'Invalid security_code' }],
      }
    })
    ;(window as unknown as { MercadoPago?: unknown }).MercadoPago = MockMercadoPago
    mountContainers()
    const mod = await import('../lib/cardTokenize')
    const handle = await mod.initMercadoPagoCardFields(CONTAINERS)
    await expect(handle.createToken({ cardholderName: 'APRO' })).rejects.toThrow(
      'Confira o CVV do cartão.',
    )
    expect(mod.friendlyMercadoPagoTokenError(new Error('x'))).toBe(
      'Não foi possível validar os dados do cartão. Confira os campos e tente novamente.',
    )
    handle.unmount()
  })

  it('tokenizeCard no modo real exige os campos seguros', async () => {
    vi.stubEnv('VITE_MERCADOPAGO_PUBLIC_KEY', 'APP_USR-test-public-key')
    vi.resetModules()
    const mod = await import('../lib/cardTokenize')
    await expect(mod.tokenizeCard(VALID_CARD)).rejects.toThrow('campos seguros')
  })

  it('loadMercadoPagoSdk usa o SDK já presente sem injetar script', async () => {
    const { MockMercadoPago } = mockMercadoPago(async () => ({}))
    ;(window as unknown as { MercadoPago?: unknown }).MercadoPago = MockMercadoPago
    const { loadMercadoPagoSdk } = await import('../lib/cardTokenize')
    const scriptsBefore = document.querySelectorAll('script').length
    await expect(loadMercadoPagoSdk()).resolves.toBe(MockMercadoPago)
    expect(document.querySelectorAll('script').length).toBe(scriptsBefore)
  })
})
