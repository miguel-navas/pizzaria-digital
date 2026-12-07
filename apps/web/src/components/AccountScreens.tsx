// Telas de conta (Sprint S1 — US-102/103): perfil (dados, edição e troca
// de senha) e endereços (listar, criar/editar/excluir, definir padrão,
// geolocalização para latitude/longitude).

import { useEffect, useRef, useState, type FormEvent } from 'react'
import {
  changePassword,
  createAddress,
  deleteAddress,
  listAddresses,
  setDefaultAddress,
  updateAddress,
  updateProfile,
  type Address,
  type AddressInput,
  type User,
} from '../lib/auth'
import {
  deleteAccount,
  downloadJson,
  exportMyData,
  friendlyS6Error,
} from '../lib/s6'

/**
 * Meus dados (LGPD) — S6/US-104: exportar os dados da conta em JSON e
 * excluir a conta (os dados são anonimizados e a ação não pode ser
 * desfeita). A exclusão pede a senha e uma confirmação; em caso de
 * sucesso, mostra a confirmação e desconecta a conta em seguida.
 */
export function LgpdSection({ onAccountDeleted }: { onAccountDeleted: () => void }) {
  const [exporting, setExporting] = useState(false)
  const [exportError, setExportError] = useState<string | null>(null)
  const [exportMessage, setExportMessage] = useState<string | null>(null)

  const [password, setPassword] = useState('')
  const [confirmingDelete, setConfirmingDelete] = useState(false)
  const [deleting, setDeleting] = useState(false)
  const [deleteError, setDeleteError] = useState<string | null>(null)
  const [deleted, setDeleted] = useState(false)
  const logoutTimerRef = useRef<number | null>(null)

  useEffect(
    () => () => {
      if (logoutTimerRef.current !== null) window.clearTimeout(logoutTimerRef.current)
    },
    [],
  )

  const handleExport = async () => {
    setExportError(null)
    setExportMessage(null)
    setExporting(true)
    try {
      const data = await exportMyData()
      downloadJson(data, 'meus-dados-pizzaria-digital.json')
      setExportMessage('Seus dados foram exportados e o download do arquivo JSON começou.')
    } catch (err) {
      setExportError(friendlyS6Error(err))
    } finally {
      setExporting(false)
    }
  }

  const handleDelete = async () => {
    setDeleteError(null)
    setDeleting(true)
    try {
      await deleteAccount(password)
      setDeleted(true)
      setConfirmingDelete(false)
      // Mostra a confirmação antes de desconectar.
      logoutTimerRef.current = window.setTimeout(() => {
        onAccountDeleted()
      }, 2500)
    } catch (err) {
      setDeleteError(friendlyS6Error(err))
    } finally {
      setDeleting(false)
    }
  }

  if (deleted) {
    return (
      <section aria-label="Meus dados (LGPD)">
        <h3>Meus dados (LGPD)</h3>
        <p className="success-message" role="status">
          Conta excluída com sucesso. Seus dados foram anonimizados. Você será
          desconectado em instantes.
        </p>
      </section>
    )
  }

  return (
    <section aria-label="Meus dados (LGPD)">
      <h3>Meus dados (LGPD)</h3>
      <p>
        Você pode baixar uma cópia dos seus dados ou excluir sua conta a
        qualquer momento, conforme a Lei Geral de Proteção de Dados (LGPD).
      </p>
      <button
        type="button"
        className="secondary-button"
        onClick={() => void handleExport()}
        disabled={exporting}
      >
        {exporting ? 'Exportando…' : 'Exportar meus dados'}
      </button>
      {exportError && (
        <p className="error-message" role="alert">
          {exportError}
        </p>
      )}
      {exportMessage && (
        <p className="success-message" role="status">
          {exportMessage}
        </p>
      )}

      <h4>Excluir minha conta</h4>
      {!confirmingDelete ? (
        <button
          type="button"
          className="link-button danger"
          onClick={() => setConfirmingDelete(true)}
        >
          Excluir minha conta
        </button>
      ) : (
        <div>
          <p className="error-message" role="alert">
            Atenção: ao excluir sua conta, seus dados serão anonimizados e
            esta ação não pode ser desfeita. Seus pedidos e selos não poderão
            ser recuperados.
          </p>
          <div className="form-field">
            <label htmlFor="lgpd-delete-password">Senha atual (para confirmar)</label>
            <input
              id="lgpd-delete-password"
              type="password"
              autoComplete="current-password"
              value={password}
              onChange={(event) => setPassword(event.target.value)}
              required
            />
          </div>
          {deleteError && (
            <p className="error-message" role="alert">
              {deleteError}
            </p>
          )}
          <div className="profile-actions">
            <button
              type="button"
              className="primary-button"
              onClick={() => void handleDelete()}
              disabled={deleting || password.trim() === ''}
            >
              {deleting ? 'Excluindo…' : 'Confirmar exclusão da conta'}
            </button>
            <button
              type="button"
              className="secondary-button"
              onClick={() => {
                setConfirmingDelete(false)
                setDeleteError(null)
                setPassword('')
              }}
            >
              Cancelar
            </button>
          </div>
        </div>
      )}
    </section>
  )
}

