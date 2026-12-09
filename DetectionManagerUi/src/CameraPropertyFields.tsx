import { useLanguage } from './i18n'

type Props = {
  name: string
  cameraCode: string
  enabled: boolean
  reconnectDelaySec: number
  onName: (value: string) => void
  onCameraCode: (value: string) => void
  onEnabled: (value: boolean) => void
  onReconnectDelay: (value: number) => void
}

export function validReconnectDelay(seconds: number) {
  return Number.isInteger(seconds) && seconds >= 1 && seconds <= 120
}

export function CameraPropertyFields(props: Props) {
  const { language } = useLanguage()
  const fa = language === 'fa'
  return <>
    <label className="field" translate="no">
      <span>{fa ? 'نام دوربین' : 'Camera name'}</span>
      <input value={props.name} onChange={event => props.onName(event.target.value)} />
    </label>
    <label className="field" translate="no">
      <span>{fa ? 'کد دوربین' : 'Camera code'} <small>· {fa ? 'اختیاری' : 'Optional'}</small></span>
      <input dir="ltr" value={props.cameraCode} onChange={event => props.onCameraCode(event.target.value)} />
    </label>
    <label className="field" translate="no">
      <span>{fa ? 'فاصلهٔ اتصال مجدد (ثانیه)' : 'Reconnect delay (seconds)'}</span>
      <input type="number" min={1} max={120} step={1} value={Number.isFinite(props.reconnectDelaySec) ? props.reconnectDelaySec : ''}
        aria-invalid={!validReconnectDelay(props.reconnectDelaySec)}
        onChange={event => props.onReconnectDelay(event.target.valueAsNumber)} />
    </label>
    <label className="check-field" translate="no">
      <input type="checkbox" checked={props.enabled} onChange={event => props.onEnabled(event.target.checked)} />
      <span>{fa ? 'دوربین فعال باشد' : 'Camera enabled'}</span>
    </label>
  </>
}
