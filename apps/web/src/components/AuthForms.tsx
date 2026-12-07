// Telas de autenticação (Sprint S1 — US-101/102): login, cadastro e
// recuperação de senha. Todas em português, com loading/erro/sucesso.
// Google login NÃO existe: nenhum botão ou fluxo é oferecido aqui.

import { useState, type FormEvent } from 'react'
import {
  confirmPasswordReset,
  login,
  register,
  requestPasswordReset,
  type User,
} from '../lib/auth'

function errorMessage(error: unknown): string {
  return error instanceof Error ? error.message : 'Algo deu errado. Tente novamente.'
}

function Field({
  id,
  label,
  ...inputProps
}: {
  id: string
  label: string
} & React.InputHTMLAttributes<HTMLInputElement>) {
  return (
    <div className="form-field">
      <label htmlFor={id}>{label}</label>
      <input id={id} {...inputProps} />
    </div>
  )
}

export function LoginForm({
  onSuccess,
  onGoRegister,
  onGoForgot,
}: {
  onSuccess: (user: User) => void
  onGoRegister: () => void
  onGoForgot: () => void
}) {
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [loading, setLoading] = useState(false)

  const handleSubmit = async (event: FormEvent) => {
    event.preventDefault()
    setError(null)
    setLoading(true)
    try {
      const user = await login(email, password)
      onSuccess(user)
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setLoading(false)
    }
  }

  return (
    <section className="account-panel" aria-label="Entrar na conta">
      <h2>Entrar</h2>
      <p>Entre com seu e-mail ou celular e sua senha.</p>
      <form onSubmit={handleSubmit}>
        <Field
          id="login-email"
          label="E-mail ou celular"
          type="text"
          autoComplete="username"
          value={email}
          onChange={(event) => setEmail(event.target.value)}
          required
        />
        <Field
          id="login-password"
          label="Senha"
          type="password"
          autoComplete="current-password"
          value={password}
          onChange={(event) => setPassword(event.target.value)}
          required
        />
        {error && (
          <p className="error-message" role="alert">
            {error}
          </p>
        )}
        <button type="submit" className="primary-button" disabled={loading}>
          {loading ? 'Entrando…' : 'Entrar'}
        </button>
      </form>
      <p>
        <button type="button" className="link-button" onClick={onGoForgot}>
          Esqueci a senha
        </button>
      </p>
      <p>
        Ainda não tem conta?{' '}
        <button type="button" className="link-button" onClick={onGoRegister}>
          Criar conta
        </button>
      </p>
    </section>
  )
}

export function RegisterForm({
  onSuccess,
  onGoLogin,
}: {
  onSuccess: (user: User) => void
  onGoLogin: () => void
}) {
  const [name, setName] = useState('')
  const [email, setEmail] = useState('')
  const [phone, setPhone] = useState('')
  const [password, setPassword] = useState('')
  const [confirmPassword, setConfirmPassword] = useState('')
  // S6 — US-104 (LGPD): consentimento obrigatório para o cadastro.
  const [consent, setConsent] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [loading, setLoading] = useState(false)

  const handleSubmit = async (event: FormEvent) => {
    event.preventDefault()
    setError(null)
    if (password !== confirmPassword) {
      setError('As senhas não conferem. Digite a mesma senha nos dois campos.')
      return
    }
    if (!consent) {
      setError(
        'Para criar a conta, concorde com o tratamento dos seus dados pessoais conforme a LGPD.',
      )
      return
    }
    setLoading(true)
    try {
      const user = await register({ name, email, phone, password, consent: true })
      onSuccess(user)
    } catch (err) {
      const message = errorMessage(err)
      setError(
        message.includes('consent_required')
          ? 'É necessário concordar com o tratamento dos seus dados pessoais conforme a LGPD.'
          : message,
      )
    } finally {
      setLoading(false)
    }
  }

  return (
    <section className="account-panel" aria-label="Criar conta">
      <h2>Criar conta</h2>
      <p>Crie sua conta para pedir mais rápido e juntar selos de fidelidade.</p>
      <form onSubmit={handleSubmit}>
        <Field
          id="register-name"
          label="Nome completo"
          type="text"
          autoComplete="name"
          value={name}
          onChange={(event) => setName(event.target.value)}
          required
        />
        <Field
          id="register-email"
          label="E-mail"
          type="email"
          autoComplete="email"
          value={email}
          onChange={(event) => setEmail(event.target.value)}
          required
        />
        <Field
          id="register-phone"
          label="Celular (opcional)"
          type="tel"
          autoComplete="tel"
          value={phone}
          onChange={(event) => setPhone(event.target.value)}
        />
        <Field
          id="register-password"
          label="Senha (mínimo de 8 caracteres)"
          type="password"
          autoComplete="new-password"
          value={password}
          onChange={(event) => setPassword(event.target.value)}
          required
        />
        <Field
          id="register-confirm-password"
          label="Confirmar senha"
          type="password"
          autoComplete="new-password"
          value={confirmPassword}
          onChange={(event) => setConfirmPassword(event.target.value)}
          required
        />
        <label className="checkbox-row">
          <input
            id="register-consent"
            type="checkbox"
            checked={consent}
            onChange={(event) => setConsent(event.target.checked)}
          />
          Concordo com o tratamento dos meus dados pessoais conforme a LGPD.
        </label>
        {error && (
          <p className="error-message" role="alert">
            {error}
          </p>
        )}
        <button type="submit" className="primary-button" disabled={loading}>
          {loading ? 'Criando conta…' : 'Criar conta'}
        </button>
      </form>
      <p>
        Já tem conta?{' '}
        <button type="button" className="link-button" onClick={onGoLogin}>
          Entrar
        </button>
      </p>
    </section>
  )
}

