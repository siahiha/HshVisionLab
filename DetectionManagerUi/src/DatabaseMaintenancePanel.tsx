import { useEffect, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Database, Play, Save, X } from 'lucide-react'
import { api, ApiError } from './api'
import { useLanguage } from './i18n'
import { maintenanceError, maintenanceState } from './databaseMaintenance'
import type { DatabaseMaintenanceSettings } from './databaseMaintenance'
import { ActionBar } from './ActionBar'

export function DatabaseMaintenancePanel() {
  const { language } = useLanguage()
  const fa = language === 'fa'
  const client = useQueryClient()
  const query = useQuery({ queryKey: ['database-maintenance'], queryFn: api.databaseMaintenance,
    refetchInterval: q => q.state.data?.status.isRunning ? 1000 : 10_000 })
  const [draft, setDraft] = useState<DatabaseMaintenanceSettings>()
  const [revision, setRevision] = useState(-1)
  useEffect(() => {
    if (query.data && query.data.revision !== revision) {
      setDraft({ ...query.data.settings }); setRevision(query.data.revision)
    }
  }, [query.data, revision])
  const refresh = async () => { await query.refetch() }
  const save = useMutation({ mutationFn: () => api.saveDatabaseMaintenance(revision, draft!), onSuccess: async () => {
    await client.invalidateQueries({ queryKey: ['settings'] }); await refresh()
  } })
  const run = useMutation({ mutationFn: api.runDatabaseMaintenance, onSettled: refresh, retry: false })
  const cancel = useMutation({ mutationFn: api.cancelDatabaseMaintenance, onSettled: refresh, retry: false })
  const error = save.error ?? run.error ?? cancel.error
  const status = query.data?.status
  const dirty = JSON.stringify(draft) !== JSON.stringify(query.data?.settings)
  const text = (persian: string, english: string) => fa ? persian : english
  const bytes = (value: number) => `${(value / 1024 / 1024).toLocaleString(fa ? 'fa-IR' : 'en-US', { maximumFractionDigits: 1 })} MB`
  const date = (value: string | null) => value ? new Date(value).toLocaleString(fa ? 'fa-IR' : 'en-US') : '—'
  const update = (next: Partial<DatabaseMaintenanceSettings>) => setDraft({ ...draft!, ...next })
  if (!draft || !status) return <div className="panel maintenance-results" role="status">{query.error instanceof ApiError && query.error.status === 404
    ? text('این قابلیت به نسخهٔ جدید سرویس نیاز دارد.', 'This feature requires the updated service.')
    : query.isError ? text('دریافت وضعیت دیتابیس ناموفق بود.', 'Could not load database status.') : text('در حال دریافت…', 'Loading…')}</div>
  return <div className="database-maintenance">
    <form id="maintenance-schedule" className="panel maintenance-schedule" onSubmit={event => { event.preventDefault(); save.mutate() }}>
      <div className="panel-head"><h3>{text('کوچک‌سازی دوره‌ای', 'Scheduled shrinking')}</h3>
        <label className="maintenance-check"><input type="checkbox" checked={draft.enabled} onChange={e => update({ enabled: e.target.checked })} />{text('فعال', 'Enabled')}</label>
      </div>
      <div className="maintenance-fields">
        <label>{text('تکرار (روز)', 'Repeat (days)')}<input type="number" min={1} max={30} required value={draft.intervalDays} onChange={e => update({ intervalDays: Number(e.target.value) })} /></label>
        <label>{text('ساعت محلی سرویس', 'Service local time')}<input type="time" required value={draft.localTime} onChange={e => update({ localTime: e.target.value })} /></label>
        <label>{text('حداقل فضای آزاد (MB)', 'Minimum free space (MB)')}<input type="number" min={1} max={102400} required value={draft.minimumFreeMb} onChange={e => update({ minimumFreeMb: Number(e.target.value) })} /></label>
        <label>{text('حداقل فضای آزاد (٪)', 'Minimum free space (%)')}<input type="number" min={1} max={90} required value={draft.minimumFreePercent} onChange={e => update({ minimumFreePercent: Number(e.target.value) })} /></label>
      </div>
      <div className="maintenance-selection">
        <label className="maintenance-check"><input type="checkbox" checked={draft.events} onChange={e => update({ events: e.target.checked })} />{text('رخدادها', 'Events')}</label>
        <label className="maintenance-check"><input type="checkbox" checked={draft.identity} onChange={e => update({ identity: e.target.checked })} />{text('افراد، چهره و کف دست', 'People, faces and palms')}</label>
      </div>
      <ActionBar><button type="submit" form="maintenance-schedule" className="button primary" disabled={save.isPending || !dirty || (!draft.events && !draft.identity)}><Save size={16} />{text('ذخیره زمان‌بندی', 'Save schedule')}</button>
        {save.isSuccess && !dirty && <span role="status">{text('ذخیره شد', 'Saved')}</span>}
      </ActionBar>
    </form>
    <section className="panel maintenance-results">
      <div className="panel-head"><h3>{text('دیتابیس‌ها', 'Databases')}</h3><span role="status">{maintenanceState(status.state, fa)}</span></div>
      <ActionBar>
        <button type="button" className="button soft" disabled={status.isRunning || run.isPending || dirty || (!draft.events && !draft.identity)} onClick={() => { cancel.reset(); run.mutate() }}><Play size={16} />{text('کوچک‌سازی اکنون', 'Shrink now')}</button>
        {status.isRunning && <button type="button" className="button danger" disabled={cancel.isPending || status.state === 'Cancelling'} onClick={() => cancel.mutate()}><X size={16} />{text('لغو عملیات', 'Cancel operation')}</button>}
      </ActionBar>
      {status.isRunning && <progress aria-label={text('کوچک‌سازی دیتابیس', 'Database shrinking')} />}
      {(query.isError || error) && <p role="alert">{error instanceof ApiError && error.status === 409
        ? text('تنظیمات تغییر کرده یا عملیات دیگری در حال اجراست؛ وضعیت را دوباره بررسی کنید.', 'Settings changed or another operation is running; check the current status.')
        : text('ارتباط با سرویس ناموفق بود؛ در حال بررسی وضعیت…', 'Service request failed; checking status…')}</p>}
      {status.error && <p role="alert">{maintenanceError(status.error, fa)}</p>}
      <div className="maintenance-files">{status.databases.map(file => <article key={file.id} className="maintenance-file">
        <div className="maintenance-file-head"><Database size={18} /><h4>{file.id === 'events' ? text('رخدادها', 'Events') : text('هویت‌ها', 'Identities')}</h4><span>{maintenanceState(file.state, fa)}</span></div>
        <code dir="ltr">{file.fileName}</code>
        <dl><div><dt>{text('حجم فایل', 'File size')}</dt><dd dir="ltr">{bytes(file.sizeBytes)}</dd></div>
          <div><dt>{text('فضای قابل آزادسازی', 'Reclaimable space')}</dt><dd dir="ltr">{bytes(file.freeBytes)}</dd></div>
          <div><dt>{text('حجم WAL', 'WAL size')}</dt><dd dir="ltr">{bytes(file.walBytes)}</dd></div>
          <div><dt>{text('آزادشده در اجرای اخیر', 'Reclaimed in last run')}</dt><dd dir="ltr">{bytes(file.reclaimedBytes)}</dd></div></dl>
        {file.error && <p role="alert">{maintenanceError(file.error, fa)}</p>}
      </article>)}</div>
      <dl className="maintenance-dates"><div><dt>{text('اجرای بعدی', 'Next run')}</dt><dd>{date(status.nextRunAtUtc)}</dd></div><div><dt>{text('پایان اجرای اخیر', 'Last finished')}</dt><dd>{date(status.finishedAtUtc)}</dd></div></dl>
    </section>
  </div>
}
