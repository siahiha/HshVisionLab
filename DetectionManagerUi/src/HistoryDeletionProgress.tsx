import { useEffect, useId, useRef } from 'react'
import type { EventDeletionStatus } from './api'
import { useLanguage } from './i18n'
import { deletionFailureMessage } from './historyDeletion'

export function HistoryDeletionProgress({ status, connectionLost, onCancel, onClose }: {
  status: EventDeletionStatus; connectionLost: boolean; onCancel: () => void; onClose: () => void
}) {
  const { language } = useLanguage()
  const fa = language === 'fa'
  const dialog = useRef<HTMLDialogElement>(null)
  const titleId = useId()
  const percent = status.totalCount === null ? undefined : status.totalCount === 0
    ? (status.isFinished ? 100 : 0) : Math.min(100, Math.floor(status.processedCount * 100 / status.totalCount))
  const titles = {
    Preparing: fa ? 'آماده‌سازی حذف' : 'Preparing deletion', Running: fa ? 'در حال حذف' : 'Deleting records',
    Cancelling: fa ? 'در حال لغو…' : 'Cancelling…', Cancelled: fa ? 'حذف لغو شد' : 'Deletion cancelled',
    Completed: fa ? 'حذف کامل شد' : 'Deletion complete', Failed: fa ? 'حذف ناموفق بود' : 'Deletion failed',
  }
  const number = (value: number) => value.toLocaleString(fa ? 'fa-IR' : 'en-US')
  useEffect(() => {
    const element = dialog.current!
    const previousFocus = document.activeElement instanceof HTMLElement ? document.activeElement : null
    element.showModal()
    return () => { element.close(); if (previousFocus?.isConnected) previousFocus.focus({ preventScroll: true }) }
  }, [])
  return <dialog ref={dialog} className="history-delete-dialog history-delete-progress" aria-labelledby={titleId}
    dir={fa ? 'rtl' : 'ltr'} onCancel={event => { event.preventDefault(); status.isFinished ? onClose() : onCancel() }}>
    <div className="history-progress-heading"><h2 id={titleId}>{titles[status.state]}</h2><strong>{percent === undefined ? '—' : `${number(percent)}${fa ? '٪' : '%'}`}</strong></div>
    <progress max={100} value={percent} aria-label={fa ? 'پیشرفت حذف' : 'Deletion progress'} />
    <div className="history-progress-count" role="status" aria-live="polite"><span>{fa ? 'حذف‌شده' : 'Deleted'}</span><b>{number(status.deletedCount)} {fa ? 'رکورد' : 'records'}</b></div>
    {connectionLost && !status.isFinished && <p role="alert">{fa ? 'ارتباط با سرویس قطع است؛ در حال اتصال مجدد…' : 'Connection lost. Reconnecting…'}</p>}
    {status.state === 'Failed' && <p role="alert">{deletionFailureMessage(status, language)}</p>}
    <div className="history-delete-dialog-actions">
      {status.isFinished
        ? <button type="button" className="button ghost" onClick={onClose}>{fa ? 'بستن' : 'Close'}</button>
        : <button type="button" className="button danger" disabled={status.state === 'Cancelling'} onClick={onCancel}>{status.state === 'Cancelling' ? (fa ? 'در حال لغو…' : 'Cancelling…') : (fa ? 'لغو حذف' : 'Cancel deletion')}</button>}
    </div>
  </dialog>
}
