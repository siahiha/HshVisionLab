import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type Dispatch, type ReactNode, type SetStateAction } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Camera, Check, History, MapPinPlus, Pencil, Plus, RefreshCw, Save, Trash2, X } from 'lucide-react'
import { ActionBar } from './ActionBar'
import { useConfirmDelete } from './DeleteConfirmation'
import { useLanguage } from './i18n'
import { modelDisplayName } from './modelNames'
import { useDelayedModelTooltip } from './useDelayedModelTooltip'
import { ApiError } from './api'
import { CameraConnectionInputs, CameraSourceOptions, CameraTestFrame, isNetworkSource } from './CameraSourceFields'
import { CameraPropertyFields, validReconnectDelay } from './CameraPropertyFields'
import { maximumSupportPoints, newParkingCamera, parkingApi, parkingDisplayStates, parkingId, parkingKeys, validParkingSupportPoints, validParkingDiscoveryOptions, type ParkingDiscoveryOptions, type ParkingDiscoveryResult, type ParkingDiscoveryUpdate, type ParkingCamera, type ParkingSample, type ParkingSpot, type SourceKind } from './parking'
import { ParkingMap, SpotNameEditor, spotStatusText, stateText, type ParkingText } from './ParkingMap'
import { ParkingHistory } from './ParkingHistory'
import { ParkingDiscoveryDialog } from './ParkingDiscoveryDialog'
import type { LiveImageHandle } from './useParkingLiveImage'
import type { ParkingFrame } from './parkingLiveFrames'
import './parking.css'

