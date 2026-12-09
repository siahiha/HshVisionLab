import { useId, useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Minus, Plus, RefreshCw } from 'lucide-react'
import { DataTable } from 'primereact/datatable'
import { Column } from 'primereact/column'
import { AuthenticatedImage } from './AuthenticatedImage'
import { ParkingDateField } from './ParkingDateField'
import { parkingApi, parkingDateRange, type ParkingDateRange, type PresenceGroup, type PresenceMerge } from './parking'
import type { ParkingText } from './ParkingMap'

type HistoryProps = { cameraId: string; locale: string; t: ParkingText }

export function ParkingHistory(props: HistoryProps) {
  const [presence, setPresence] = useState(false)
  const [mergeMode, setMergeMode] = useState<PresenceMerge['mode']>('ShortEmpty')
  const [minutes, setMinutes] = useState('5')
  const minutesId = useId()
  const [expandedSpots, setExpandedSpots] = useState<Set<string>>(() => new Set())
  function changeMinutes(value: string) {
    const digits = value.replace(/[۰-۹]/g, c => String(c.charCodeAt(0) - 0x06f0))
      .replace(/[٠-٩]/g, c => String(c.charCodeAt(0) - 0x0660))
    setMinutes(digits)
    if (mergeMode === 'None' && /^\d+$/.test(digits) && Number(digits) > 0 && Number(digits) <= 2147483647)
      setMergeMode('ShortEmpty')
  }
  const merge = { mode: mergeMode, minutes: Number(minutes) }
  const validMinutes = /^\d+$/.test(minutes) && merge.minutes > 0 && merge.minutes <= 2147483647
  function stepMinutes(step: number) {
    changeMinutes(String(Math.max(1, Math.min(2147483647, (validMinutes ? merge.minutes : 5) + step))))
  }
  const [days, setDays] = useState(() => {
    const now = new Date()
    const today = [now.getFullYear(), String(now.getMonth() + 1).padStart(2, '0'), String(now.getDate()).padStart(2, '0')].join('-')
    return { from: today, to: today }
  })
  const range = parkingDateRange(days.from, days.to)
  const { t } = props
  return <div className="parking-history">
    <div className="parking-editor-tabs">
      <button type="button" aria-pressed={!presence} onClick={() => setPresence(false)}>{t('تغییر وضعیت‌ها', 'Status changes')}</button>
      <button type="button" aria-pressed={presence} onClick={() => setPresence(true)}>{t('مدت حضور', 'Time present')}</button>
    </div>
    <div className="parking-history-dates" key={props.locale}>
      <ParkingDateField label={t('از تاریخ', 'From date')} locale={props.locale} day={days.from}
        onChange={from => setDays(old => ({ ...old, from }))} />
      <ParkingDateField label={t('تا تاریخ', 'To date')} locale={props.locale} day={days.to}
        onChange={to => setDays(old => ({ ...old, to }))} />
      {presence && <>
        <label className="parking-date-field">{t('ادغام بازه‌ها', 'Merge intervals')}
          <select value={mergeMode} onChange={e => setMergeMode(e.target.value as PresenceMerge['mode'])}>
            <option value="None">{t('بدون ادغام', 'Off')}</option>
            <option value="ShortEmpty">{t('نادیده گرفتن خالیِ کوتاه', 'Ignore short vacancies')}</option>
            <option value="ShortOccupied">{t('نادیده گرفتن حضور کوتاه', 'Ignore short stays')}</option>
            <option value="Both">{t('هر دو جهت', 'Both directions')}</option>
          </select>
        </label>
        <div className="parking-date-field parking-merge-minutes">
          <label htmlFor={minutesId}>{t('کمتر از (دقیقه)', 'Shorter than (minutes)')}</label>
          <div dir="ltr">
            <button type="button" className="button" aria-label={t('کاهش دقیقه', 'Decrease minutes')}
              disabled={validMinutes && merge.minutes === 1} onClick={() => stepMinutes(-1)}>−</button>
            <input id={minutesId} type="text" inputMode="numeric" role="spinbutton" aria-valuemin={1}
              aria-valuemax={2147483647} aria-valuenow={validMinutes ? merge.minutes : undefined}
              aria-invalid={!validMinutes} value={minutes} onChange={e => changeMinutes(e.target.value)}
              onKeyDown={e => {
                if (e.key === 'ArrowUp' || e.key === 'ArrowDown') {
                  e.preventDefault()
                  stepMinutes(e.key === 'ArrowUp' ? 1 : -1)
                }
              }} />
            <button type="button" className="button" aria-label={t('افزایش دقیقه', 'Increase minutes')}
              disabled={validMinutes && merge.minutes === 2147483647} onClick={() => stepMinutes(1)}>+</button>
          </div>
        </div>
      </>}
    </div>
    {!range ? <p className="parking-error" role="alert">{t('بازهٔ تاریخ معتبر وارد کنید.', 'Enter a valid date range.')}</p>
      : presence && !validMinutes
        ? <p className="parking-error" role="alert">{t('دقیقه را به‌صورت عدد صحیح مثبت وارد کنید.', 'Enter a positive whole number of minutes.')}</p>
      : presence ? <PresenceHistory key={[days.from, days.to, merge.mode, merge.minutes].join('/')} {...props} range={range}
          merge={merge} expandedSpots={expandedSpots} setExpandedSpots={setExpandedSpots} />
      : <EventHistory key={days.from + days.to} {...props} range={range} />}
  </div>
}

