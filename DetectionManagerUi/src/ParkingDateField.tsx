import { useId, useMemo, useState } from 'react'
import DatePicker, { DateObject } from 'react-multi-date-picker'
import gregorian from 'react-date-object/calendars/gregorian'
import persian from 'react-date-object/calendars/persian'
import english from 'react-date-object/locales/gregorian_en'
import farsi from 'react-date-object/locales/persian_fa'

type Props = { label: string; locale: string; day: string; onChange: (day: string) => void }

export function ParkingDateField({ label, locale, day, onChange }: Props) {
  const id = useId()
  const [draft, setDraft] = useState<string | null>(null)
  const fa = locale.startsWith('fa')
  const calendar = fa ? persian : gregorian
  const language = fa ? farsi : english
  const format = 'YYYY/MM/DD'
  const selected = useMemo(() => day ? new DateObject({ date: day, format: 'YYYY-MM-DD', calendar: gregorian })
    .convert(calendar, language) : null, [day, calendar, language])
  const apply = (value: DateObject | null) => onChange(value?.isValid
    ? new DateObject(value).convert(gregorian, english).format('YYYY-MM-DD') : '')

  function typeDate(text: string) {
    setDraft(text)
    const digits = text.trim().replace(/[۰-۹]/g, c => String(c.charCodeAt(0) - 0x06f0))
      .replace(/[٠-٩]/g, c => String(c.charCodeAt(0) - 0x0660))
    const match = /^(\d{4})\/(\d{1,2})\/(\d{1,2})$/.exec(digits)
    if (!match) return apply(null)
    const [, year, month, date] = match
    const value = new DateObject({ calendar, year: +year, month: +month, day: +date })
    // DateObject rolls an overflowing day or month into the next one.
    apply(value.year === +year && value.month.number === +month && value.day === +date ? value : null)
  }

  return <div className="parking-date-field">
    <label htmlFor={id}>{label}</label>
    <DatePicker calendar={calendar} locale={language} value={selected} format={format}
      portal onOpenPickNewDate={false} calendarPosition={fa ? 'bottom-right' : 'bottom-left'}
      onChange={value => { setDraft(null); apply(value) }}
      render={(_, openCalendar) => <input id={id} dir="ltr" type="text" autoComplete="off"
        placeholder={format} value={draft ?? selected?.format(format) ?? ''}
        aria-invalid={draft !== null && !day} onChange={e => typeDate(e.target.value)}
        onFocus={openCalendar} onClick={openCalendar}
        onBlur={() => { if (day) setDraft(null) }}
        onKeyDown={e => { if (e.key === 'ArrowDown') { e.preventDefault(); openCalendar() } }} />}
    />
  </div>
}