type Editor = {
  camera: ParkingCamera; sample: ParkingSample | null; settings: boolean; placing: boolean;
  spotId: string | null; originalSpot: ParkingSpot | null;
  supportPlacing: boolean; supportPointId: string | null;
  tab: 'camera' | 'processing'; sourceDrafts: Partial<Record<SourceKind, string | null>>;
  discovery: ParkingDiscoveryOptions;
  discoverySummary?: Pick<ParkingDiscoveryResult, 'added' | 'updated' | 'needsReview' | 'reviewBoxes'>;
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
    case 'invalid_support_points': return t('برای هر جایگاه حداکثر ۸ نقطهٔ فرعی با موقعیت‌های متفاوت از یکدیگر و نقطهٔ اصلی تعیین کنید.', 'Use up to 8 support points per spot, with positions distinct from each other and the main point.')
    case 'duplicate_camera_id': return t('این دوربین قبلاً ثبت شده است.', 'This camera already exists.')
    case 'camera_not_found': return t('دوربین حذف شده است.', 'The camera has been removed.')
    case 'parking_unavailable': return t('تصویر دوربین در دسترس نیست.', 'Camera image unavailable.')
    case 'invalid_discovery_options': return t('برچسب، شمارهٔ شروع از ۱ تا ۱٬۰۰۰٬۰۰۰٬۰۰۰ و مدت از ۵ تا ۳۰ ثانیه وارد کنید.', 'Enter a label, a start number from 1 to 1,000,000,000 and a duration from 5 to 30 seconds.')
    case 'parking_insufficient_samples': return t('بررسی کامل نشد. مدت بررسی را بیشتر کنید و دوباره تلاش کنید.', 'The check could not finish. Increase the duration and try again.')
    case 'parking_detection_unavailable': return t('بررسی تصویر انجام نشد. تنظیمات تشخیص را بررسی کنید.', 'Unable to examine the image. Check the detection settings.')
    case 'parking_discovery_interrupted': return t('بررسی قطع شد. دوباره تلاش کنید.', 'The check was interrupted. Try again.')
    case 'discovery_busy': return t('بررسی دیگری در حال انجام است. کمی بعد دوباره تلاش کنید.', 'Another check is in progress. Try again shortly.')
    case 'discovery_capacity': return t('تعداد موارد زیاد است. محدودهٔ کوچک‌تری انتخاب کنید.', 'Too many items. Choose a smaller view.')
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
  const [discovering, setDiscovering] = useState(false)
  const [discoveryDialogOpen, setDiscoveryDialogOpen] = useState(false)
  const [discoveryUpdate, setDiscoveryUpdate] = useState<ParkingDiscoveryUpdate | null>(null)
  const discoveryFrameSink = useRef<((frame: ParkingFrame) => void) | null>(null)
  const discoveryRequest = useRef<AbortController | null>(null)
  const [historyOpen, setHistoryOpen] = useState(false)
  const [viewSelection, setViewSelection] = useState<{ cameraId: string; spotId: string }>()
  const previewRequest = useRef<AbortController | null>(null)
  const liveImage = useRef<LiveImageHandle | null>(null)
  const nameInput = useRef<HTMLInputElement>(null)
  const list = useQuery({ queryKey: parkingKeys.cameras, queryFn: ({ signal }) => parkingApi.cameras(signal) })
  const options = useQuery({ queryKey: parkingKeys.options, queryFn: ({ signal }) => parkingApi.options(signal) })
  const rows = list.data ?? []
  const selected = rows.find(row => row.id === id) ?? rows[0]
  const draft = editor?.camera
  const inputSizes = options.data?.modelInputSizes?.[draft?.model ?? ''] ?? []
  const discoveryPreview = discovering ? discoveryUpdate?.preview : null
  const shown = discoveryPreview && draft ? { ...draft, spots: discoveryPreview.spots } : draft ?? selected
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
  const sample = discoveryPreview?.sample ? { ...discoveryPreview.sample, jpeg: editor?.sample?.jpeg ?? null }
    : editor ? editor.sample : observation.data ?? initial.data
  const sampleOk = sample?.status === 'ok' && (!!editor || !observation.isError)
  const loadingStates = !!monitor && !sample && (initial.isPending || observation.isPending)
  const states = parkingDisplayStates(editor ? null : sample, observation.isError)
  const selectedSpot = draft?.spots.find(spot => spot.id === editor?.spotId)
  const modelTooltip = useDelayedModelTooltip(editor?.settings && !cameraTab && !selectedSpot && !busy && !discoveryDialogOpen &&
    options.data?.models.includes(draft?.model ?? '') ? draft?.model ?? '' : '')
  const mapSelectedSpot = editor ? selectedSpot : shown?.id === viewSelection?.cameraId
    ? shown?.spots.find(spot => spot.id === viewSelection?.spotId) : undefined
  const selectViewSpot = (spotId: string) => {
    if (!busy && shown) setViewSelection({ cameraId: shown.id, spotId })
  }
  const clearPreview = useCallback(() => {
    previewRequest.current?.abort()
    previewRequest.current = null
    setCapturing(false)
  }, [])
  useEffect(() => () => { previewRequest.current?.abort(); discoveryRequest.current?.abort() }, [])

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
      setEditor(current => current?.camera.id === camera.id ? { ...current, sample: next, discoverySummary: undefined } : current)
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
      supportPlacing: false, supportPointId: null,
      tab: settings ? 'camera' : 'processing', sourceDrafts: {},
      discovery: { label: 'A', startNumber: 1, durationSeconds: 10 },
      originalSpot: camera.spots.find(spot => spot.id === spotId) ?? null })
    if (!settings && !frozen?.jpeg && validSource(camera) && camera.model) void preview(camera)
  }
  const edit = (values: Partial<ParkingCamera>, invalidatesImage = false) => {
    setError(null)
    if (invalidatesImage) clearPreview()
    setEditor(current => current && ({ ...current, ...(invalidatesImage ? { sample: null, placing: false, supportPlacing: false, supportPointId: null, discoverySummary: undefined } : {}),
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
      return { ...current, sourceDrafts, sample: null, discoverySummary: undefined, placing: false, supportPlacing: false, supportPointId: null, camera: { ...camera, sourceKind, sourceUrl,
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
    setEditor({ ...editor, placing: !editor.placing, supportPlacing: false, supportPointId: null, spotId: null, originalSpot: null })
    if (!editor.placing && !editor.sample?.jpeg && !capturing) void preview(editor.camera)
  }
  const discoverSpots = async (discovery: ParkingDiscoveryOptions) => {
    if (busy || capturing || discoveryRequest.current || !editor || !validSelectedName()) return
    if (!validParkingDiscoveryOptions(discovery)) { setError('invalid_discovery_options'); return }
    setDiscoveryDialogOpen(false)
    clearPreview()
    const camera = editor.camera
    const controller = new AbortController()
    discoveryRequest.current = controller
    setDiscoveryUpdate({ elapsedMilliseconds: 0, durationMilliseconds: discovery.durationSeconds * 1000, samples: 0, phase: 'connecting', preview: null })
    setDiscovering(true); setBusy(true); setError(null)
    setEditor(current => current && ({ ...current, discovery, placing: false, supportPlacing: false, spotId: null, originalSpot: null, supportPointId: null, discoverySummary: undefined }))
    try {
      const result = await parkingApi.discoverLive(camera, discovery, controller.signal,
        value => { if (!controller.signal.aborted) setDiscoveryUpdate(current => ({ ...value, preview: value.preview ?? current?.preview ?? null })) },
        value => { if (!controller.signal.aborted) discoveryFrameSink.current?.(value) })
      if (controller.signal.aborted) return
      setEditor(current => current?.camera === camera ? { ...current, camera: { ...camera, spots: result.spots },
        sample: result.sample ?? current.sample, spotId: null, originalSpot: null, supportPointId: null,
        discoverySummary: result } : current)
    } catch (reason) { if (!controller.signal.aborted) setError(reason) }
    finally {
      if (discoveryRequest.current === controller) {
        discoveryRequest.current = null; setDiscovering(false); setDiscoveryUpdate(null); setBusy(false)
      }
    }
  }
  const selectSpot = (spotId: string) => {
    if (busy) return false
    if (spotId !== editor?.spotId && !validSelectedName()) return false
    setError(null)
    if (!editor) { if (!selected) return false; open(selected, false, false, spotId) }
    else setEditor(current => current && ({ ...current, spotId, supportPlacing: false, supportPointId: null,
      originalSpot: current.spotId === spotId ? current.originalSpot : current.camera.spots.find(s => s.id === spotId) ?? null }))
    return true
  }
  const finishSpot = () => {
    if (!validSelectedName()) return false
    setError(null)
    setEditor(current => current && ({ ...current, spotId: null, originalSpot: null, supportPlacing: false, supportPointId: null }))
    return true
  }
  const cancelSpot = () => {
    setError(null)
    setEditor(current => {
      if (!current?.spotId) return current
      const spots = current.camera.spots.flatMap(s => s.id === current.spotId ? (current.originalSpot ? [current.originalSpot] : []) : [s])
      return { ...current, spotId: null, originalSpot: null, supportPlacing: false, supportPointId: null, camera: { ...current.camera, spots } }
    })
  }
  const addSpot = (x: number, y: number) => {
    if (!editor?.placing || busy || !validSelectedName()) return
    const spot = { id: parkingId(), name: '', x, y }
    setEditor(current => current && ({ ...current, spotId: spot.id, originalSpot: null, supportPointId: null,
      camera: { ...current.camera, spots: [...current.camera.spots, spot] } }))
    setError(null)
  }
  const changeSpot = (spotId: string, values: Partial<Pick<ParkingSpot, 'x' | 'y' | 'name' | 'supportPoints'>>) => {
    setError(null)
    setEditor(current => current && ({ ...current, camera: { ...current.camera,
      spots: current.camera.spots.map(spot => spot.id === spotId ? { ...spot, ...values } : spot) } }))
  }
  const toggleSupportPoints = () => {
    if (!editor || !selectedSpot || busy || !validSelectedName()) return
    setError(null)
    setEditor(current => current && ({ ...current, placing: false, supportPlacing: !current.supportPlacing, supportPointId: null }))
  }
  const addSupportPoint = (x: number, y: number) => {
    if (!editor?.supportPlacing || !selectedSpot || busy) return
    const points = selectedSpot.supportPoints ?? []
    if (points.length >= maximumSupportPoints || [selectedSpot, ...points].some(point => point.x === x && point.y === y)) return
    const point = { id: parkingId(), x, y }
    changeSpot(selectedSpot.id, { supportPoints: [...points, point] })
    setEditor(current => current && ({ ...current, supportPointId: point.id,
      supportPlacing: points.length + 1 < maximumSupportPoints }))
  }
  const selectSupportPoint = (pointId: string) => {
    if (busy) return
    setError(null)
    setEditor(current => current && ({ ...current, supportPointId: pointId, supportPlacing: false }))
  }
  const moveSupportPoint = (pointId: string, x: number, y: number) => {
    if (!selectedSpot || busy) return
    changeSpot(selectedSpot.id, { supportPoints: selectedSpot.supportPoints?.map(point => point.id === pointId ? { ...point, x, y } : point) })
  }
  const deleteSupportPoint = async () => {
    if (!selectedSpot || !editor?.supportPointId || busy) return
    const pointId = editor.supportPointId
    const spotId = selectedSpot.id
    if (!await confirmDelete(t('نقطهٔ فرعی حذف شود؟', 'Delete this support point?'))) return
    setError(null)
    setEditor(current => current?.spotId === spotId ? { ...current, supportPointId: null, camera: { ...current.camera,
      spots: current.camera.spots.map(spot => spot.id === spotId ? { ...spot, supportPoints: spot.supportPoints?.filter(point => point.id !== pointId) } : spot) } } : current)
  }
  const deleteSpot = async () => {
    if (!selectedSpot || busy) return
    const label = selectedSpot.name || t('جایگاه جدید', 'New spot')
    if (!await confirmDelete(t('جایگاه «' + label + '» حذف شود؟', 'Delete spot “' + label + '”?'))) return
    setError(null)
    setEditor(current => current && ({ ...current, spotId: null, originalSpot: null, supportPlacing: false, supportPointId: null, camera: { ...current.camera,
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
    else if (draft.spots.some(spot => !validParkingSupportPoints(spot))) validation = 'invalid_support_points'
    if (validation) {
      const tab = ['invalid_name', 'shared_camera_not_found', 'invalid_source', 'invalid_reconnect_delay'].includes(validation) ? 'camera' : 'processing'
      setEditor(current => current && ({ ...current, tab,
        settings: current.settings || !['invalid_spot', 'duplicate_spot', 'invalid_support_points'].includes(validation) }))
      if (validation === 'invalid_spot' || validation === 'duplicate_spot' || validation === 'invalid_support_points') {
        const invalid = validation === 'invalid_support_points' ? draft.spots.find(spot => !validParkingSupportPoints(spot)) : draft.spots.find((s, i, all) => !s.name.trim() ||
          all.some((other, j) => i !== j && s.name.trim().toLowerCase() === other.name.trim().toLowerCase()))
        if (invalid) {
          setEditor(current => current && ({ ...current, spotId: invalid.id, supportPlacing: false, supportPointId: null,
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
    supportCount={selectedSpot.supportPoints?.length ?? 0} error={nameError} busy={busy}
    supportPlacing={!!editor?.supportPlacing} canAddSupport={!busy && !!sample?.jpeg && (!!editor?.supportPlacing || (selectedSpot.supportPoints?.length ?? 0) < maximumSupportPoints)}
    canDeleteSupport={!busy && !!editor?.supportPointId} onToggleSupport={toggleSupportPoints} onDeleteSupport={() => void deleteSupportPoint()}
    onStopSupport={() => setEditor(current => current && ({ ...current, supportPlacing: false }))}
    onChange={name => changeSpot(selectedSpot.id, { name })} onDone={finishSpot} onCancel={cancelSpot} />
  return <div className="parking-layout" translate="no">
    <aside className="panel parking-cameras" dir={dir}>
      <header className="parking-list-head">
        <h2>{t('دوربین‌ها', 'Cameras')}</h2>
        {!editor && <div className="parking-camera-actions" role="group" aria-label={t('عملیات دوربین', 'Camera actions')}>
          <button type="button" className="button primary" disabled={busy} aria-label={t('ایجاد', 'Create')} title={t('ایجاد', 'Create')}
            onClick={() => open(newParkingCamera(), true)}><Plus size={13} aria-hidden="true" /></button>
          {selected && <>
            <button type="button" className="button soft" disabled={busy} aria-label={t('ویرایش', 'Edit')} title={t('ویرایش', 'Edit')}
              onClick={() => open(selected, true)}><Pencil size={13} aria-hidden="true" /></button>
            <button type="button" className="button danger" disabled={busy} aria-label={t('حذف', 'Delete')} title={t('حذف', 'Delete')}
              onClick={() => void deleteCamera()}><Trash2 size={13} aria-hidden="true" /></button>
          </>}
        </div>}
      </header>
      <div className="parking-camera-list">
        {rows.map(row => <button key={row.id} type="button" className={'parking-camera' + (shown?.id === row.id ? ' active' : '')}
          aria-pressed={shown?.id === row.id} disabled={!!editor || busy} onClick={() => { setId(row.id); setError(null) }}>
          <Camera size={16} aria-hidden="true" /><span><b dir="auto" title={row.name}>{row.name}</b><small>{count(row.spots.length)} {row.targetType === 'person' ? t('جایگاه', 'spots') : t('جای پارک', 'parking spots')}</small></span>
        </button>)}
        {!rows.length && <div className="parking-empty">{list.isLoading ? t('در حال دریافت', 'Loading') : list.isError ? t('فهرست دوربین‌ها در دسترس نیست', 'Camera list unavailable') : t('دوربین پارکینگ ثبت نشده است', 'No parking cameras')}</div>}
      </div>
      {options.isError && <p className="parking-error" role="alert">{t('تنظیمات دوربین‌ها در دسترس نیست.', 'Camera options unavailable.')}</p>}
    </aside>
    <section className="panel parking-main" dir={dir}>
      {shown && <header className="parking-head"><div><h2 dir="auto">{editor?.settings ? (draft?.revision ? t('ویرایش دوربین', 'Edit camera') : t('دوربین جدید', 'New camera')) : shown.name}</h2>
        {!cameraTab && !historyOpen && formattedStamp && <time dateTime={stamp!}>{editor ? t('زمان تصویر', 'Image time') : t('آخرین بررسی', 'Last check')} · {formattedStamp}</time>}</div>
        <div className="parking-image-actions">
        {!editor && <button type="button" className="button soft" onClick={() => { setHistoryOpen(!historyOpen); setError(null) }}>
          {historyOpen ? <Camera /> : <History />}{historyOpen ? t('رصد زنده', 'Live view') : t('تاریخچهٔ جایگاه‌ها', 'Spot history')}</button>}
        {editor && !cameraTab && <button type="button" className="button soft" disabled={busy || capturing || !cameraSourceReady || !draft?.model}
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
        <label>{modelLabel}<select {...modelTooltip.triggerProps} aria-label={modelLabel} dir={dir} translate="no" value={options.data?.models.includes(draft.model) ? draft.model : ''} onChange={e => { modelTooltip.hide(); edit({ model: e.target.value,
          inputSize: options.data?.modelInputSizes?.[e.target.value]?.includes(draft.inputSize) ? draft.inputSize : 0 }, true) }}>
          <option value="">{options.data?.models.length ? t('انتخاب مدل', 'Select a model') : t('مدلی در دسترس نیست', 'No model available')}</option>
          {options.data?.models.map(model => <option key={model} value={model}>{modelDisplayName(model, language, 'vehicleDetection')}</option>)}</select>{modelTooltip.tooltip}</label>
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
      {editor && !cameraTab && discovering && discoveryUpdate && <div className="parking-discovery-progress" role="status">
        <span>{discoveryUpdate.phase === 'connecting' ? t('در حال اتصال…', 'Connecting…') : discoveryUpdate.phase === 'finishing' ? t('در حال تکمیل…', 'Finishing…') : t('در حال بررسی…', 'Checking…')}</span>
        <progress aria-label={t('پیشرفت تعریف خودکار', 'Automatic setup progress')} max={discoveryUpdate.durationMilliseconds} value={discoveryUpdate.elapsedMilliseconds} />
        <span>{count(Math.floor(discoveryUpdate.elapsedMilliseconds / 1000))} / {count(discoveryUpdate.durationMilliseconds / 1000)} {t('ثانیه', 's')} · {t('بررسی‌شده', 'Examined')}: {count(discoveryUpdate.samples)}</span>
      </div>}
      {editor?.discoverySummary && !cameraTab && !discovering && <p className="parking-guidance" role="status">
        {t('افزوده', 'Added')}: {count(editor.discoverySummary.added)} · {t('اصلاح‌شده', 'Updated')}: {count(editor.discoverySummary.updated)} · {t('نیازمند بازبینی', 'Needs review')}: {count(editor.discoverySummary.needsReview)}
      </p>}
      {historyOpen && selected && <ParkingHistory key={selected.id} cameraId={selected.id} locale={locale} t={t} />}
      {shown && !historyOpen && !cameraTab && <ParkingMap key={JSON.stringify([shown.id, shown.revision, !!editor])} liveCamera={liveMonitor} liveImage={liveImage} person={person}
        t={t} sample={sample} boxes={sampleOk && (discovering || shown.showVehicleBoxes) ? sample.boxes : []}
        discoveryFrames={discovering ? discoveryFrameSink : undefined} previewing={discovering}
        reviewBoxes={discoveryPreview?.reviewBoxes ?? editor?.discoverySummary?.reviewBoxes}
        spots={loadingStates ? [] : shown.spots} states={states} editable={!!editor && !busy} defining={!!editor}
        placing={!!editor?.placing && !busy} supportPlacing={!!editor?.supportPlacing && !busy} selected={mapSelectedSpot} spotForm={spotForm}
        selectedSupportPointId={editor?.supportPointId ?? undefined} onSelectSupportPoint={selectSupportPoint}
        onAddSupportPoint={addSupportPoint} onMoveSupportPoint={moveSupportPoint}
        onStopPlacing={() => setEditor(current => current && ({ ...current, placing: false, supportPlacing: false }))}
        onSelect={selectSpot} onSelectView={selectViewSpot} onAdd={addSpot} onMove={(spotId, x, y) => changeSpot(spotId, { x, y })} />}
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
          return <button type="button" key={spot.id} disabled={busy} aria-pressed={mapSelectedSpot?.id === spot.id}
            className={'parking-spot-chip' + (mapSelectedSpot?.id === spot.id ? ' active' : '')}
            data-occupancy={editor || loadingStates ? undefined : status?.state ?? 'unknown'}
            onClick={() => { if (editor) selectSpot(spot.id); else selectViewSpot(spot.id) }}
            onDoubleClick={() => { if (!editor) selectSpot(spot.id) }}><bdi>{name}</bdi>{!editor && !loadingStates && ' · ' + spotStatusText(status, t, person)}</button>
        })}</div>
      </div>}
    </section>
    {discoveryDialogOpen && editor && !cameraTab && !selectedSpot && !busy && <ParkingDiscoveryDialog initial={editor.discovery} t={t} dir={dir}
      onCancel={() => setDiscoveryDialogOpen(false)} onConfirm={values => void discoverSpots(values)} />}
    {!editor && !historyOpen && selected && <ActionBar>
      <button type="button" className="button soft" disabled={busy || !selected.model || !cameraSourceReady} onClick={defineSpots}><MapPinPlus size={15} />{t('تعریف جایگاه', 'Define spots')}</button>
    </ActionBar>}
    {editor && <ActionBar>
      {!cameraTab && <>
        {!selectedSpot && <>
          {discovering ? <button type="button" className="button soft" onClick={() => discoveryRequest.current?.abort()}><X size={15} />{t('توقف', 'Stop')}</button>
            : <button type="button" className="button soft" disabled={busy || capturing || !draft?.model || !cameraSourceReady}
              onClick={() => { modelTooltip.hide(); setError(null); setDiscoveryDialogOpen(true) }}><MapPinPlus size={15} />{t('تعریف خودکار', 'Auto define')}</button>}
        </>}
        <button type="button" className="button soft parking-define" aria-pressed={editor.placing} disabled={busy || !draft?.model || !sample?.jpeg}
          onClick={defineSpots}><MapPinPlus size={15} />{t('جایگاه جدید', 'New spot')}</button>
        {selectedSpot && <>
          <span className="action-context"><bdi>{selectedSpot.name}</bdi> · {t('نقاط فرعی', 'Support points')} {count(selectedSpot.supportPoints?.length ?? 0)}/{count(maximumSupportPoints)}</span>
          <button type="button" className="button soft" disabled={busy} onClick={finishSpot}><Check size={15} />{t('تأیید جایگاه', 'Done editing spot')}</button>
          {!editor.supportPointId && <button type="button" className="button danger" disabled={busy} onClick={() => void deleteSpot()}><Trash2 size={15} />{t('حذف جایگاه', 'Delete spot')}</button>}
        </>}
      </>}
      <button className="button soft" type="button" disabled={busy} onClick={() => { clearPreview(); setEditor(null); setError(null) }}><X size={15} />{t('انصراف', 'Cancel')}</button>
      <button className="button primary" type="button" disabled={busy} onClick={() => void save()}><Save size={15} />{t('ذخیره', 'Save')}</button>
    </ActionBar>}
  </div>
}