function PresenceHistory({ cameraId, locale, t, range, merge, expandedSpots, setExpandedSpots }: HistoryProps & {
  range: ParkingDateRange; merge: PresenceMerge; expandedSpots: Set<string>; setExpandedSpots: (spots: Set<string>) => void
}) {
  const [page, setPage] = useState<{ offset: number; through: number | null }>({ offset: 0, through: null })
  const report = useQuery({ queryKey: ['parking', 'presenceGroups', cameraId, range, merge, page.offset, page.through],
    queryFn: ({ signal }) => parkingApi.presenceGroups(cameraId, page.offset, page.through, signal, range, merge), gcTime: 0, retry: false })
  const data = report.data
  const date = new Intl.DateTimeFormat(locale, { dateStyle: 'short', timeStyle: 'medium' })
  const number = new Intl.NumberFormat(locale, { minimumIntegerDigits: 2, useGrouping: false })
  const duration = (ms: number) => {
    const seconds = Math.floor(ms / 1000)
    return <bdi dir="ltr">{[Math.floor(seconds / 3600), Math.floor(seconds / 60) % 60, seconds % 60].map(n => number.format(n)).join(':')}</bdi>
  }
  const time = (utc: string) => <time dateTime={utc}>{date.format(new Date(utc))}</time>
  return <>
    <header className="parking-history-head"><h3>{t('گزارش مدت حضور', 'Presence report')}</h3>
      <button type="button" className="button" disabled={report.isFetching} onClick={() => {
        if (page.through === null) void report.refetch()
        else setPage({ offset: 0, through: null })
      }}><RefreshCw size={14} />{t('تازه‌سازی', 'Refresh')}</button></header>
    {report.isLoading && <p role="status">{t('در حال دریافت…', 'Loading…')}</p>}
    {report.isError && <p className="parking-error" role="alert">{t('گزارش دریافت نشد.', 'Could not load report.')}</p>}
    {data && <DataTable className="app-grid" value={data.items} dataKey="spotId" size="small" showGridlines rowHover
      tableStyle={{ minWidth: '440px' }} aria-label={t('مدت حضور', 'Time present')}
      emptyMessage={t('دوره‌ای ثبت نشده است.', 'No recorded periods.')}
      expandedRows={Object.fromEntries([...expandedSpots].map(id => [id, true]))}
      onRowToggle={event => setExpandedSpots(new Set(Object.keys(event.data)))}
      collapsedRowIcon={<Plus size={12} />} expandedRowIcon={<Minus size={12} />}
      rowExpansionTemplate={(group: PresenceGroup) => <SpotPresence key={data.through + ':' + group.spotId}
        group={group} cameraId={cameraId} range={range} merge={merge} through={data.through} t={t} duration={duration} time={time} />}
      footer={<div className="app-grid-total"><span>{t('جمع کل حضور', 'Total time present')}</span><strong>{duration(data.totalMs)}</strong></div>}>
      <Column expander style={{ width: 38 }} />
      <Column field="spotName" header={t('جایگاه', 'Spot')} body={(group: PresenceGroup) => <bdi>{group.spotName}</bdi>} />
      <Column header={t('جمع حضور (ساعت:دقیقه:ثانیه)', 'Total (h:mm:ss)')}
        style={{ width: 220 }} body={(group: PresenceGroup) => duration(group.totalMs)} />
    </DataTable>}
    {data && (page.offset > 0 || data.nextOffset !== null) && <nav className="parking-history-pages">
      <button className="button" disabled={!page.offset} onClick={() => setPage({offset: Math.max(0, page.offset - 50), through: data.through})}>{t('قبلی', 'Previous')}</button>
      <button className="button" disabled={data.nextOffset === null} onClick={() => { if (data.nextOffset !== null) setPage({offset: data.nextOffset, through: data.through}) }}>{t('بعدی', 'Next')}</button>
    </nav>}
  </>
}

