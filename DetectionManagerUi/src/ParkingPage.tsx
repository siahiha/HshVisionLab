import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type Dispatch, type ReactNode, type SetStateAction } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Camera, History, MapPinPlus, Pencil, Plus, RefreshCw, Save, Trash2, X } from 'lucide-react'
import { ActionBar } from './ActionBar'
import { useConfirmDelete } from './DeleteConfirmation'
import { useLanguage } from './i18n'
import { ApiError } from './api'
import { CameraConnectionInputs, CameraSourceOptions, CameraTestFrame, isNetworkSource } from './CameraSourceFields'
import { CameraPropertyFields, validReconnectDelay } from './CameraPropertyFields'
import { newParkingCamera, parkingApi, parkingDisplayStates, parkingId, parkingKeys, type ParkingCamera, type ParkingSample, type ParkingSpot, type SourceKind } from './parking'
import { ParkingMap, SpotNameEditor, spotStatusText, stateText, type ParkingText } from './ParkingMap'
import { ParkingHistory } from './ParkingHistory'
import type { LiveImageHandle } from './useParkingLiveImage'
import './parking.css'

type Editor = {
  camera: ParkingCamera; sample: ParkingSample | null; settings: boolean; placing: boolean;
  spotId: string | null; originalSpot: ParkingSpot | null;
  tab: 'camera' | 'processing'; sourceDrafts: Partial<Record<SourceKind, string | null>>;
}
type Setter<T> = Dispatch<SetStateAction<T>>
type ParkingSession = {
  id: string | null; setId: Setter<string | null>; editor: Editor | null; setEditor: Setter<Editor | null>;
  busy: boolean; setBusy: Setter<boolean>
}
const Context = createContext<ParkingSession | null>(null)
const maxConfirmations = 2_147_483_647
const validConfirmations = (n: number) => Number.isInteger(n) && n >= 1 && n <= maxConfirmations

// Keep unsaved points and the frozen editing image in memory across page navigation.
export function ParkingSessionProvider({ children }: { children: ReactNode }) {
  const [id, setId] = useState<string | null>(null)
  const [editor, setEditor] = useState<Editor | null>(null)
  const [busy, setBusy] = useState(false)
  return <Context.Provider value={{ id, setId, editor, setEditor, busy, setBusy }}>{children}</Context.Provider>
}

function errorText(error: unknown, t: ParkingText) {
  const code = error instanceof ApiError ? error.code : error
  switch (code) {
    case 'parking_conflict': return t('تنظیمات دوربین تغییر کرده است. ویرایش را ببندید و دوباره باز کنید.', 'Camera settings changed. Close the editor and reopen it.')
    case 'invalid_name': return t('نام دوربین را وارد کنید.', 'Enter a camera name.')
    case 'invalid_source_kind':
    case 'invalid_source': return t('یک منبع تصویر معتبر انتخاب کنید.', 'Choose a valid camera source.')
    case 'invalid_reconnect_delay': return t('زمان اتصال مجدد باید بین ۱ تا ۱۲۰ ثانیه باشد.', 'Reconnect delay must be 1–120 seconds.')
    case 'shared_camera_not_found': return t('یک دوربین موجود انتخاب کنید.', 'Choose an existing camera.')
    case 'invalid_transport': return t('پروتکل انتقال معتبر نیست.', 'Invalid transport.')
    case 'model_unavailable': return t('مدل تشخیص در دسترس نیست.', 'Detection model unavailable.')
    case 'invalid_input_size': return t('اندازهٔ ورودی برای مدل انتخاب‌شده معتبر نیست.', 'Invalid input size for the selected model.')
    case 'invalid_target_type': return t('نوع رصد معتبر نیست.', 'Invalid monitoring type.')
    case 'invalid_interval': return t('فاصلهٔ بررسی باید بین ۱ تا ۳۶۰۰ ثانیه باشد.', 'The sampling interval must be 1–3600 seconds.')
    case 'invalid_occupied_confirmations': return t('تعداد بررسی برای پُر شدن باید عددی صحیح بین ۱ و ۲٬۱۴۷٬۴۸۳٬۶۴۷ باشد.', 'Checks to confirm occupied must be a whole number from 1 to 2,147,483,647.')
    case 'invalid_empty_confirmations': return t('تعداد بررسی برای خالی شدن باید عددی صحیح بین ۱ و ۲٬۱۴۷٬۴۸۳٬۶۴۷ باشد.', 'Checks to confirm empty must be a whole number from 1 to 2,147,483,647.')
    case 'invalid_ambiguity_timeout': return t('مهلت ابهام باید عددی صحیح بین ۰ تا ۳۶۰۰ ثانیه باشد.', 'Ambiguity timeout must be a whole number from 0 to 3600 seconds.')
    case 'invalid_confidence': return t('حداقل اطمینان باید بین ۰٫۰۱ تا ۱ باشد.', 'Confidence must be between 0.01 and 1.')
    case 'invalid_spot': return t('برای هر جایگاه یک نام وارد کنید.', 'Enter a name for each spot.')
    case 'duplicate_spot': return t('نام جایگاه‌ها باید متفاوت باشد.', 'Use a distinct name for each spot.')
    case 'duplicate_camera_id': return t('این دوربین قبلاً ثبت شده است.', 'This camera already exists.')
    case 'camera_not_found': return t('دوربین حذف شده است.', 'The camera has been removed.')
    case 'parking_unavailable': return t('تصویر دوربین در دسترس نیست.', 'Camera image unavailable.')
    default: return t('عملیات انجام نشد. دوباره تلاش کنید.', 'Operation failed. Please try again.')
  }
}

