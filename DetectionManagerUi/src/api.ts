import type { CameraSettings, CameraStatus, Capability, ClientSubscription, DetectionEvent, FaceDatabaseHealth, FaceIdentity, FaceSample, FaceSimilarityPair, InvocationDefinition, InvocationLog, LiveOverlaySnapshot, ModelInfo, PalmIdentity, PalmPersonSummary, PalmSample, PalmSimilarityPair, PersonPlate, ServiceStatus, SettingsResponse, TriggerDefinition, TriggerTestEvaluationResult, WebRtcAnswer, WebRtcOffer, WebRtcPreviewDemand } from './types'
import type { DatabaseMaintenanceResponse, DatabaseMaintenanceSettings, DatabaseMaintenanceStatus } from './databaseMaintenance'
export type EventHistoryFilters = { fromUtc?: string; toUtc?: string; recordKind?: string; scenario?: string; scenarioId?: string; triggerId?: string; taskId?: string }
export type EventDeletionRequest = EventHistoryFilters & { eventId?: string }
export type RejectedPlateDeletionRequest = { scope: 'all' } | { scope: 'range'; fromUtc: string; toUtc: string }
export type EventDeletionStatus = {
  id: string; state: 'Preparing' | 'Running' | 'Cancelling' | 'Cancelled' | 'Completed' | 'Failed';
  totalCount: number | null; processedCount: number; deletedCount: number; maximumSequence?: number | null; error?: string; httpStatus?: number; isFinished: boolean;
}
export function eventHistoryQuery(filters: EventHistoryFilters) {
  const params = new URLSearchParams()
  for (const key of ['fromUtc', 'toUtc', 'recordKind', 'scenario', 'scenarioId', 'triggerId', 'taskId'] as const) {
    if (filters[key]) params.set(key, filters[key])
  }
  return params.toString()
}
export class ApiError extends Error { constructor(public readonly status: number, message: string, public readonly code?: string) { super(message); this.name = 'ApiError' } }
const apiKey = import.meta.env.VITE_HSH_API_KEY as string | undefined
export function serviceApiKeyHeaders(): Record<string, string> | undefined {
  return apiKey ? { 'X-Hsh-Api-Key': apiKey } : undefined;
}
export const serviceUrl = (path: string) => `${(import.meta.env.VITE_HSH_API_BASE_URL as string | undefined)?.replace(/\/+$/, '') ?? ''}${path}`
export async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const headers = new Headers(init?.headers);
  if (init?.body && !(init.body instanceof FormData) && !headers.has('Content-Type')) headers.set('Content-Type', 'application/json');
  if (apiKey) headers.set('X-Hsh-Api-Key', apiKey);
  const response = await fetch(serviceUrl(path), { ...init, headers });
  if (!response.ok) {
    let message = `${response.status} ${response.statusText}`;
    let code: string | undefined;
    try {
      const payload = await response.json() as { message?: string; error?: string; code?: string };
      message = payload.message ?? payload.error ?? message;
      code = payload.code;
    } catch { /* status is enough */ }
    throw new ApiError(response.status, message, code);
  }
  if (response.status === 204) return undefined as T;
  const body = await response.text();
  return body.trim() ? JSON.parse(body) as T : undefined as T;
}
async function loadImage(url: string, options?: { signal: AbortSignal; redirect: RequestRedirect }) {
  const response = await fetch(url, { headers: serviceApiKeyHeaders(), ...options });
  if (!response.ok) throw new Error(`${response.status} ${response.statusText}`);
  return URL.createObjectURL(await response.blob());
}

export function rejectedArtifactPath(eventId: string, artifactId: string, downloadUrl: string) {
  if (![eventId, artifactId].every(id => id.length > 0 && id !== '.' && id !== '..')) return undefined;
  const path = `/api/v1/rejected-plates/${encodeURIComponent(eventId)}/artifacts/${encodeURIComponent(artifactId)}`;
  return path === downloadUrl ? path : undefined;
}

