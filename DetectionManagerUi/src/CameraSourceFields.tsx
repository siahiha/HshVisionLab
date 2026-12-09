import { useEffect, useRef, useState } from 'react'
import { ApiError, request, serviceApiKeyHeaders, serviceUrl } from './api'
import { useLanguage } from './i18n'

type SourceKind = 'network' | 'usb' | 'existing'
type UsbDevice = { id: string; name: string; index: number }
type OnvifDevice = { id: string; name: string; host: string }
type OnvifProfile = { name: string; sourceUrl: string }

function useCopy() {
  const { language } = useLanguage()
  return (fa: string, en: string) => language === 'fa' ? fa : en
}

export function isNetworkSource(source: string) {
  if (!/^rtsps?:\/\//i.test(source) || /\s/.test(source)) return false
  try { return Boolean(new URL(source).hostname) } catch { return false }
}

function sourceKind(source: string): SourceKind {
  if (!source || isNetworkSource(source)) return 'network'
  if (/^(?:usb:[a-f\d]{64}|\d+)$/i.test(source)) return 'usb'
  return 'existing'
}

function UsbDeviceSelect({ value, onChange }: { value: string; onChange: (value: string) => void }) {
  const t = useCopy()
  const [devices, setDevices] = useState<UsbDevice[]>([])
  const [status, setStatus] = useState<'loading' | 'ready' | 'error'>('loading')
  const [reload, setReload] = useState(0)
  useEffect(() => {
    const controller = new AbortController()
    setStatus('loading')
    request<UsbDevice[]>('/api/v1/camera-sources/usb', { signal: controller.signal, cache: 'no-store' }).then(items => {
      if (controller.signal.aborted) return
      setDevices(items)
      setStatus('ready')
    }).catch(() => { if (!controller.signal.aborted) setStatus('error') })
    return () => controller.abort()
  }, [reload])
  const selected = devices.find(item => item.id === value || String(item.index) === value)
  const nameCounts = new Map<string, number>()
  for (const device of devices) nameCounts.set(device.name, (nameCounts.get(device.name) ?? 0) + 1)
  return <>
    <label className="field">
      <span>{t('دوربین متصل به سرور', 'Camera connected to server')}</span>
      <select value={selected?.id ?? value} onChange={event => onChange(event.target.value)}>
        <option value="">{t('انتخاب دوربین', 'Select camera')}</option>
        {value && !selected && <option value={value}>{t('دوربین ذخیره‌شده', 'Saved camera')}</option>}
        {devices.map(item => <option key={item.id} value={item.id}>{nameCounts.get(item.name)! > 1 ? item.name + ' (' + item.index + ')' : item.name}</option>)}
      </select>
    </label>
    <div className="camera-source-command">
      <button type="button" className="button soft" disabled={status === 'loading'} onClick={() => setReload(value => value + 1)}>
        {status === 'loading' ? t('در حال دریافت…', 'Loading…') : t('تازه‌سازی فهرست', 'Refresh devices')}
      </button>
    </div>
    {status === 'error' && <span className="camera-source-status" role="alert">{t('فهرست دوربین‌های سرور دریافت نشد.', 'Could not load server cameras.')}</span>}
    {status === 'ready' && !devices.length && <span className="camera-source-status" role="status">{t('دوربین USB روی سرور یافت نشد.', 'No USB camera found on the server.')}</span>}
  </>
}

function OnvifPicker({ visible, onSelect }: { visible: boolean; onSelect: (source: string) => void }) {
  const t = useCopy()
  const [devices, setDevices] = useState<OnvifDevice[]>()
  const [deviceId, setDeviceId] = useState('')
  const [username, setUsername] = useState('')
  const [password, setPassword] = useState('')
  const [profiles, setProfiles] = useState<OnvifProfile[]>()
  const [busy, setBusy] = useState<'discover' | 'profiles'>()
  const [errorCode, setErrorCode] = useState('')
  const active = useRef<AbortController>()
  useEffect(() => {
    if (!visible) setBusy(undefined)
    return () => active.current?.abort()
  }, [visible])

  function resetProfiles() {
    setProfiles(undefined)
    setErrorCode('')
  }
  async function load(operation: 'discover' | 'profiles') {
    active.current?.abort()
    const controller = new AbortController()
    active.current = controller
    setBusy(operation)
    resetProfiles()
    if (operation === 'discover') {
      setDevices(undefined)
      setDeviceId('')
      setUsername('')
      setPassword('')
    }
    const base = '/api/v1/camera-setup/onvif/'
    const options: RequestInit = { method: 'POST', signal: controller.signal, cache: 'no-store', redirect: 'error' }
    try {
      if (operation === 'discover') {
        const result = await request<{ devices: OnvifDevice[] }>(base + 'discover', options)
        if (controller.signal.aborted) return
        setDevices(result.devices)
        if (result.devices.length === 1) setDeviceId(result.devices[0].id)
      } else {
        const result = await request<{ profiles: OnvifProfile[] }>(base + 'profiles', {
          ...options, body: JSON.stringify({ deviceId, username, password }),
        })
        if (!controller.signal.aborted) setProfiles(result.profiles)
      }
    } catch (error) {
      if (!controller.signal.aborted) setErrorCode(error instanceof ApiError && error.code ? error.code : 'onvif_unavailable')
    } finally {
      if (!controller.signal.aborted) setBusy(undefined)
    }
  }
  const errorMessages: Record<string, string> = {
    onvif_auth: t('نام کاربری یا گذرواژه پذیرفته نشد.', 'The camera did not accept the credentials.'),
    onvif_device_expired: t('دوباره دوربین‌ها را جست‌وجو کنید.', 'Search for cameras again.'),
    onvif_timeout: t('مهلت پاسخ دوربین پایان یافت.', 'The camera request timed out.'),
    onvif_busy: t('جست‌وجو مشغول است. دوباره تلاش کنید.', 'Camera setup is busy. Try again.'),
  }
  return <>
    <div className="camera-source-command">
      <button type="button" className="button soft" disabled={Boolean(busy)} onClick={() => void load('discover')}>
        {busy === 'discover' ? t('در حال جست‌وجو…', 'Searching…') : t('جست‌وجوی دوربین‌های ONVIF', 'Discover ONVIF cameras')}
      </button>
    </div>
    {devices?.length === 0 && <span className="camera-source-status" role="status">{t('دوربین ONVIF یافت نشد.', 'No ONVIF cameras found.')}</span>}
    {Boolean(devices?.length) && <label className="field">
      <span>{t('دوربین شبکه', 'Network camera')}</span>
      <select value={deviceId} disabled={Boolean(busy)} onChange={event => {
        setDeviceId(event.target.value)
        setUsername('')
        setPassword('')
        resetProfiles()
      }}>
        <option value="">{t('انتخاب دوربین', 'Select camera')}</option>
        {devices?.map(item => <option key={item.id} value={item.id}>{item.name} ({item.host})</option>)}
      </select>
    </label>}
    {deviceId && <>
      <label className="field"><span>{t('نام کاربری دوربین', 'Camera username')}</span>
        <input dir="ltr" autoComplete="off" disabled={Boolean(busy)} value={username}
          onChange={event => { setUsername(event.target.value); resetProfiles() }} />
      </label>
      <label className="field"><span>{t('گذرواژه دوربین', 'Camera password')}</span>
        <input dir="ltr" type="password" autoComplete="new-password" disabled={Boolean(busy)} value={password}
          onChange={event => { setPassword(event.target.value); resetProfiles() }} />
      </label>
      <div className="camera-source-command"><button type="button" className="button soft" disabled={Boolean(busy)}
        onClick={() => void load('profiles')}>{busy === 'profiles' ? t('در حال دریافت…', 'Loading…') : t('دریافت پروفایل‌ها', 'Load profiles')}</button></div>
    </>}
    {Boolean(profiles?.length) && <label className="field"><span>{t('پروفایل تصویر', 'Video profile')}</span>
      <select value="" onChange={event => {
        const index = event.target.value
        if (index && profiles?.[Number(index)]) onSelect(profiles[Number(index)].sourceUrl)
      }}>
        <option value="" disabled>{t('انتخاب پروفایل', 'Select profile')}</option>
        {profiles?.map((item, index) => <option value={index} key={index}>{item.name}</option>)}
      </select>
    </label>}
    {profiles?.length === 0 && <span className="camera-source-status" role="status">{t('پروفایل RTSP یافت نشد.', 'No RTSP profile found.')}</span>}
    {errorCode && <span className="camera-source-status" role="alert">{errorMessages[errorCode] ?? t('دریافت اطلاعات ONVIF انجام نشد.', 'Could not get ONVIF camera information.')}</span>}
  </>
}

export function CameraTestFrame({ ready, load }: { ready: boolean; load: (signal: AbortSignal) => Promise<Response> }) {
  const t = useCopy()
  const [frame, setFrame] = useState('')
  const [status, setStatus] = useState<'idle' | 'loading' | 'busy' | 'timeout' | 'error'>('idle')
  const active = useRef<AbortController>()
  const image = useRef('')
  useEffect(() => () => {
    active.current?.abort()
    if (image.current) URL.revokeObjectURL(image.current)
  }, [])
  async function test() {
    active.current?.abort()
    const controller = new AbortController()
    active.current = controller
    if (image.current) URL.revokeObjectURL(image.current)
    image.current = ''
    setFrame('')
    setStatus('loading')
    try {
      const response = await load(controller.signal)
      if (controller.signal.aborted) return
      if (!response.ok) {
        setStatus(response.status === 409 ? 'busy' : response.status === 504 ? 'timeout' : 'error')
        return
      }
      if (response.headers.get('Content-Type')?.split(';')[0] !== 'image/jpeg') throw new Error()
      const blob = await response.blob()
      if (controller.signal.aborted) return
      image.current = URL.createObjectURL(blob)
      setFrame(image.current)
      setStatus('idle')
    } catch { if (!controller.signal.aborted) setStatus('error') }
  }
  return <>
    <div className="camera-source-command"><button type="button" className="button soft" disabled={!ready || status === 'loading'}
      onClick={() => void test()}>{status === 'loading' ? t('در حال دریافت تصویر…', 'Getting frame…') : t('آزمایش تصویر', 'Test image')}</button></div>
    {status === 'busy' && <span className="camera-source-status" role="status">{t('آزمایش تصویر دیگری در حال اجرا است.', 'Another camera image test is running.')}</span>}
    {status === 'timeout' && <span className="camera-source-status" role="alert">{t('مهلت دریافت تصویر به پایان رسید.', 'Camera image timed out.')}</span>}
    {status === 'error' && <span className="camera-source-status" role="alert">{t('دریافت تصویر از دوربین انجام نشد.', 'Could not get a frame from the camera.')}</span>}
    {frame && <img className="camera-test-frame" src={frame} alt={t('فریم آزمایشی دوربین', 'Camera test frame')} />}
  </>
}

export function CameraSourceOptions() {
  const t = useCopy()
  return <>
    <option value="network">{t('دوربین شبکه (RTSP)', 'Network camera (RTSP)')}</option>
    <option value="usb">{t('دوربین USB سرور', 'Server USB camera')}</option>
  </>
}

export function CameraConnectionInputs({ kind, value, transport, active, savedAddress, onSource, onTransport }: {
  kind: 'network' | 'usb'; value: string; transport: string; active: boolean; savedAddress?: boolean
  onSource: (source: string) => void; onTransport: (transport: string) => void
}) {
  const t = useCopy()
  const [showDiscovery, setShowDiscovery] = useState(false)
  if (kind === 'usb') return active ? <UsbDeviceSelect value={value} onChange={onSource} /> : null
  const invalid = Boolean(value) && !isNetworkSource(value.trim())
  return <>
      <label className="field"><span>{t('انتقال RTSP', 'RTSP transport')}</span>
        <select value={transport} onChange={event => onTransport(event.target.value)}><option>TCP</option><option>UDP</option></select>
      </label>
      <label className="field wide"><span>{t('نشانی RTSP', 'RTSP address')}</span>
        <input type="password" dir="ltr" autoComplete="new-password" spellCheck={false} value={value}
          placeholder={savedAddress ? t('نشانی ذخیره شده است', 'Saved source URL') : undefined}
          aria-invalid={invalid} onChange={event => onSource(event.target.value)} />
      </label>
      {invalid && <span className="camera-source-status" role="alert">{t('نشانی معتبر RTSP یا RTSPS وارد کنید.', 'Enter a valid RTSP or RTSPS address.')}</span>}
      <label className="check-field"><input type="checkbox" checked={showDiscovery} onChange={event => setShowDiscovery(event.target.checked)} />
        <span>{t('تنظیم با ONVIF', 'Set up with ONVIF')}</span></label>
      {showDiscovery && <OnvifPicker visible={active} onSelect={source => { onSource(source); setShowDiscovery(false) }} />}
  </>
}

export function CameraSourceFields({ sourceUrl, transport, cameraId, active = true, onSource, onTransport }: {
  sourceUrl: string; transport: string; cameraId?: string; active?: boolean
  onSource: (source: string) => void; onTransport: (transport: string) => void
}) {
  const t = useCopy()
  const [original] = useState(sourceUrl)
  const [kind, setKind] = useState(() => sourceKind(sourceUrl))
  const [network, setNetwork] = useState(kind === 'network' ? sourceUrl : '')
  const [usb, setUsb] = useState(kind === 'usb' ? sourceUrl : '')
  return <div className="camera-source-fields" translate="no">
    <label className="field"><span>{t('نوع منبع', 'Source type')}</span>
      <select value={kind} onChange={event => {
        const next = event.target.value as SourceKind
        setKind(next)
        onSource(next === 'existing' ? original : next === 'usb' ? usb : isNetworkSource(network.trim()) ? network.trim() : '')
      }}>
        {sourceKind(original) === 'existing' && <option value="existing">{t('منبع ذخیره‌شده', 'Previously configured source')}</option>}
        <CameraSourceOptions />
      </select>
    </label>
    {kind !== 'existing' && <CameraConnectionInputs kind={kind} value={kind === 'usb' ? usb : network} active={active}
      transport={transport} onTransport={onTransport} onSource={source => {
        if (kind === 'usb') { setUsb(source); onSource(source) }
        else { setNetwork(source); onSource(isNetworkSource(source.trim()) ? source.trim() : '') }
      }} />}
    {kind !== 'existing' && active && <CameraTestFrame key={JSON.stringify([sourceUrl, transport])} ready={Boolean(sourceUrl)}
      load={signal => fetch(serviceUrl('/api/v1/camera-sources/test'), {
        method: 'POST', body: JSON.stringify({ sourceUrl, transport, cameraId }),
        headers: { ...serviceApiKeyHeaders(), 'Content-Type': 'application/json', Accept: 'image/jpeg' },
        signal, cache: 'no-store', redirect: 'error',
      })} />}
  </div>
}