function errorMessage(error: unknown): string {
  return error instanceof Error ? error.message : 'Algo deu errado. Tente novamente.'
}

const EMPTY_ADDRESS: AddressInput = {
  label: '',
  street: '',
  number: '',
  complement: '',
  neighborhood: '',
  city: '',
  state: '',
  zipCode: '',
  latitude: null,
  longitude: null,
}

export function ProfileScreen({
  user,
  onUserChange,
  onLogout,
  onGoAddresses,
}: {
  user: User
  onUserChange: (user: User) => void
  onLogout: () => void
  onGoAddresses: () => void
}) {
  const [name, setName] = useState(user.name)
  const [phone, setPhone] = useState(user.phone ?? '')
  const [profileMessage, setProfileMessage] = useState<string | null>(null)
  const [profileError, setProfileError] = useState<string | null>(null)
  const [profileLoading, setProfileLoading] = useState(false)

  const [currentPassword, setCurrentPassword] = useState('')
  const [newPassword, setNewPassword] = useState('')
  const [confirmPassword, setConfirmPassword] = useState('')
  const [passwordMessage, setPasswordMessage] = useState<string | null>(null)
  const [passwordError, setPasswordError] = useState<string | null>(null)
  const [passwordLoading, setPasswordLoading] = useState(false)

  const handleProfileSubmit = async (event: FormEvent) => {
    event.preventDefault()
    setProfileError(null)
    setProfileMessage(null)
    setProfileLoading(true)
    try {
      const updated = await updateProfile({ name, phone })
      onUserChange(updated)
      setProfileMessage('Dados atualizados com sucesso!')
    } catch (err) {
      setProfileError(errorMessage(err))
    } finally {
      setProfileLoading(false)
    }
  }

  const handlePasswordSubmit = async (event: FormEvent) => {
    event.preventDefault()
    setPasswordError(null)
    setPasswordMessage(null)
    if (newPassword !== confirmPassword) {
      setPasswordError('As senhas não conferem. Digite a mesma senha nos dois campos.')
      return
    }
    setPasswordLoading(true)
    try {
      await changePassword(currentPassword, newPassword)
      setPasswordMessage('Senha alterada com sucesso!')
      setCurrentPassword('')
      setNewPassword('')
      setConfirmPassword('')
    } catch (err) {
      setPasswordError(errorMessage(err))
    } finally {
      setPasswordLoading(false)
    }
  }

  return (
    <section className="account-panel" aria-label="Meu perfil">
      <h2>Meu perfil</h2>
      <p>
        <strong>{user.name}</strong>
        <br />
        {user.email}
        {user.phone ? (
          <>
            <br />
            {user.phone}
          </>
        ) : null}
      </p>

      <h3>Editar dados</h3>
      <form onSubmit={handleProfileSubmit}>
        <div className="form-field">
          <label htmlFor="profile-name">Nome</label>
          <input
            id="profile-name"
            type="text"
            autoComplete="name"
            value={name}
            onChange={(event) => setName(event.target.value)}
            required
          />
        </div>
        <div className="form-field">
          <label htmlFor="profile-phone">Celular</label>
          <input
            id="profile-phone"
            type="tel"
            autoComplete="tel"
            value={phone}
            onChange={(event) => setPhone(event.target.value)}
          />
        </div>
        {profileError && (
          <p className="error-message" role="alert">
            {profileError}
          </p>
        )}
        {profileMessage && (
          <p className="success-message" role="status">
            {profileMessage}
          </p>
        )}
        <button type="submit" className="primary-button" disabled={profileLoading}>
          {profileLoading ? 'Salvando…' : 'Salvar dados'}
        </button>
      </form>

      <h3>Trocar senha</h3>
      <form onSubmit={handlePasswordSubmit}>
        <div className="form-field">
          <label htmlFor="password-current">Senha atual</label>
          <input
            id="password-current"
            type="password"
            autoComplete="current-password"
            value={currentPassword}
            onChange={(event) => setCurrentPassword(event.target.value)}
            required
          />
        </div>
        <div className="form-field">
          <label htmlFor="password-new">Nova senha (mínimo de 8 caracteres)</label>
          <input
            id="password-new"
            type="password"
            autoComplete="new-password"
            value={newPassword}
            onChange={(event) => setNewPassword(event.target.value)}
            required
          />
        </div>
        <div className="form-field">
          <label htmlFor="password-confirm">Confirmar nova senha</label>
          <input
            id="password-confirm"
            type="password"
            autoComplete="new-password"
            value={confirmPassword}
            onChange={(event) => setConfirmPassword(event.target.value)}
            required
          />
        </div>
        {passwordError && (
          <p className="error-message" role="alert">
            {passwordError}
          </p>
        )}
        {passwordMessage && (
          <p className="success-message" role="status">
            {passwordMessage}
          </p>
        )}
        <button type="submit" className="primary-button" disabled={passwordLoading}>
          {passwordLoading ? 'Alterando…' : 'Alterar senha'}
        </button>
      </form>

      <div className="profile-actions">
        <button type="button" className="secondary-button" onClick={onGoAddresses}>
          Meus endereços
        </button>
        <button type="button" className="secondary-button" onClick={onLogout}>
          Sair da conta
        </button>
      </div>

      {/* S6 — US-104: exportar dados e excluir a conta (LGPD). */}
      <LgpdSection onAccountDeleted={onLogout} />
    </section>
  )
}