export const api = {
  databaseMaintenance: () => request<DatabaseMaintenanceResponse>('/api/v1/database-maintenance', { signal: AbortSignal.timeout(10_000) }),
  saveDatabaseMaintenance: (revision: number, settings: DatabaseMaintenanceSettings) => request<{ revision: number }>('/api/v1/database-maintenance', { method: 'PUT', body: JSON.stringify({ revision, settings }), signal: AbortSignal.timeout(10_000) }),
  runDatabaseMaintenance: () => request<DatabaseMaintenanceStatus>('/api/v1/database-maintenance/run', { method: 'POST', signal: AbortSignal.timeout(10_000) }),
  cancelDatabaseMaintenance: () => request<DatabaseMaintenanceStatus>('/api/v1/database-maintenance/cancel', { method: 'POST', signal: AbortSignal.timeout(10_000) }),
  startEventDeletion: (selection: EventDeletionRequest, operationId: string) => request<EventDeletionStatus>('/api/v1/event-deletions', { method: 'POST', body: JSON.stringify({ ...selection, operationId }), signal: AbortSignal.timeout(10_000) }),
  startRejectedPlateDeletion: (selection: RejectedPlateDeletionRequest, operationId: string) => request<EventDeletionStatus>('/api/v1/rejected-plates/deletions', { method: 'POST', body: JSON.stringify({ ...selection, operationId }), signal: AbortSignal.timeout(10_000) }),
  eventDeletion: (id: string) => request<EventDeletionStatus>(`/api/v1/event-deletions/${encodeURIComponent(id)}`, { signal: AbortSignal.timeout(10_000) }),
  cancelEventDeletion: (id: string) => request<EventDeletionStatus>(`/api/v1/event-deletions/${encodeURIComponent(id)}/cancel`, { method: 'POST', signal: AbortSignal.timeout(10_000) }),
  deletePeople: (personIds: string[]) => request<{ deletedCount: number }>('/api/v1/face/people/bulk-delete', { method: 'POST', body: JSON.stringify({ personIds }) }),
  palmPeopleSummary: () => request<PalmPersonSummary[]>('/api/v1/palm/people/summary'), palmPeople: () => request<PalmIdentity[]>('/api/v1/palm/people'),
  status: () => request<ServiceStatus>('/api/v1/service/status'), capabilities: () => request<Capability[]>('/api/v1/service/capabilities'), models: () => request<ModelInfo[]>('/api/v1/service/models'), settings: () => request<SettingsResponse>('/api/v1/settings'), saveSettings: (body: { revision: number; detection?: SettingsResponse['detection']; service?: SettingsResponse['service'] }) => request<{ revision: number }>('/api/v1/settings', { method: 'PUT', body: JSON.stringify(body) }), reload: () => request<void>('/api/v1/service/reload', { method: 'POST' }),
  cameras: () => request<CameraStatus[]>('/api/v1/cameras'), camera: (id: string) => request<CameraSettings>(`/api/v1/cameras/${encodeURIComponent(id)}`), saveCamera: (camera: CameraSettings) => request<CameraSettings>(`/api/v1/cameras/${encodeURIComponent(camera.id)}`, { method: 'PUT', body: JSON.stringify(camera) }), createCamera: (camera: Partial<CameraSettings>) => request<CameraSettings>('/api/v1/cameras', { method: 'POST', body: JSON.stringify(camera) }), deleteCamera: (id: string) => request<void>(`/api/v1/cameras/${encodeURIComponent(id)}`, { method: 'DELETE' }), cameraAction: (id: string, action: 'start' | 'stop' | 'restart') => request<void>(`/api/v1/cameras/${encodeURIComponent(id)}/${action}`, { method: 'POST' }), snapshotUrl: (id: string) => serviceUrl(`/api/v1/streams/${encodeURIComponent(id)}/snapshot?ts=${Date.now()}`), overlay: (id: string) => request<LiveOverlaySnapshot>(`/api/v1/streams/${encodeURIComponent(id)}/overlay?ts=${Date.now()}`),
  people: () => request<FaceIdentity[]>('/api/v1/face/people'), createPerson: (name: string) => request<FaceIdentity>('/api/v1/face/people', { method: 'POST', body: JSON.stringify({ name }) }), renamePerson: (id: string, name: string) => request<void>(`/api/v1/face/people/${id}`, { method: 'PATCH', body: JSON.stringify({ name }) }), deletePerson: (id: string) => request<void>(`/api/v1/face/people/${id}`, { method: 'DELETE' }), samples: (personId: string) => request<FaceSample[]>(`/api/v1/face/people/${personId}/samples`), uploadSample: (personId: string, file: File) => { const form = new FormData(); form.append('file', file); return request<FaceSample>(`/api/v1/face/people/${personId}/samples`, { method: 'POST', body: form }) }, deleteSample: (id: string) => request<void>(`/api/v1/face/samples/${id}`, { method: 'DELETE' }), moveSample: (id: string, targetPersonId: string) => request<void>(`/api/v1/face/samples/${id}/move`, { method: 'POST', body: JSON.stringify({ targetPersonId }) }), mergePeople: (target: string, source: string) => request<void>(`/api/v1/face/people/${target}/merge/${source}`, { method: 'POST' }), sampleImageUrl: (id: string) => serviceUrl(`/api/v1/face/samples/${id}/image`), palmSamples: (personId: string) => request<PalmSample[]>(`/api/v1/palm/people/${personId}/samples`), uploadPalmSample: (personId: string, file: File) => { const form = new FormData(); form.append('file', file); form.append('personId', personId); return request<PalmSample>('/api/v1/palm/samples', { method: 'POST', body: form }) }, deletePalmSample: (id: string) => request<void>(`/api/v1/palm/samples/${id}`, { method: 'DELETE' }), movePalmSample: (id: string, targetPersonId: string) => request<void>(`/api/v1/palm/samples/${id}/move`, { method: 'POST', body: JSON.stringify({ targetPersonId }) }), palmSampleImageUrl: (id: string) => serviceUrl(`/api/v1/palm/samples/${id}/image`), personPlates: (personId: string) => request<PersonPlate[]>(`/api/v1/identity/people/${personId}/plates`), addPersonPlate: (personId: string, body: { plateText: string; isPrimary: boolean; notes: string }) => request<PersonPlate>(`/api/v1/identity/people/${personId}/plates`, { method: 'POST', body: JSON.stringify(body) }), deletePersonPlate: (id: string) => request<void>(`/api/v1/identity/plates/${id}`, { method: 'DELETE' }), loadImage, similar: (minimumSimilarity: number, onlyDifferentPeople: boolean) => request<FaceSimilarityPair[]>(`/api/v1/face/similar?minimumSimilarity=${minimumSimilarity}&onlyDifferentPeople=${onlyDifferentPeople}`), faceHealth: () => request<FaceDatabaseHealth>('/api/v1/face/database/health'), backupFaceDb: () => request<{ path: string; sizeBytes: number }>('/api/v1/face/database/backup'),
  invocations: () => request<{ revision: number; items: InvocationDefinition[] }>('/api/v1/invocations'), createInvocation: (value: InvocationDefinition) => request<InvocationDefinition>('/api/v1/invocations', { method: 'POST', body: JSON.stringify(value) }), updateInvocation: (value: InvocationDefinition) => request<InvocationDefinition>(`/api/v1/invocations/${encodeURIComponent(value.id)}`, { method: 'PATCH', body: JSON.stringify(value) }), deleteInvocation: (id: string) => request<void>(`/api/v1/invocations/${encodeURIComponent(id)}`, { method: 'DELETE' }), testInvocation: (id: string) => request<{ latestEventId: string; latestSequence: number; result: { success: boolean; invocationId: string; invocationName: string; method: string; target: string; responseStatusCode?: number; responseBody?: string; error?: string; requestPayload?: string } }>(`/api/v1/invocations/${encodeURIComponent(id)}/test`, { method: 'POST' }), invocationLogs: (invocationId?: string, limit = 200) => request<InvocationLog[]>(`/api/v1/invocations/logs?limit=${Math.max(1, Math.min(1000, limit))}${invocationId ? `&invocationId=${encodeURIComponent(invocationId)}` : ''}`), retryInvocationJob: (jobId: number) => request<void>(`/api/v1/invocations/jobs/${jobId}/retry`, { method: 'POST' }),
  palmSimilar: (minimumSimilarity: number, onlyDifferentPeople: boolean) => request<PalmSimilarityPair[]>(`/api/v1/palm/similar?minimumSimilarity=${minimumSimilarity}&onlyDifferentPeople=${onlyDifferentPeople}`),
  events: (query = '', subscription?: ClientSubscription, limit = 200) => {
    const filter = subscription?.profiles?.length ? `&clientProfiles=${encodeURIComponent(JSON.stringify(subscription.profiles))}` : ''
    return request<DetectionEvent[]>(`/api/v1/events?limit=${Math.max(1, Math.min(2000, limit))}${query}${filter}`)
  }, event: (id: string) => request<DetectionEvent>(`/api/v1/events/${id}`),
  rejectedPlates: (limit: number, beforeSequence?: number, signal?: AbortSignal) =>
    request<DetectionEvent[]>(`/api/v1/rejected-plates?limit=${Math.max(1, Math.min(200, limit))}${beforeSequence === undefined ? '' : `&beforeSequence=${beforeSequence}`}`, { signal }),
  rejectedPlate: (id: string, signal?: AbortSignal) => request<DetectionEvent>(`/api/v1/rejected-plates/${encodeURIComponent(id)}`, { signal }),
  deleteRejectedPlate: (id: string) => request<void>(`/api/v1/rejected-plates/${encodeURIComponent(id)}`, { method: 'DELETE' }),
  deleteEvents: (selection: EventDeletionRequest) => {
    if (selection.eventId) return request<{ deletedCount: number }>(`/api/v1/events/${encodeURIComponent(selection.eventId)}`, { method: 'DELETE' })
    const query = eventHistoryQuery(selection)
    return request<{ deletedCount: number }>(`/api/v1/events${query ? `?${query}` : ''}`, { method: 'DELETE' })
  },
  triggers: () => request<{ revision: number; items: TriggerDefinition[] }>('/api/v1/triggers'), createTrigger: (trigger: TriggerDefinition) => request<TriggerDefinition>('/api/v1/triggers', { method: 'POST', body: JSON.stringify(trigger) }), updateTrigger: (trigger: TriggerDefinition) => request<TriggerDefinition>(`/api/v1/triggers/${trigger.id}`, { method: 'PATCH', body: JSON.stringify(trigger) }), deleteTrigger: (id: string) => request<void>(`/api/v1/triggers/${encodeURIComponent(id)}`, { method: 'DELETE' }), testTrigger: (id: string, trigger: TriggerDefinition) => request<{ triggerId: string; triggerName: string; dryRun: boolean; result: TriggerTestEvaluationResult }>(`/api/v1/triggers/${encodeURIComponent(id)}/test`, { method: 'POST', body: JSON.stringify(trigger) }),
  webRtcOffer: (cameraId: string, body: WebRtcOffer, signal?: AbortSignal) => request<WebRtcAnswer>(`/api/v1/streams/${encodeURIComponent(cameraId)}/webrtc/offer`, { method: 'POST', body: JSON.stringify(body), signal }),
  updateWebRtc: (sessionId: string, body: WebRtcPreviewDemand, signal?: AbortSignal) => request<void>(`/api/v1/streams/webrtc/${encodeURIComponent(sessionId)}`, { method: 'PATCH', body: JSON.stringify(body), signal }),
  closeWebRtc: (sessionId: string) => request<void>(`/api/v1/streams/webrtc/${encodeURIComponent(sessionId)}`, { method: 'DELETE', keepalive: true }),
  whep: (cameraId: string, viewerId: string, method: 'POST' | 'PATCH' | 'DELETE', sdp?: string) => {
    const headers = new Headers({ Accept: 'application/sdp' });
    if (apiKey) headers.set('X-Hsh-Api-Key', apiKey);
    if (sdp !== undefined) headers.set('Content-Type', method === 'PATCH' ? 'application/trickle-ice-sdpfrag' : 'application/sdp');
    return fetch(serviceUrl(`/api/v1/streams/${encodeURIComponent(cameraId)}/webrtc/whep/${encodeURIComponent(viewerId)}`), { method, headers, body: sdp });
  },
}
