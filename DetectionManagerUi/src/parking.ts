import { ApiError, request, serviceApiKeyHeaders, serviceUrl } from './api'
import { readParkingFrames, type ParkingFrame } from './parkingLiveFrames'

export type SourceKind = 'shared' | 'snapshot' | 'rtsp' | 'usb'
export type ParkingTarget = 'vehicle' | 'person'
export type ParkingSupportPoint = { id: string; x: number; y: number }
export type ParkingSpot = { id: string; name: string; x: number; y: number; supportPoints?: ParkingSupportPoint[] | null }
export const maximumSupportPoints = 8
export type ParkingDiscoveryOptions = { label: string; startNumber: number; durationSeconds: number }
export type ParkingDiscoveryResult = { spots: ParkingSpot[]; added: number; updated: number; needsReview: number; samples: number; sample: ParkingSample | null; reviewBoxes: ParkingSample['boxes'] }
export type ParkingDiscoveryUpdate = { elapsedMilliseconds: number; durationMilliseconds: number; samples: number;
  phase: 'connecting' | 'checking' | 'finishing'; preview: ParkingDiscoveryResult | null }
export function validParkingDiscoveryOptions(options: ParkingDiscoveryOptions) {
  return !!options.label.trim() && options.label.trim().length <= 32 && !/[\u0000-\u001f\u007f-\u009f]/.test(options.label) &&
    Number.isInteger(options.startNumber) && options.startNumber >= 1 && options.startNumber <= 1_000_000_000 &&
    Number.isInteger(options.durationSeconds) && options.durationSeconds >= 5 && options.durationSeconds <= 30
}

export function validParkingSupportPoints(spot: ParkingSpot) {
  const points = spot.supportPoints ?? []
  if (points.length > maximumSupportPoints) return false
  const ids = new Set<string>()
  const positions = new Set([`${spot.x},${spot.y}`])
  return points.every(point => {
    if (!point || !/^[a-z\d_-]+$/i.test(point.id) || ids.has(point.id) ||
      !Number.isFinite(point.x) || point.x < 0 || point.x > 1 ||
      !Number.isFinite(point.y) || point.y < 0 || point.y > 1) return false
    const position = `${point.x},${point.y}`
    if (positions.has(position)) return false
    ids.add(point.id); positions.add(position)
    return true
  })
}
export type ParkingCamera = {
  id: string; name: string; cameraCode: string; enabled: boolean; reconnectDelaySec: number;
  sourceKind: SourceKind; sharedCameraId: string | null;
  hasSourceUrl: boolean; sourceUrl: string | null; transport: 'tcp' | 'udp';
  model: string; inputSize: number; intervalSeconds: number; confidence: number; spots: ParkingSpot[]; revision: number;
  occupiedConfirmations: number; emptyConfirmations: number; ambiguityTimeoutSeconds: number; showVehicleBoxes: boolean; targetType: ParkingTarget;
}
export type ParkingOptions = { sharedCameras: { id: string; name: string }[]; models: string[]; modelInputSizes: Record<string, number[]> }
export type SpotState = 'unknown' | 'occupied' | 'empty'
export type ParkingSpotState = { id: string; state: SpotState; savedAtUtc?: string; ambiguityExpired?: boolean }
export type ParkingEvent = {
  sequence: number; id: string; cameraId: string; cameraName: string; spotId: string; spotName: string; targetType: ParkingTarget;
  state: 'occupied' | 'empty'; firstObservedAtUtc: string; confirmedAtUtc: string; periodId: string; hasPhoto: boolean;
}
type ParkingHistoryPage = { items: ParkingEvent[]; nextBefore: number | null }
export type ParkingDateRange = { fromUtc: string; untilUtc: string }

export function parkingDateRange(from: string, to: string): ParkingDateRange | undefined {
  if (!from || !to || from > to) return
  const start = new Date(from + 'T00:00:00')
  const end = new Date(to + 'T00:00:00')
  end.setDate(end.getDate() + 1)
  end.setHours(0, 0, 0, 0)
  if (!Number.isFinite(start.getTime()) || !Number.isFinite(end.getTime())) return
  return { fromUtc: start.toISOString(), untilUtc: end.toISOString() }
}
type PresencePage = {
  items: { periodId: string; spotId: string; spotName: string; targetType: ParkingTarget;
    arrivalUtc: string | null; departureUtc: string | null; durationMs: number | null; spotTotalMs: number }[]
  through: number; nextOffset: number | null; totalMs: number
}
export type ParkingSample = {
  status: 'ok' | 'restored' | 'unknown' | 'stale' | 'unavailable' | 'disabled'; capturedAtUtc: string | null; lastSuccessUtc: string | null;
  boxes: { x: number; y: number; width: number; height: number; confidence: number; classId: number }[];
  spots: ParkingSpotState[]; jpeg: string | null;
}