function AddressForm({
  initial,
  onCancel,
  onSaved,
}: {
  initial: AddressInput & { id?: string }
  onCancel: () => void
  onSaved: (address: Address) => void
}) {
  const [form, setForm] = useState<AddressInput>(initial)
  const [error, setError] = useState<string | null>(null)
  const [loading, setLoading] = useState(false)
  const [locating, setLocating] = useState(false)
  const [locationMessage, setLocationMessage] = useState<string | null>(null)

  const set = (key: keyof AddressInput, value: string | number | null) =>
    setForm((current) => ({ ...current, [key]: value }))

  const handleUseLocation = () => {
    if (!('geolocation' in navigator)) {
      setLocationMessage(
        'Seu navegador não permite usar a localização — preencha a latitude e a longitude manualmente.',
      )
      return
    }
    setLocating(true)
    setLocationMessage(null)
    navigator.geolocation.getCurrentPosition(
      (position) => {
        setForm((current) => ({
          ...current,
          latitude: position.coords.latitude,
          longitude: position.coords.longitude,
        }))
        setLocationMessage('Localização preenchida.')
        setLocating(false)
      },
      () => {
        setLocating(false)
        setLocationMessage(
          'Não foi possível usar sua localização — verifique a permissão do navegador ou preencha a latitude e a longitude manualmente.',
        )
      },
    )
  }

  const handleSubmit = async (event: FormEvent) => {
    event.preventDefault()
    setError(null)
    setLoading(true)
    try {
      const saved = initial.id
        ? await updateAddress(initial.id, form)
        : await createAddress(form)
      onSaved(saved)
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setLoading(false)
    }
  }

  return (
    <form onSubmit={handleSubmit} className="address-form">
      <div className="form-field">
        <label htmlFor="address-label">Nome do endereço (ex.: Casa, Trabalho)</label>
        <input
          id="address-label"
          type="text"
          value={form.label}
          onChange={(event) => set('label', event.target.value)}
          required
        />
      </div>
      <div className="form-field">
        <label htmlFor="address-street">Rua / Avenida</label>
        <input
          id="address-street"
          type="text"
          autoComplete="street-address"
          value={form.street}
          onChange={(event) => set('street', event.target.value)}
          required
        />
      </div>
      <div className="form-field">
        <label htmlFor="address-number">Número</label>
        <input
          id="address-number"
          type="text"
          value={form.number}
          onChange={(event) => set('number', event.target.value)}
          required
        />
      </div>
      <div className="form-field">
        <label htmlFor="address-complement">Complemento (opcional)</label>
        <input
          id="address-complement"
          type="text"
          value={form.complement ?? ''}
          onChange={(event) => set('complement', event.target.value)}
        />
      </div>
      <div className="form-field">
        <label htmlFor="address-neighborhood">Bairro</label>
        <input
          id="address-neighborhood"
          type="text"
          value={form.neighborhood}
          onChange={(event) => set('neighborhood', event.target.value)}
          required
        />
      </div>
      <div className="form-field">
        <label htmlFor="address-city">Cidade</label>
        <input
          id="address-city"
          type="text"
          value={form.city}
          onChange={(event) => set('city', event.target.value)}
          required
        />
      </div>
      <div className="form-field">
        <label htmlFor="address-state">Estado (UF)</label>
        <input
          id="address-state"
          type="text"
          value={form.state}
          onChange={(event) => set('state', event.target.value)}
          required
        />
      </div>
      <div className="form-field">
        <label htmlFor="address-zip">CEP</label>
        <input
          id="address-zip"
          type="text"
          autoComplete="postal-code"
          value={form.zipCode}
          onChange={(event) => set('zipCode', event.target.value)}
          required
        />
      </div>
      <div className="form-field">
        <label htmlFor="address-latitude">Latitude (opcional)</label>
        <input
          id="address-latitude"
          type="number"
          step="any"
          value={form.latitude ?? ''}
          onChange={(event) =>
            set('latitude', event.target.value === '' ? null : Number(event.target.value))
          }
        />
      </div>
      <div className="form-field">
        <label htmlFor="address-longitude">Longitude (opcional)</label>
        <input
          id="address-longitude"
          type="number"
          step="any"
          value={form.longitude ?? ''}
          onChange={(event) =>
            set('longitude', event.target.value === '' ? null : Number(event.target.value))
          }
        />
      </div>
      <button
        type="button"
        className="location-button"
        onClick={handleUseLocation}
        disabled={locating}
      >
        {locating ? 'Buscando sua localização…' : 'Usar minha localização'}
      </button>
      {locationMessage && (
        <p className="location-message" role="status">
          {locationMessage}
        </p>
      )}
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
      <div className="profile-actions">
        <button type="submit" className="primary-button" disabled={loading}>
          {loading ? 'Salvando…' : 'Salvar endereço'}
        </button>
        <button type="button" className="secondary-button" onClick={onCancel}>
          Cancelar
        </button>
      </div>
    </form>
  )
}

