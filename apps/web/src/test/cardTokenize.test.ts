import { describe, expect, it } from 'vitest'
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