function SpotPresence({ group, cameraId, range, merge, through, t, duration, time }: {
  group: PresenceGroup; cameraId: string; range: ParkingDateRange; merge: PresenceMerge; through: number; t: ParkingText
  duration: (ms: number) => React.ReactNode; time: (utc: string) => React.ReactNode
}) {
  const [offset, setOffset] = useState(0)
  const details = useQuery({ queryKey: ['parking', 'spotPresence', cameraId, range, merge, through, group.spotId, offset],
    queryFn: ({ signal }) => parkingApi.presence(cameraId, offset, through, signal, range, group.spotId, merge),
    gcTime: 0, retry: false })
  const next = details.data?.nextOffset
  return <div className="app-grid-details">
      {details.isLoading && <p role="status">{t('در حال دریافت…', 'Loading…')}</p>}
      {details.isError && <p role="alert">{t('جزئیات دریافت نشد.', 'Could not load details.')} <button className="button"
        onClick={() => void details.refetch()}>{t('تلاش دوباره', 'Retry')}</button></p>}
      {details.data && <DataTable className="app-grid" value={details.data.items} size="small" showGridlines rowHover
        tableStyle={{ minWidth: '650px' }} aria-label={t('جزئیات حضور', 'Presence details')}
        emptyMessage={t('دوره‌ای ثبت نشده است.', 'No recorded periods.')}>
        <Column header={t('نوع رصد', 'Monitoring type')} body={row => row.targetType === 'person' ? t('انسان', 'Person') : t('خودرو', 'Vehicle')} />
        <Column header={t('تاریخ و ساعت ورود', 'Arrival')} body={row => row.arrivalUtc ? time(row.arrivalUtc) : t('ورود ثبت نشده', 'Arrival unrecorded')} />
        <Column header={t('تاریخ و ساعت خروج', 'Departure')} body={row => row.departureUtc ? time(row.departureUtc) : t('خروج ثبت نشده', 'Departure unrecorded')} />
        <Column header={t('مدت حضور (ساعت:دقیقه:ثانیه)', 'Duration (h:mm:ss)')} body={row => row.durationMs === null ? '—' : duration(row.durationMs)} />
      </DataTable>}
      {(offset > 0 || next != null) && <nav className="parking-history-pages">
        <button type="button" className="button" disabled={!offset} onClick={() => setOffset(offset - 50)}>{t('جزئیات قبلی', 'Previous details')}</button>
        <button type="button" className="button" disabled={next == null} onClick={() => { if (next != null) setOffset(next) }}>{t('جزئیات بعدی', 'Next details')}</button>
      </nav>}
  </div>
}

