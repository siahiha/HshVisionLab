import { useEffect, useId, useRef, useState, type FormEvent } from 'react'
import { validParkingDiscoveryOptions, type ParkingDiscoveryOptions } from './parking'
import type { ParkingText } from './ParkingMap'

export function ParkingDiscoveryDialog({ initial, t, dir, onConfirm, onCancel }: {
  initial: ParkingDiscoveryOptions; t: ParkingText; dir: 'rtl' | 'ltr';
  onConfirm: (options: ParkingDiscoveryOptions) => void; onCancel: () => void;
}) {
  const dialog = useRef<HTMLDialogElement>(null)
  const [values, setValues] = useState(() => ({ ...initial }))
  const [invalid, setInvalid] = useState<keyof ParkingDiscoveryOptions | null>(null)
  const titleId = useId(), errorId = useId()
  useEffect(() => {
    const element = dialog.current!
    const previous = document.activeElement instanceof HTMLElement ? document.activeElement : null
    element.showModal()
    return () => { element.close(); if (previous?.isConnected) previous.focus({ preventScroll: true }) }
  }, [])
  const change = (next: Partial<ParkingDiscoveryOptions>) => { setValues(current => ({ ...current, ...next })); setInvalid(null) }
  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (!validParkingDiscoveryOptions(values)) {
      const field = !validParkingDiscoveryOptions({ ...values, startNumber: 1, durationSeconds: 10 }) ? 'label'
        : !validParkingDiscoveryOptions({ ...values, label: 'A', durationSeconds: 10 }) ? 'startNumber' : 'durationSeconds'
      setInvalid(field)
      dialog.current?.querySelector<HTMLInputElement>(`input[name="${field}"]`)?.focus()
      return
    }
    onConfirm({ ...values, label: values.label.trim() })
  }
  const error = invalid === 'label' ? t('یک برچسب معتبر با حداکثر ۳۲ نویسه وارد کنید.', 'Enter a valid label of up to 32 characters.')
    : invalid === 'startNumber' ? t('شمارهٔ شروع باید عددی صحیح از ۱ تا ۱٬۰۰۰٬۰۰۰٬۰۰۰ باشد.', 'The start number must be a whole number from 1 to 1,000,000,000.')
      : t('مدت بررسی باید عددی صحیح از ۵ تا ۳۰ ثانیه باشد.', 'The duration must be a whole number from 5 to 30 seconds.')
  return <dialog ref={dialog} className="parking-discovery-dialog" dir={dir} aria-labelledby={titleId}
    onCancel={event => { event.preventDefault(); onCancel() }}>
    <form noValidate onSubmit={submit}>
      <h2 id={titleId}>{t('تعریف خودکار', 'Auto define')}</h2>
      <div className="parking-discovery-fields">
        <label>{t('برچسب', 'Label')}<input name="label" value={values.label} maxLength={32} dir="auto" autoComplete="off"
          aria-invalid={invalid === 'label'} aria-describedby={invalid === 'label' ? errorId : undefined}
          onChange={event => change({ label: event.target.value })} /></label>
        <label>{t('شمارهٔ شروع', 'Start number')}<input name="startNumber" type="number" min={1} max={1_000_000_000} step={1}
          value={Number.isFinite(values.startNumber) ? values.startNumber : ''} aria-invalid={invalid === 'startNumber'}
          aria-describedby={invalid === 'startNumber' ? errorId : undefined} onChange={event => change({ startNumber: event.target.valueAsNumber })} /></label>
        <label>{t('مدت (ثانیه)', 'Duration (s)')}<input name="durationSeconds" type="number" min={5} max={30} step={1}
          value={Number.isFinite(values.durationSeconds) ? values.durationSeconds : ''} aria-invalid={invalid === 'durationSeconds'}
          aria-describedby={invalid === 'durationSeconds' ? errorId : undefined} onChange={event => change({ durationSeconds: event.target.valueAsNumber })} /></label>
        {invalid && <span id={errorId} className="parking-discovery-error" role="alert">{error}</span>}
      </div>
      <footer className="parking-discovery-footer">
        <button type="button" className="button soft" onClick={onCancel}>{t('انصراف', 'Cancel')}</button>
        <button type="submit" className="button primary">{t('تأیید و آغاز', 'Confirm and start')}</button>
      </footer>
    </form>
  </dialog>
}
