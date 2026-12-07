// Ativar/desativar notificações Web Push (Sprint S5 — US-703).
//
// Fluxo: pede permissão de Notification → busca a chave VAPID pública
// (GET /api/push/vapid-public-key) → pushManager.subscribe no service
// worker registrado → envia a inscrição para POST /api/push/subscriptions.
//
// Em Development o push é só REGISTRADO no servidor (sem envio real) —
// o texto da tela diz isso ("modo demonstração").
// Sem suporte a push, ou com a permissão negada, mostra mensagem
// amigável e NÃO quebra a tela. Em dev o service worker não é registrado
// (ver src/lib/registerServiceWorker.ts): sem registro, tenta registrar
// /sw.js; se não conseguir, explica que as notificações funcionam no
// app instalado (produção).

import { useEffect, useState } from 'react'
import {
  deletePushSubscription,
  fetchVapidPublicKey,
  pushSubscriptionPayload,
  pushSupported,
  registerPushSubscription,
  urlBase64ToUint8Array,
  friendlyS5Error,
} from '../lib/s5'

type PushState = 'unsupported' | 'checking' | 'off' | 'on' | 'denied'

async function getServiceWorkerRegistration(): Promise<ServiceWorkerRegistration | null> {
  try {
    const existing = await navigator.serviceWorker.getRegistration()
    if (existing) return existing
    // Dev: o SW não é registrado automaticamente; tenta registrar para
    // o push funcionar também fora da produção.
    return await navigator.serviceWorker.register('/sw.js')
  } catch {
    return null
  }
}

export default function PushNotifications() {
  const [state, setState] = useState<PushState>('checking')
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)

  // Estado inicial: há inscrição ativa neste navegador?
  useEffect(() => {
    let cancelled = false
    if (!pushSupported()) {
      setState('unsupported')
      return
    }
    if (Notification.permission === 'denied') {
      setState('denied')
      return
    }
    getServiceWorkerRegistration()
      .then(async (registration) => {
        if (cancelled || !registration) {
          if (!cancelled) setState('off')
          return
        }
        const subscription = await registration.pushManager.getSubscription()
        if (!cancelled) setState(subscription ? 'on' : 'off')
      })
      .catch(() => {
        if (!cancelled) setState('off')
      })
    return () => {
      cancelled = true
    }
  }, [])

  const handleActivate = async () => {
    setBusy(true)
    setError(null)
    setMessage(null)
    try {
      const permission = await Notification.requestPermission()
      if (permission !== 'granted') {
        setState('denied')
        setError(
          'Você não permitiu as notificações. Para ativar depois, libere as notificações do site nas configurações do navegador.',
        )
        return
      }
      const registration = await getServiceWorkerRegistration()
      if (!registration) {
        setError(
          'Não foi possível ativar as notificações neste navegador. Elas funcionam no app instalado — tente abrir a versão instalada da pizzaria.',
        )
        return
      }
      const publicKey = await fetchVapidPublicKey()
      const subscription = await registration.pushManager.subscribe({
        userVisibleOnly: true,
        applicationServerKey: urlBase64ToUint8Array(publicKey),
      })
      await registerPushSubscription(pushSubscriptionPayload(subscription))
      setState('on')
      setMessage('Notificações ativadas. Você será avisado quando o pedido mudar de status.')
    } catch (err) {
      setError(friendlyS5Error(err))
    } finally {
      setBusy(false)
    }
  }

  const handleDeactivate = async () => {
    setBusy(true)
    setError(null)
    setMessage(null)
    try {
      const registration = await getServiceWorkerRegistration()
      const subscription = await registration?.pushManager.getSubscription()
      if (subscription) {
        await subscription.unsubscribe()
        await deletePushSubscription(subscription.endpoint)
      }
      setState('off')
      setMessage('Notificações desativadas.')
    } catch (err) {
      setError(friendlyS5Error(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="push-notifications" aria-label="Notificações push">
      <h4>Notificações</h4>
      {state === 'checking' && <p role="status">Verificando notificações…</p>}
      {state === 'unsupported' && (
        <p role="status">
          Este navegador não suporta notificações push. Você pode acompanhar o pedido por
          aqui mesmo, nesta tela.
        </p>
      )}
      {state === 'denied' && (
        <p role="status">
          As notificações estão bloqueadas neste navegador. Para ativar, libere as
          notificações do site nas configurações do navegador.
        </p>
      )}
      {(state === 'off' || state === 'on') && (
        <>
          <p>
            {state === 'on'
              ? 'Notificações ativadas neste aparelho — avisamos quando o pedido mudar de status.'
              : 'Ative as notificações para ser avisado quando o pedido mudar de status.'}
          </p>
          <p className="price-note">
            Modo demonstração: a inscrição é registrada no servidor, mas nenhum push real é
            enviado ainda.
          </p>
          <button
            type="button"
            className="secondary-button"
            onClick={() => void (state === 'on' ? handleDeactivate() : handleActivate())}
            disabled={busy}
          >
            {busy
              ? 'Aguarde…'
              : state === 'on'
                ? 'Desativar notificações'
                : 'Ativar notificações'}
          </button>
        </>
      )}
      {message && (
        <p className="success-message" role="status">
          {message}
        </p>
      )}
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
    </section>
  )
}