function EventHistory({ cameraId, locale, t, range }: HistoryProps & { range: ParkingDateRange }) {
  const heading = useId()
  const [cursors, setCursors] = useState<number[]>([])
  const before = cursors.at(-1) ?? null
  const history = useQuery({
    queryKey: ['parking', 'history', cameraId, range, before],
    queryFn: ({ signal }) => parkingApi.history(cameraId, before, signal, range),
    gcTime: 0, retry: false,
  })
  const next = history.data?.nextBefore
  const photoLabel = (person: boolean) => person ? t('فرد هنگام حضور', 'Person on arrival') : t('خودرو هنگام پُر شدن', 'Vehicle when occupied')
  const date = new Intl.DateTimeFormat(locale, { dateStyle: 'short', timeStyle: 'medium' })
  const time = (utc: string) => <time dateTime={utc}>{date.format(new Date(utc))}</time>
  const refresh = () => {
    if (before === null) void history.refetch()
    else setCursors([])
  }
  return <section className="parking-history" aria-labelledby={heading}>
    <header className="parking-history-head">
      <h3 id={heading}>{t('تاریخچهٔ جایگاه‌ها', 'Spot history')}</h3>
      <button type="button" className="button" onClick={refresh} disabled={history.isFetching}>
        <RefreshCw size={14} />{t('تازه‌سازی', 'Refresh')}</button>
    </header>
    {history.isLoading && <p className="parking-empty" role="status">{t('در حال دریافت تاریخچه', 'Loading history')}</p>}
    {history.isError && <p className="parking-error" role="alert">{t('تاریخچه دریافت نشد.', 'Could not load history.')}</p>}
    {history.data?.items.length === 0 && <p className="parking-empty" role="status">{t('تغییر وضعیتی ثبت نشده است.', 'No status changes recorded.')}</p>}
    {!!history.data?.items.length && <DataTable className="app-grid" value={history.data.items} dataKey="id"
      size="small" showGridlines rowHover tableStyle={{ minWidth: '900px' }} aria-labelledby={heading}>
      <Column field="cameraName" header={t('دوربین', 'Camera')} body={event => <bdi>{event.cameraName}</bdi>} />
      <Column field="spotName" header={t('جایگاه', 'Spot')} body={event => <bdi>{event.spotName}</bdi>} />
      <Column header={t('نوع رصد', 'Monitoring type')} body={event => event.targetType === 'person' ? t('انسان', 'Person') : t('خودرو', 'Vehicle')} />
      <Column header={t('تغییر وضعیت', 'Status change')} body={event => <span className="parking-history-state" data-occupancy={event.state}>
            {event.targetType === 'person'
              ? (event.state === 'occupied' ? t('حاضر شد', 'Arrived') : t('غایب شد', 'Left'))
              : (event.state === 'occupied' ? t('پُر شد', 'Became occupied') : t('خالی شد', 'Became empty'))}</span>} />
      <Column header={t('اولین مشاهده', 'First observed')} body={event => time(event.firstObservedAtUtc)} />
      <Column header={t('زمان تأیید', 'Confirmed')} body={event => time(event.confirmedAtUtc)} />
      <Column header={t('عکس', 'Photo')} body={event => <div className="grid-photo">{event.hasPhoto
            ? <AuthenticatedImage path={parkingApi.photoPath(event.id)} label={photoLabel(event.targetType === 'person')} openable />
            : t('بدون عکس', 'No photo')}</div>} />
    </DataTable>}
    {(before !== null || next != null) && <nav className="parking-history-pages" aria-label={t('صفحه‌های تاریخچه', 'History pages')}>
      <button type="button" className="button" disabled={before === null} onClick={() => setCursors(old => old.slice(0, -1))}>
        {t('جدیدتر', 'Newer')}</button>
      <button type="button" className="button" disabled={next == null} onClick={() => { if (next != null) setCursors(old => [...old, next]) }}>
        {t('قدیمی‌تر', 'Older')}</button>
    </nav>}
  </section>
}