export function AddressesScreen() {
  const [addresses, setAddresses] = useState<Address[]>([])
  const [status, setStatus] = useState<'loading' | 'ready' | 'error'>('loading')
  const [error, setError] = useState<string | null>(null)
  const [message, setMessage] = useState<string | null>(null)
  const [editing, setEditing] = useState<(AddressInput & { id?: string }) | null>(null)
  const [confirmDeleteId, setConfirmDeleteId] = useState<string | null>(null)
  const [busyId, setBusyId] = useState<string | null>(null)

  useEffect(() => {
    let cancelled = false
    listAddresses()
      .then((list) => {
        if (cancelled) return
        setAddresses(list)
        setStatus('ready')
      })
      .catch((err: unknown) => {
        if (cancelled) return
        setError(errorMessage(err))
        setStatus('error')
      })
    return () => {
      cancelled = true
    }
  }, [])

  const handleSaved = (saved: Address) => {
    setAddresses((current) => {
      const exists = current.some((a) => a.id === saved.id)
      return exists
        ? current.map((a) => (a.id === saved.id ? saved : a))
        : [...current, saved]
    })
    setEditing(null)
    setMessage('Endereço salvo com sucesso!')
  }

  const handleDelete = async (id: string) => {
    setBusyId(id)
    setError(null)
    try {
      await deleteAddress(id)
      setAddresses((current) => current.filter((a) => a.id !== id))
      setConfirmDeleteId(null)
      setMessage('Endereço excluído.')
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusyId(null)
    }
  }

  const handleSetDefault = async (id: string) => {
    setBusyId(id)
    setError(null)
    try {
      const updated = await setDefaultAddress(id)
      setAddresses((current) =>
        current.map((a) => ({ ...a, isDefault: a.id === updated.id })),
      )
      setMessage('Endereço padrão atualizado!')
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusyId(null)
    }
  }

  return (
    <section className="account-panel" aria-label="Meus endereços">
      <h2>Meus endereços</h2>
      {status === 'loading' && <p role="status">Carregando endereços…</p>}
      {status === 'error' && (
        <p className="error-message" role="alert">
          {error ?? 'Não foi possível carregar seus endereços.'}
        </p>
      )}
      {message && (
        <p className="success-message" role="status">
          {message}
        </p>
      )}
      {status === 'ready' && !editing && (
        <>
          {addresses.length === 0 ? (
            <p role="status">Você ainda não tem endereços salvos.</p>
          ) : (
            <ul className="address-list">
              {addresses.map((address) => (
                <li key={address.id} className="address-card">
                  <div>
                    <strong>{address.label}</strong>{' '}
                    {address.isDefault && <span className="default-badge">Padrão</span>}
                    <p>
                      {address.street}, {address.number}
                      {address.complement ? ` — ${address.complement}` : ''}
                      <br />
                      {address.neighborhood} · {address.city} — {address.state} ·{' '}
                      {address.zipCode}
                    </p>
                  </div>
                  <div className="address-actions">
                    {!address.isDefault && (
                      <button
                        type="button"
                        className="link-button"
                        disabled={busyId === address.id}
                        onClick={() => void handleSetDefault(address.id)}
                      >
                        Definir como padrão
                      </button>
                    )}
                    <button
                      type="button"
                      className="link-button"
                      onClick={() => setEditing({ ...address })}
                    >
                      Editar
                    </button>
                    {confirmDeleteId === address.id ? (
                      <button
                        type="button"
                        className="link-button danger"
                        disabled={busyId === address.id}
                        onClick={() => void handleDelete(address.id)}
                      >
                        Confirmar exclusão?
                      </button>
                    ) : (
                      <button
                        type="button"
                        className="link-button danger"
                        onClick={() => setConfirmDeleteId(address.id)}
                      >
                        Excluir
                      </button>
                    )}
                  </div>
                </li>
              ))}
            </ul>
          )}
          <button
            type="button"
            className="primary-button"
            onClick={() => setEditing({ ...EMPTY_ADDRESS })}
          >
            Adicionar endereço
          </button>
        </>
      )}
      {editing && (
        <AddressForm
          initial={editing}
          onCancel={() => setEditing(null)}
          onSaved={handleSaved}
        />
      )}
    </section>
  )
}
