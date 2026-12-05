// Zonas e taxas de entrega da loja (Sprint S4 — US-601).
//
// Exibe as faixas de distância e a taxa de cada uma, a partir de
// GET /api/stores/{id}/delivery-zones. Quando a distância do cliente é
// informada (distanceKm) e não há zona que a cubra, mostra a mensagem
// de fora da área. Sem zonas no BFF, o componente não exibe nada.

import { useEffect, useState } from 'react'
import { formatPrice } from '../data/menu'
import {
  fetchDeliveryZones,
  friendlyS4Error,
  zoneForDistance,
  type DeliveryZone,
} from '../lib/s4'

function formatZoneRange(zone: DeliveryZone): string {
  if (zone.minKm === 0) return `até ${zone.maxKm} km`
  return `${zone.minKm}–${zone.maxKm} km`
}

export default function DeliveryZones({
  storeId,
  distanceKm,
}: {
  storeId: string
  /** Distância do cliente até a loja, em km (quando conhecida). */
  distanceKm?: number | null
}) {
  const [zones, setZones] = useState<DeliveryZone[]>([])
  const [error, setError] = useState<string | null>(null)
  const [loaded, setLoaded] = useState(false)

  useEffect(() => {
    let cancelled = false
    setLoaded(false)
    setError(null)
    fetchDeliveryZones(storeId)
      .then((list) => {
        if (!cancelled) setZones(list)
      })
      .catch((err: unknown) => {
        if (!cancelled) setError(friendlyS4Error(err))
      })
      .finally(() => {
        if (!cancelled) setLoaded(true)
      })
    return () => {
      cancelled = true
    }
  }, [storeId])

  if (!loaded) return null
  if (error || zones.length === 0) return null

  const covered =
    distanceKm === undefined || distanceKm === null
      ? null
      : zoneForDistance(zones, distanceKm)

  return (
    <div className="delivery-zones" aria-label="Taxas de entrega">
      <h3>Taxas de entrega</h3>
      <ul>
        {zones.map((zone) => (
          <li key={zone.id}>
            {formatZoneRange(zone)} — {formatPrice(zone.fee)}
          </li>
        ))}
      </ul>
      {distanceKm !== undefined && distanceKm !== null && (
        <p role="status">
          {covered
            ? `Seu endereço está a ${distanceKm} km da loja — taxa de entrega ${formatPrice(covered.fee)}.`
            : `Seu endereço está fora da área de entrega desta loja (a ${distanceKm} km). Escolha outra loja ou retire no balcão.`}
        </p>
      )}
    </div>
  )
}