export function parkingDisplayStates(sample?: ParkingSample | null, sampleFailed = false) {
  const states = new Map<string, ParkingSpotState>()
  for (const spot of sample?.spots ?? [])
    if ((!sampleFailed && sample?.status === 'ok') || spot.savedAtUtc) states.set(spot.id, spot)
  return states
}

export function parkingBoxesCoveringSpots(boxes: ParkingSample['boxes'], spots: ParkingSpot[]) {
  const contains = (box: ParkingSample['boxes'][number], point: { x: number; y: number }) =>
    point.x >= box.x && point.x <= box.x + box.width && point.y >= box.y && point.y <= box.y + box.height
  return boxes.filter(box => spots.some(spot => contains(box, spot) || spot.supportPoints?.some(point => contains(box, point))))
}

export function parkingVisibleBoxes(boxes: ParkingSample['boxes'], spots: ParkingSpot[], defining = false) {
  // A new/recreated camera has no places yet. Keep detections visible so places can
  // be defined, and show unmatched targets throughout editing as well.
  return defining || spots.length === 0 ? boxes : parkingBoxesCoveringSpots(boxes, spots)
}

const path = '/api/v1/parking'
export const parkingKeys = { cameras: ['parking', 'cameras'], options: ['parking', 'options'] }
const cameraDefaults = {
  cameraCode: '', enabled: true, reconnectDelaySec: 3, inputSize: 0,
  occupiedConfirmations: 3, emptyConfirmations: 2, ambiguityTimeoutSeconds: 30, showVehicleBoxes: true, targetType: 'vehicle' as const,
}
type CameraResponse = Omit<ParkingCamera, keyof typeof cameraDefaults> & Partial<typeof cameraDefaults>
const withCameraDefaults = (camera: CameraResponse): ParkingCamera => ({ ...cameraDefaults, ...camera })

function cameraBody(camera: ParkingCamera) {
  return JSON.stringify({
    ...camera, name: camera.name.trim(), cameraCode: camera.cameraCode.trim(), sharedCameraId: camera.sourceKind === 'shared' ? camera.sharedCameraId : null,
    sourceUrl: camera.sourceKind === 'shared' ? null : camera.sourceUrl?.trim() || null,
    spots: camera.spots.map(spot => ({ ...spot, name: spot.name.trim() })),
  })
}

export type PresenceMerge = { mode: 'None' | 'ShortEmpty' | 'ShortOccupied' | 'Both'; minutes: number }
function presenceQuery(offset: number, through: number | null, range?: ParkingDateRange, merge?: PresenceMerge) {
  const query = new URLSearchParams({ offset: String(offset), limit: '50', ...range })
  if (through !== null) query.set('through', String(through))
  if (merge && merge.mode !== 'None') {
    query.set('mergeMode', merge.mode)
    query.set('mergeMinutes', String(merge.minutes))
  }
  return query
}

export type PresenceGroup = { spotId: string; spotName: string; totalMs: number }
type PresenceGroups = Omit<PresencePage, 'items'> & { items: PresenceGroup[] }