export function ForgotPasswordForm({ onGoLogin }: { onGoLogin: () => void }) {
  const [email, setEmail] = useState('')
  const [token, setToken] = useState('')
  const [newPassword, setNewPassword] = useState('')
  const [confirmPassword, setConfirmPassword] = useState('')
  const [step, setStep] = useState<'request' | 'confirm'>('request')
  const [devToken, setDevToken] = useState<string | null>(null)
  const [message, setMessage] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [loading, setLoading] = useState(false)

  const handleRequest = async (event: FormEvent) => {
    event.preventDefault()
    setError(null)
    setMessage(null)
    setLoading(true)
    try {
      const result = await requestPasswordReset(email)
      setDevToken(result.devResetToken ?? null)
      setMessage(
        'Se existir uma conta com este e-mail, enviamos um código de recuperação. ' +
          'Digite o código abaixo com sua nova senha.',
      )
      setStep('confirm')
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setLoading(false)
    }
  }

  const handleConfirm = async (event: FormEvent) => {
    event.preventDefault()
    setError(null)
    if (newPassword !== confirmPassword) {
      setError('As senhas não conferem. Digite a mesma senha nos dois campos.')
      return
    }
    setLoading(true)
    try {
      await confirmPasswordReset(email, token, newPassword)
      setMessage('Senha alterada com sucesso! Agora entre com sua nova senha.')
      setStep('request')
      setDevToken(null)
      setToken('')
      setNewPassword('')
      setConfirmPassword('')
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setLoading(false)
    }
  }

  return (
    <section className="account-panel" aria-label="Recuperar senha">
      <h2>Esqueci a senha</h2>
      {step === 'request' ? (
        <>
          <p>Informe seu e-mail para receber o código de recuperação.</p>
          <form onSubmit={handleRequest}>
            <Field
              id="reset-email"
              label="E-mail"
              type="email"
              autoComplete="email"
              value={email}
              onChange={(event) => setEmail(event.target.value)}
              required
            />
            {error && (
              <p className="error-message" role="alert">
                {error}
              </p>
            )}
            <button type="submit" className="primary-button" disabled={loading}>
              {loading ? 'Enviando…' : 'Enviar código'}
            </button>
          </form>
        </>
      ) : (
        <>
          {message && (
            <p className="success-message" role="status">
              {message}
            </p>
          )}
          {devToken && (
            <p className="dev-token" role="status">
              Código de demonstração: <strong>{devToken}</strong> — em produção, o código
              chegaria por e-mail.
            </p>
          )}
          <form onSubmit={handleConfirm}>
            <Field
              id="reset-token"
              label="Código de recuperação"
              type="text"
              autoComplete="one-time-code"
              value={token}
              onChange={(event) => setToken(event.target.value)}
              required
            />
            <Field
              id="reset-new-password"
              label="Nova senha (mínimo de 8 caracteres)"
              type="password"
              autoComplete="new-password"
              value={newPassword}
              onChange={(event) => setNewPassword(event.target.value)}
              required
            />
            <Field
              id="reset-confirm-password"
              label="Confirmar nova senha"
              type="password"
              autoComplete="new-password"
              value={confirmPassword}
              onChange={(event) => setConfirmPassword(event.target.value)}
              required
            />
            {error && (
              <p className="error-message" role="alert">
                {error}
              </p>
            )}
            <button type="submit" className="primary-button" disabled={loading}>
              {loading ? 'Alterando senha…' : 'Alterar senha'}
            </button>
          </form>
          <p>
            <button
              type="button"
              className="link-button"
              onClick={() => {
                setStep('request')
                setError(null)
              }}
            >
              Pedir outro código
            </button>
          </p>
        </>
      )}
      {step === 'request' && message && (
        <p className="success-message" role="status">
          {message}
        </p>
      )}
      <p>
        Lembrou a senha?{' '}
        <button type="button" className="link-button" onClick={onGoLogin}>
          Voltar para o login
        </button>
      </p>
    </section>
  )
}