function validSource(camera: ParkingCamera) {
  if (camera.sourceKind === 'shared') return Boolean(camera.sharedCameraId)
  const value = camera.sourceUrl?.trim()
  if (camera.sourceKind === 'usb') return /^(usb:[a-f\d]{64}|\d+)$/i.test(value ?? '')
  if (!value) return camera.hasSourceUrl
  if (camera.sourceKind === 'rtsp') return isNetworkSource(value)
  try { const uri = new URL(value); return ['http:', 'https:'].includes(uri.protocol) && Boolean(uri.hostname) }
  catch { return false }
}

export function ParkingPage() {
  const { language } = useLanguage()
  const t: ParkingText = (fa, en) => language === 'fa' ? fa : en
  const dir = language === 'fa' ? 'rtl' : 'ltr'
  const locale = language === 'fa' ? 'fa-IR' : 'en'
  const count = (n: number) => n.toLocaleString(locale)
  const { id, setId, editor, setEditor, busy, setBusy } = useContext(Context)!
  const confirmDelete = useConfirmDelete()
  const client = useQueryClient()
  const [error, setError] = useState<unknown>(null)
  const [capturing, setCapturing] = useState(false)
  const [historyOpen, setHistoryOpen] = useState(false)
  const previewRequest = useRef<AbortController | null>(null)
  const liveImage = useRef<LiveImageHandle | null>(null)
  const nameInput = useRef<HTMLInputElement>(null)
  const list = useQuery({ queryKey: parkingKeys.cameras, queryFn: ({ signal }) => parkingApi.cameras(signal) })
  const options = useQuery({ queryKey: parkingKeys.options, queryFn: ({ signal }) => parkingApi.options(signal) })
  const rows = list.data ?? []
  const selected = rows.find(row => row.id === id) ?? rows[0]
  const draft = editor?.camera
  const inputSizes = options.data?.modelInputSizes?.[draft?.model ?? ''] ?? []
  const shown = draft ?? selected
  const person = shown?.targetType === 'person'
  const modelLabel = person ? t('مدل تشخیص انسان', 'Person detection model') : t('مدل تشخیص خودرو', 'Vehicle detection model')
  const monitor = editor || historyOpen ? undefined : selected
  const liveMonitor = monitor?.enabled ? monitor : undefined
  const cameraTab = editor?.settings && editor.tab === 'camera'
  // A visit starts from its own database snapshot even when the worker or another viewer is already running.
  const visit = useMemo(() => parkingId(), [monitor?.id, monitor?.revision])
  const sampleKey = ['parking', 'sample', monitor?.id, monitor?.revision, visit]
  const initial = useQuery({
    queryKey: ['parking', 'checkpoints', monitor?.id, monitor?.revision, visit], enabled: !!monitor,
    queryFn: ({ signal }) => parkingApi.checkpoints(monitor!, signal),
    staleTime: Infinity, gcTime: 0, retry: false,
  })
  const observation = useQuery({
    queryKey: sampleKey, enabled: !!liveMonitor?.model && initial.isFetched,
    queryFn: ({ signal }) => parkingApi.sample(monitor!, client.getQueryData<ParkingSample>(sampleKey) ?? initial.data, signal,
      liveImage.current?.id !== monitor!.id || liveImage.current?.revision !== monitor!.revision),
    refetchInterval: query => query.state.data?.status === 'ok' && !query.state.error
      ? Math.min(monitor?.intervalSeconds ?? 5, Math.max(1, monitor?.ambiguityTimeoutSeconds ?? 30)) * 1000 : 2500,
    gcTime: 0, retry: false,
  })
  useEffect(() => {
    if (observation.error instanceof ApiError && (observation.error.status === 404 || observation.error.status === 409)) {
      void client.invalidateQueries({ queryKey: parkingKeys.cameras })
    }
  }, [observation.error, client])
  const sample = editor ? editor.sample : observation.data ?? initial.data
  const sampleOk = sample?.status === 'ok' && (!!editor || !observation.isError)
  const loadingStates = !!monitor && !sample && (initial.isPending || observation.isPending)
  const states = parkingDisplayStates(editor ? null : sample, observation.isError)
  const selectedSpot = draft?.spots.find(spot => spot.id === editor?.spotId)
  const clearPreview = useCallback(() => {
    previewRequest.current?.abort()
    previewRequest.current = null
    setCapturing(false)
  }, [])
  useEffect(() => () => { previewRequest.current?.abort() }, [])

  const preview = async (camera: ParkingCamera) => {
    clearPreview()
    const controller = new AbortController()
    previewRequest.current = controller
    setCapturing(true)
    setError(null)
    try {
      const next = await parkingApi.preview(camera, controller.signal)
      if (controller.signal.aborted) return
      if (!next.jpeg) { setError('parking_unavailable'); return }
      setEditor(current => current?.camera.id === camera.id ? { ...current, sample: next } : current)
    } catch (reason) { if (!controller.signal.aborted) setError(reason) }
    finally { if (previewRequest.current === controller) { previewRequest.current = null; setCapturing(false) } }
  }
  const open = (camera: ParkingCamera, settings: boolean, placing = false, spotId: string | null = null) => {
    setError(null)
    setHistoryOpen(false)
    const current = liveImage.current
    const frozen: ParkingSample | undefined = current?.id === camera.id && current.revision === camera.revision
      ? { ...current.freeze(), status: 'unknown', lastSuccessUtc: null, boxes: [], spots: [] }
      : camera.revision ? observation.data : undefined
    setEditor({ camera: structuredClone(camera), sample: frozen?.jpeg ? frozen : null, spotId, settings, placing,
      tab: settings ? 'camera' : 'processing', sourceDrafts: {},
      originalSpot: camera.spots.find(spot => spot.id === spotId) ?? null })
    if (!settings && !frozen?.jpeg && validSource(camera) && camera.model) void preview(camera)
  }
  const edit = (values: Partial<ParkingCamera>, invalidatesImage = false) => {
    setError(null)
    if (invalidatesImage) clearPreview()
    setEditor(current => current && ({ ...current, ...(invalidatesImage ? { sample: null, placing: false } : {}),
      camera: { ...current.camera, ...values } }))
  }
  const selectSourceKind = (sourceKind: SourceKind) => {
    clearPreview(); setError(null)
    setEditor(current => {
      if (!current) return current
      const { camera } = current
      const saved = rows.find(row => row.id === camera.id && row.sourceKind === sourceKind)
      const sourceDrafts = { ...current.sourceDrafts, [camera.sourceKind]: camera.sourceUrl }
      const sourceUrl = sourceKind in sourceDrafts ? sourceDrafts[sourceKind] ?? null : saved?.sourceUrl ?? null
      return { ...current, sourceDrafts, sample: null, placing: false, camera: { ...camera, sourceKind, sourceUrl,
        hasSourceUrl: saved?.hasSourceUrl ?? false } }
    })
  }
  const changeTab = (tab: Editor['tab']) => {
    if (!editor || tab === editor.tab) return
    clearPreview(); setError(null)
    setEditor(current => current && ({ ...current, tab }))
    if (tab === 'processing' && !editor.sample?.jpeg && validSource(editor.camera) && editor.camera.model)
      void preview(editor.camera)
  }
  const validSelectedName = () => {
    if (!selectedSpot || !draft) return true
    const name = selectedSpot.name.trim().toLowerCase()
    const code = !name ? 'invalid_spot' : draft.spots.some(s => s.id !== selectedSpot.id && s.name.trim().toLowerCase() === name) ? 'duplicate_spot' : null
    if (!code) return true
    setError(code)
    nameInput.current?.focus()
    return false
  }
  const defineSpots = () => {
    if (busy) return
    if (!editor) { if (selected) open(selected, false, true); return }
    if (!validSelectedName()) return
    setError(null)
    setEditor({ ...editor, placing: !editor.placing, spotId: null, originalSpot: null })
    if (!editor.placing && !editor.sample?.jpeg && !capturing) void preview(editor.camera)
  }
  const selectSpot = (spotId: string) => {
    if (busy) return false
    if (spotId !== editor?.spotId && !validSelectedName()) return false
    setError(null)
    if (!editor) { if (!selected) return false; open(selected, false, false, spotId) }
    else if (editor.spotId !== spotId) setEditor(current => current && ({ ...current, spotId,
      originalSpot: current.camera.spots.find(s => s.id === spotId) ?? null }))
    return true
  }
  const finishSpot = () => {
    if (!validSelectedName()) return false
    setError(null)
    setEditor(current => current && ({ ...current, spotId: null, originalSpot: null }))
    return true
  }
  const cancelSpot = () => {
    setError(null)
    setEditor(current => {
      if (!current?.spotId) return current
      const spots = current.camera.spots.flatMap(s => s.id === current.spotId ? (current.originalSpot ? [current.originalSpot] : []) : [s])
      return { ...current, spotId: null, originalSpot: null, camera: { ...current.camera, spots } }
    })
  }
  const addSpot = (x: number, y: number) => {
    if (!editor?.placing || busy || !validSelectedName()) return
    const spot = { id: parkingId(), name: '', x, y }
    setEditor(current => current && ({ ...current, spotId: spot.id, originalSpot: null,
      camera: { ...current.camera, spots: [...current.camera.spots, spot] } }))
    setError(null)
  }
  const changeSpot = (spotId: string, values: { x?: number; y?: number; name?: string }) => {
    setError(null)
    setEditor(current => current && ({ ...current, camera: { ...current.camera,
      spots: current.camera.spots.map(spot => spot.id === spotId ? { ...spot, ...values } : spot) } }))
  }
  const deleteSpot = async () => {
    if (!selectedSpot || busy) return
    const label = selectedSpot.name || t('جایگاه جدید', 'New spot')
    if (!await confirmDelete(t('جایگاه «' + label + '» حذف شود؟', 'Delete spot “' + label + '”?'))) return
    setError(null)
    setEditor(current => current && ({ ...current, spotId: null, originalSpot: null, camera: { ...current.camera,
      spots: current.camera.spots.filter(spot => spot.id !== selectedSpot.id) } }))
  }
  const save = async () => {
    if (!draft || busy) return
    if (!validSelectedName()) { setEditor(current => current && ({ ...current, tab: 'processing' })); return }
    let validation: string | null = null
    if (!draft.name.trim()) validation = 'invalid_name'
    else if (draft.sourceKind === 'shared' && !draft.sharedCameraId) validation = 'shared_camera_not_found'
    else if (!validSource(draft)) validation = 'invalid_source'
    else if (!validReconnectDelay(draft.reconnectDelaySec)) validation = 'invalid_reconnect_delay'
    else if ((draft.model || draft.spots.length) && !options.data?.models.includes(draft.model)) validation = 'model_unavailable'
    else if (draft.inputSize !== 0 && !inputSizes.includes(draft.inputSize)) validation = 'invalid_input_size'
    else if (!Number.isInteger(draft.intervalSeconds) || draft.intervalSeconds < 1 || draft.intervalSeconds > 3600) validation = 'invalid_interval'
    else if (!validConfirmations(draft.occupiedConfirmations)) validation = 'invalid_occupied_confirmations'
    else if (!validConfirmations(draft.emptyConfirmations)) validation = 'invalid_empty_confirmations'
    else if (!Number.isInteger(draft.ambiguityTimeoutSeconds) || draft.ambiguityTimeoutSeconds < 0 || draft.ambiguityTimeoutSeconds > 3600) validation = 'invalid_ambiguity_timeout'
    else if (!(draft.confidence >= .01 && draft.confidence <= 1)) validation = 'invalid_confidence'
    else if (draft.spots.some(spot => !spot.name.trim())) validation = 'invalid_spot'
    else if (new Set(draft.spots.map(spot => spot.name.trim().toLowerCase())).size !== draft.spots.length) validation = 'duplicate_spot'
    if (validation) {
      const tab = ['invalid_name', 'shared_camera_not_found', 'invalid_source', 'invalid_reconnect_delay'].includes(validation) ? 'camera' : 'processing'
      setEditor(current => current && ({ ...current, tab,
        settings: current.settings || validation !== 'invalid_spot' && validation !== 'duplicate_spot' }))
      if (validation === 'invalid_spot' || validation === 'duplicate_spot') {
        const invalid = draft.spots.find((s, i, all) => !s.name.trim() ||
          all.some((other, j) => i !== j && s.name.trim().toLowerCase() === other.name.trim().toLowerCase()))
        if (invalid) {
          setEditor(current => current && ({ ...current, spotId: invalid.id,
            originalSpot: current.spotId === invalid.id ? current.originalSpot : invalid }))
          nameInput.current?.focus()
        }
      }
      setError(validation); return
    }
    clearPreview()
    setBusy(true); setError(null)
    try {
      const result = await parkingApi.save(draft)
      client.setQueryData<ParkingCamera[]>(parkingKeys.cameras, old => [...(old ?? []).filter(row => row.id !== result.id), result])
      setId(result.id); setEditor(null)
      void client.invalidateQueries({ queryKey: parkingKeys.cameras })
    } catch (reason) { setError(reason); void client.invalidateQueries({ queryKey: parkingKeys.cameras }) }
    finally { setBusy(false) }
  }
  const deleteCamera = async () => {
    if (!selected || editor || busy) return
    const label = selected.name + ' (' + count(selected.spots.length) + ' ' + t('جایگاه', 'spots') + ')'
    if (!await confirmDelete(t('دوربین «' + label + '» حذف شود؟', 'Delete camera “' + label + '”?'))) return
    setBusy(true); setError(null)
    try {
      await parkingApi.remove(selected)
      client.setQueryData<ParkingCamera[]>(parkingKeys.cameras, old => old?.filter(row => row.id !== selected.id))
      setId(null)
    } catch (reason) { setError(reason) }
    finally { setBusy(false); void client.invalidateQueries({ queryKey: parkingKeys.cameras }) }
  }
  const stamp = sample?.capturedAtUtc ?? sample?.lastSuccessUtc
  const formattedStamp = stamp ? new Date(stamp).toLocaleString(locale) : null
  const cameraSourceReady = !!shown && validSource(shown)
  const nameError = error === 'invalid_spot' || error === 'duplicate_spot' ? errorText(error, t) : undefined
  const spotForm = selectedSpot && <SpotNameEditor key={selectedSpot.id} t={t} dir={dir} inputRef={nameInput} name={selectedSpot.name}
    error={nameError} busy={busy} onChange={name => changeSpot(selectedSpot.id, { name })} onDone={finishSpot} onCancel={cancelSpot} onDelete={deleteSpot} />
  return <div className="parking-layout" translate="no">
    <aside className="panel parking-cameras" dir={dir}>
      <header className="parking-list-head">
        <h2>{t('دوربین‌ها', 'Cameras')}</h2>
      </header>
      <div className="parking-camera-list">
        {rows.map(row => <button key={row.id} type="button" className={'parking-camera' + (shown?.id === row.id ? ' active' : '')}
          aria-pressed={shown?.id === row.id} disabled={!!editor || busy} onClick={() => { setId(row.id); setError(null) }}>
          <Camera size={20} aria-hidden="true" /><span><b dir="auto">{row.name}</b><small>{count(row.spots.length)} {row.targetType === 'person' ? t('جایگاه', 'spots') : t('جای پارک', 'parking spots')}</small></span>
        </button>)}
        {!rows.length && <div className="parking-empty">{list.isLoading ? t('در حال دریافت', 'Loading') : list.isError ? t('فهرست دوربین‌ها در دسترس نیست', 'Camera list unavailable') : t('دوربین پارکینگ ثبت نشده است', 'No parking cameras')}</div>}
      </div>
      {options.isError && <p className="parking-error" role="alert">{t('تنظیمات دوربین‌ها در دسترس نیست.', 'Camera options unavailable.')}</p>}
    </aside>
    <section className="panel parking-main" dir={dir}>
      {shown && <header className="parking-head"><div><h2 dir="auto">{editor?.settings ? (draft?.revision ? t('ویرایش دوربین', 'Edit camera') : t('دوربین جدید', 'New camera')) : shown.name}</h2>
        {!cameraTab && !historyOpen && formattedStamp && <time dateTime={stamp!}>{editor ? t('زمان تصویر', 'Image time') : t('آخرین بررسی', 'Last check')} · {formattedStamp}</time>}</div>
        <div className="parking-image-actions">
        {!editor && <button type="button" className="button" onClick={() => { setHistoryOpen(!historyOpen); setError(null) }}>
          {historyOpen ? <Camera /> : <History />}{historyOpen ? t('رصد زنده', 'Live view') : t('تاریخچهٔ جایگاه‌ها', 'Spot history')}</button>}
        {!cameraTab && !historyOpen && <button type="button" className="button primary parking-define" aria-pressed={editor?.placing ?? false}
          disabled={busy || !shown.model || (!sample?.jpeg && !cameraSourceReady)} onClick={defineSpots}>
          <MapPinPlus />{person ? t('تعریف جایگاه', 'Define spots') : t('تعریف جای پارک', 'Define parking spots')}</button>}
        {editor && !cameraTab && <button type="button" className="button" disabled={busy || capturing || !cameraSourceReady || !draft?.model}
          onClick={() => void preview(draft!)}><RefreshCw className={capturing ? 'spin' : ''} />{t('تازه‌سازی تصویر', 'Refresh image')}</button>}
        </div>
      </header>}
      {draft && editor.settings && <>
        <div className="parking-editor-tabs" role="group" aria-label={t('تنظیمات دوربین', 'Camera settings')}>
          <button type="button" aria-pressed={cameraTab} disabled={busy} onClick={() => changeTab('camera')}>{t('مشخصات دوربین', 'Camera properties')}</button>
          <button type="button" aria-pressed={!cameraTab} disabled={busy} onClick={() => changeTab('processing')}>{t('پردازش‌ها', 'Processing')}</button>
        </div>
        <fieldset className="parking-fields" disabled={busy} hidden={!cameraTab}>
        <CameraPropertyFields name={draft.name} cameraCode={draft.cameraCode} enabled={draft.enabled} reconnectDelaySec={draft.reconnectDelaySec}
          onName={name => edit({ name })} onCameraCode={cameraCode => edit({ cameraCode })} onEnabled={enabled => edit({ enabled })}
          onReconnectDelay={reconnectDelaySec => edit({ reconnectDelaySec })} />
        <div className="camera-source-fields">
        <label className="field">{t('نوع منبع', 'Source type')}<select aria-label={t('نوع منبع', 'Source type')}
          value={draft.sourceKind === 'rtsp' ? 'network' : draft.sourceKind} onChange={e => selectSourceKind(
            e.target.value === 'network' ? 'rtsp' : e.target.value as SourceKind)}>
          <CameraSourceOptions />
          <option value="shared">{t('دوربین موجود', 'Existing camera')}</option><option value="snapshot">{t('عکس تکی', 'Snapshot')}</option>
        </select></label>
        {draft.sourceKind === 'shared' && <label className="field">{t('دوربین موجود', 'Existing camera')}<select aria-label={t('دوربین موجود', 'Existing camera')} value={draft.sharedCameraId ?? ''} onChange={e => {
          const shared = options.data?.sharedCameras.find(row => row.id === e.target.value)
          const old = options.data?.sharedCameras.find(row => row.id === draft.sharedCameraId)
          edit({ sharedCameraId: shared?.id ?? null, name: !draft.name.trim() || draft.name === old?.name ? shared?.name ?? '' : draft.name }, true)
        }}><option value="">{t('انتخاب دوربین', 'Select camera')}</option>{options.data?.sharedCameras.map(row => <option value={row.id} key={row.id}>{row.name}</option>)}</select></label>}
        {draft.sourceKind === 'snapshot' && <label className="field wide">{t('نشانی عکس', 'Snapshot URL')}<input type="password" dir="ltr" autoComplete="new-password" spellCheck={false}
            placeholder={draft.hasSourceUrl ? t('نشانی ذخیره شده است', 'Saved source URL') : 'http(s)://'}
            value={draft.sourceUrl ?? ''} onChange={e => edit({ sourceUrl: e.target.value }, true)} /></label>}
        {(draft.sourceKind === 'rtsp' || draft.sourceKind === 'usb') && <CameraConnectionInputs
          kind={draft.sourceKind === 'rtsp' ? 'network' : 'usb'} active={!!cameraTab}
          value={draft.sourceUrl ?? ''} savedAddress={draft.hasSourceUrl} transport={draft.transport.toUpperCase()}
          onSource={sourceUrl => edit({ sourceUrl }, true)} onTransport={transport => edit({ transport: transport === 'UDP' ? 'udp' : 'tcp' }, true)} />}
        {cameraTab && <CameraTestFrame key={JSON.stringify([draft.id, draft.sourceKind, draft.sourceUrl, draft.sharedCameraId, draft.transport])}
          ready={cameraSourceReady} load={signal => parkingApi.testSource(draft, signal)} />}
        </div>
        </fieldset>
        <fieldset className="parking-fields" disabled={busy} hidden={cameraTab}>
        <label>{t('نوع رصد', 'Monitoring type')}<select value={draft.targetType} onChange={e => edit({ targetType: e.target.value as ParkingCamera['targetType'] }, true)}>
          <option value="vehicle">{t('خودرو', 'Vehicle')}</option><option value="person">{t('انسان', 'Person')}</option></select></label>
        <label>{modelLabel}<select aria-label={modelLabel} dir="ltr" value={options.data?.models.includes(draft.model) ? draft.model : ''} onChange={e => edit({ model: e.target.value,
          inputSize: options.data?.modelInputSizes?.[e.target.value]?.includes(draft.inputSize) ? draft.inputSize : 0 }, true)}>
          <option value="">{options.data?.models.length ? t('انتخاب مدل', 'Select a model') : t('مدلی در دسترس نیست', 'No model available')}</option>
          {options.data?.models.map(model => <option key={model}>{model}</option>)}</select></label>
        <label>{t('اندازهٔ ورودی (پیکسل)', 'Input size (pixels)')}<select dir="ltr" disabled={!inputSizes.length}
          value={draft.inputSize || inputSizes[0] || ''} onChange={e => edit({ inputSize: Number(e.target.value) }, true)}>
          {inputSizes.map(size => <option key={size} value={size}>{size} × {size}</option>)}</select></label>
        <label>{t('فاصلهٔ بررسی (ثانیه)', 'Sampling interval (seconds)')}<input type="number" dir="ltr" min={1} max={3600} step={1} value={Number.isFinite(draft.intervalSeconds) ? draft.intervalSeconds : ''} onChange={e => edit({ intervalSeconds: e.target.valueAsNumber })} /></label>
        <label>{person ? t('بررسی‌های پیاپی برای تأیید حضور', 'Consecutive checks to confirm presence') : t('بررسی‌های پیاپی برای پُر شدن', 'Consecutive checks to confirm occupied')}<input type="number" dir="ltr" min={1} max={maxConfirmations} step={1} value={Number.isFinite(draft.occupiedConfirmations) ? draft.occupiedConfirmations : ''} onChange={e => edit({ occupiedConfirmations: e.target.valueAsNumber })} /></label>
        <label>{person ? t('بررسی‌های پیاپی برای تأیید غیبت', 'Consecutive checks to confirm absence') : t('بررسی‌های پیاپی برای خالی شدن', 'Consecutive checks to confirm empty')}<input type="number" dir="ltr" min={1} max={maxConfirmations} step={1} value={Number.isFinite(draft.emptyConfirmations) ? draft.emptyConfirmations : ''} onChange={e => edit({ emptyConfirmations: e.target.valueAsNumber })} /></label>
        <label>{t('حداقل اطمینان', 'Minimum confidence')}<input type="number" dir="ltr" min={.01} max={1} step={.01} value={Number.isFinite(draft.confidence) ? draft.confidence : ''} onChange={e => edit({ confidence: e.target.valueAsNumber }, true)} /></label>
        <label>{t('مهلت ابهام (ثانیه؛ ۰: بدون مهلت)', 'Ambiguity timeout (seconds; 0: immediate)')}<input type="number" dir="ltr" min={0} max={3600} step={1} value={Number.isFinite(draft.ambiguityTimeoutSeconds) ? draft.ambiguityTimeoutSeconds : ''} onChange={e => edit({ ambiguityTimeoutSeconds: e.target.valueAsNumber })} /></label>
        <label className="check-inline"><input type="checkbox" checked={draft.showVehicleBoxes} onChange={e => edit({ showVehicleBoxes: e.target.checked })} />
          {person ? t('نمایش کادر افراد', 'Show person boxes') : t('نمایش کادر خودروها', 'Show vehicle boxes')}</label>
      </fieldset></>}
      {error != null && !(selectedSpot && nameError && !cameraTab) && <p className="parking-error" role="alert">{errorText(error, t)}</p>}
      {historyOpen && selected && <ParkingHistory key={selected.id} cameraId={selected.id} locale={locale} t={t} />}
      {shown && !historyOpen && !cameraTab && <ParkingMap key={JSON.stringify([shown.id, shown.revision, !!editor])} liveCamera={liveMonitor} liveImage={liveImage} person={person}
        t={t} sample={sample} boxes={sampleOk && shown.showVehicleBoxes ? sample.boxes : []} spots={loadingStates ? [] : shown.spots} states={states} editable={!!editor && !busy}
        placing={!!editor?.placing && !busy} selected={selectedSpot} spotForm={spotForm}
        onSelect={selectSpot} onAdd={addSpot} onMove={(spotId, x, y) => changeSpot(spotId, { x, y })} />}
      {!shown && <div className="parking-empty parking-empty-image"><Camera size={28} />{t('دوربینی انتخاب نشده است', 'No camera selected')}</div>}
      {shown && !historyOpen && !cameraTab && <div className="parking-spots">
        <div className="parking-spots-head"><h3>{t('جایگاه‌ها', 'Spots')} <small>{count(shown.spots.length)}</small></h3>
          {!editor && (!shown.enabled ? <span role="status">{t('دوربین غیرفعال است', 'Camera disabled')}</span> :
            !sampleOk && states.size === 0 ? <span role="status">{loadingStates ? t('در حال دریافت', 'Loading') : t('وضعیت نامشخص', 'Status unknown')}</span>
            : <span>{(['occupied', 'empty', 'unknown'] as const).map(state =>
              count(shown.spots.filter(spot => (states.get(spot.id)?.state ?? 'unknown') === state).length) + ' ' + stateText(state, t, person)).join(' · ')}</span>)}</div>
        {editor?.placing && !selectedSpot && sample?.jpeg && <p className="parking-guidance">{t('مرکز جایگاه را روی تصویر انتخاب کنید.', 'Select the center of a spot.')}</p>}
        <div className="parking-spot-list">{shown.spots.map(spot => {
          const name = spot.name || t('جایگاه جدید', 'New spot')
          const status = states.get(spot.id)
          return <button type="button" key={spot.id} disabled={busy} aria-pressed={selectedSpot?.id === spot.id}
            className={'parking-spot-chip' + (editor && selectedSpot?.id === spot.id ? ' active' : '')}
            data-occupancy={editor || loadingStates ? undefined : status?.state ?? 'unknown'}
            onClick={() => selectSpot(spot.id)}><bdi>{name}</bdi>{!editor && !loadingStates && ' · ' + spotStatusText(status, t, person)}</button>
        })}</div>
      </div>}
    </section>
    {!editor && (!historyOpen || !selected) && <ActionBar>
      <button type="button" className="button primary" disabled={busy} onClick={() => open(newParkingCamera(), true)}><Plus size={15} />{t('ایجاد', 'Create')}</button>
      {selected && <>
        <button type="button" className="button" disabled={busy} onClick={() => open(selected, true)}><Pencil size={15} />{t('ویرایش', 'Edit')}</button>
        <button type="button" className="button danger" disabled={busy} onClick={() => void deleteCamera()}><Trash2 size={15} />{t('حذف', 'Delete')}</button>
      </>}
    </ActionBar>}
    {editor && <ActionBar>
      <button className="button soft" type="button" disabled={busy} onClick={() => { clearPreview(); setEditor(null); setError(null) }}><X size={15} />{t('انصراف', 'Cancel')}</button>
      <button className="button primary" type="button" disabled={busy} onClick={() => void save()}><Save size={15} />{t('ذخیره', 'Save')}</button>
    </ActionBar>}
  </div>
}