export const parkingApi = {
  cameras: async (signal: AbortSignal) => (await request<CameraResponse[]>(path + '/cameras', { signal })).map(withCameraDefaults),
  options: (signal: AbortSignal) => request<ParkingOptions>(path + '/options', { signal }),
  testSource: ({ id, revision, sourceKind, sharedCameraId, sourceUrl, transport }: ParkingCamera, signal: AbortSignal) =>
    fetch(serviceUrl(path + '/source-test'), {
      method: 'POST', headers: { ...serviceApiKeyHeaders(), 'Content-Type': 'application/json', Accept: 'image/jpeg' },
      body: JSON.stringify({ id, revision, sourceKind, sharedCameraId: sourceKind === 'shared' ? sharedCameraId : null,
        sourceUrl: sourceKind === 'shared' ? null : sourceUrl?.trim() || null, transport }),
      signal, cache: 'no-store', redirect: 'error',
    }),
  history: (cameraId: string, before: number | null, signal: AbortSignal, range?: ParkingDateRange) => {
    const query = new URLSearchParams({ limit: '25', ...range })
    if (before !== null) query.set('before', String(before))
    return request<ParkingHistoryPage>(path + '/cameras/' + encodeURIComponent(cameraId) + '/history?' + query, { signal, cache: 'no-store' })
  },
  photoPath: (eventId: string) => path + '/history/' + encodeURIComponent(eventId) + '/photo',
  presenceGroups: (id: string, offset: number, through: number | null, signal: AbortSignal, range: ParkingDateRange, merge?: PresenceMerge) =>
    request<PresenceGroups>(path + '/cameras/' + encodeURIComponent(id) + '/presence/groups?' + presenceQuery(offset, through, range, merge), { signal, cache: 'no-store' }),
  presence: (id: string, offset: number, through: number | null, signal: AbortSignal, range?: ParkingDateRange, spotId?: string, merge?: PresenceMerge) => {
    const query = presenceQuery(offset, through, range, merge)
    if (spotId !== undefined) query.set('spotId', spotId)
    return request<PresencePage>(path + '/cameras/' + encodeURIComponent(id) + '/presence?' + query, { signal, cache: 'no-store' })
  },
  checkpoints: (camera: ParkingCamera, signal: AbortSignal) =>
    request<ParkingSample>(path + '/cameras/' + encodeURIComponent(camera.id) + '/checkpoints?revision=' + camera.revision,
      { signal, cache: 'no-store' }),
  live: (id: string, revision: number, signal: AbortSignal) => fetch(serviceUrl(path + '/cameras/' +
    encodeURIComponent(id) + '/live?revision=' + encodeURIComponent(revision)), { headers: serviceApiKeyHeaders(), signal, cache: 'no-store' }),
  sample: async (camera: ParkingCamera, previous: ParkingSample | undefined, signal: AbortSignal, includeImage = true) => {
    const known = previous?.jpeg && previous.capturedAtUtc
    const query = new URLSearchParams({ revision: String(camera.revision) })
    if (!includeImage) query.set('includeImage', 'false')
    else if (known) query.set('knownCapture', known)
    const next = await request<ParkingSample>(path + '/cameras/' + encodeURIComponent(camera.id) + '/sample?' + query, { signal, cache: 'no-store' })
    if (previous?.spots?.some(spot => spot.savedAtUtc)) {
      const saved = new Map(previous.spots.filter(spot => spot.savedAtUtc).map(spot => [spot.id, spot]))
      next.spots = next.spots.map(spot => {
        const prior = saved.get(spot.id)
        const observedAt = spot.savedAtUtc ?? next.capturedAtUtc
        if (!spot.ambiguityExpired && prior?.savedAtUtc && (spot.state === 'unknown' || (observedAt && Date.parse(observedAt) < Date.parse(prior.savedAtUtc)))) return prior
        return spot
      })
    }
    if (!next.jpeg && known && previous?.jpeg && known === next.capturedAtUtc) next.jpeg = previous.jpeg
    return next
  },
  preview: (camera: ParkingCamera, signal: AbortSignal) =>
    request<ParkingSample>(path + '/preview', { method: 'POST', body: cameraBody({ ...camera, spots: [] }), signal, cache: 'no-store' }),
  discover: (camera: ParkingCamera, options: ParkingDiscoveryOptions, signal: AbortSignal) =>
    request<ParkingDiscoveryResult>(path + '/discover', { method: 'POST',
      body: JSON.stringify({ camera: JSON.parse(cameraBody(camera)), options: { ...options, label: options.label.trim() } }), signal, cache: 'no-store' }),
  discoverLive: async (camera: ParkingCamera, options: ParkingDiscoveryOptions, signal: AbortSignal,
    update: (value: ParkingDiscoveryUpdate) => void, frame: (value: ParkingFrame) => void) => {
    const response = await fetch(serviceUrl(path + '/discover/live'), { method: 'POST', signal, cache: 'no-store', redirect: 'error',
      headers: { ...serviceApiKeyHeaders(), 'Content-Type': 'application/json', Accept: 'multipart/x-mixed-replace' },
      body: JSON.stringify({ camera: JSON.parse(cameraBody(camera)), options: { ...options, label: options.label.trim() } }) })
    if (!response.ok) {
      const body = await response.json().catch(() => ({})) as { code?: string }
      throw new ApiError(response.status, 'Discovery unavailable', body.code)
    }
    let result: ParkingDiscoveryResult | undefined
    await readParkingFrames(response, value => { if (!signal.aborted) frame(value) }, value => {
      if (signal.aborted) return
      const message = value as { type: string; update?: ParkingDiscoveryUpdate; result?: ParkingDiscoveryResult; code?: string }
      if (message.type === 'error') throw new ApiError(503, 'Discovery unavailable', message.code)
      if (message.type === 'progress' && message.update) update(message.update)
      else if (message.type === 'result' && message.result) result = message.result
    })
    if (!result || signal.aborted) throw new ApiError(503, 'Discovery incomplete', 'parking_discovery_interrupted')
    return result
  },
  save: async (camera: ParkingCamera) => withCameraDefaults(await request<CameraResponse>(
    path + '/cameras' + (camera.revision ? '/' + encodeURIComponent(camera.id) : ''),
    { method: camera.revision ? 'PUT' : 'POST', body: cameraBody(camera) })),
  remove: (camera: ParkingCamera) => request<void>(path + '/cameras/' + encodeURIComponent(camera.id) +
    '?revision=' + encodeURIComponent(camera.revision), { method: 'DELETE' }),
}

export function parkingId() {
  return globalThis.crypto?.randomUUID?.() ?? Date.now().toString(36) + Math.random().toString(36).slice(2)
}

export function newParkingCamera(): ParkingCamera {
  return {
    id: parkingId(), name: '', sourceKind: 'rtsp', sharedCameraId: null,
    hasSourceUrl: false, sourceUrl: null, transport: 'tcp', model: '',
    intervalSeconds: 5, confidence: 0.3, ...cameraDefaults, spots: [], revision: 0,
  }
}
