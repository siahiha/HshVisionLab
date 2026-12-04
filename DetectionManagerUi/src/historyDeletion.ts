import type { EventDeletionStatus, RejectedPlateDeletionRequest } from './api'

type Transport<Selection> = {
  startEventDeletion(selection: Selection, id: string): Promise<EventDeletionStatus>
  eventDeletion(id: string): Promise<EventDeletionStatus>
  cancelEventDeletion(id: string): Promise<EventDeletionStatus>
}
export function rejectedPlateDateRange(fromDay: string, toDay: string): RejectedPlateDeletionRequest | undefined {
  if (!fromDay || !toDay || fromDay > toDay) return
  const start = new Date(`${fromDay}T00:00:00`)
  const end = new Date(`${toDay}T23:59:59.999`)
  if (!Number.isFinite(start.getTime()) || !Number.isFinite(end.getTime())) return
  // The service stores .NET ticks. Include the last fraction of the local end day.
  return { scope: 'range', fromUtc: start.toISOString(), toUtc: end.toISOString().replace('999Z', '9999999Z') }
}
const pause = (ms: number) => new Promise<void>(resolve => setTimeout(resolve, ms))
function operationId() {
  // getRandomValues also works on LAN HTTP, where randomUUID is unavailable.
  const bytes = crypto.getRandomValues(new Uint8Array(16))
  bytes[6] = (bytes[6] & 15) | 64
  bytes[8] = (bytes[8] & 63) | 128
  const hex = Array.from(bytes, value => value.toString(16).padStart(2, '0')).join('')
  // System.Text.Json's Guid reader requires the canonical 8-4-4-4-12 form.
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`
}

export function deletionFailureMessage(status: EventDeletionStatus, language: string) {
  if (language !== 'fa') return status.error || 'History deletion failed.'
  switch (status.httpStatus) {
    case 400: return 'درخواست حذف نامعتبر است (خطای ۴۰۰).'
    case 401: case 403: return 'اجازهٔ حذف صادر نشد؛ دسترسی به سرویس را بررسی کنید.'
    case 404: return 'عملیات حذف در سرویس در دسترس نیست (خطای ۴۰۴).'
    case 409: return 'درخواست حذف با عملیات دیگری تداخل دارد؛ کمی بعد دوباره تلاش کنید.'
    default: return 'سرویس نتوانست عملیات حذف را کامل کند.'
  }
}

// A stable client ID makes retries safe if the start response is lost. Cancel
// stays pending until the server acknowledges it; hiding the dialog is not cancel.
export class HistoryDeletionSession<Selection> {
  private started = false
  private cancelRequested = false
  private cancelAcknowledged = false
  private cancelling = false
  private status: EventDeletionStatus

  constructor(private transport: Transport<Selection>, private changed: (status: EventDeletionStatus, connectionLost: boolean) => void,
    id = operationId(), private delay = pause) {
    this.status = { id, state: 'Preparing', totalCount: null, processedCount: 0, deletedCount: 0, isFinished: false }
  }

  private publish(status: EventDeletionStatus, connectionLost = false) {
    if (this.status.isFinished) return
    status = { ...status, totalCount: status.totalCount ?? this.status.totalCount,
      processedCount: Math.max(status.processedCount, this.status.processedCount),
      deletedCount: Math.max(status.deletedCount, this.status.deletedCount) }
    this.status = this.cancelRequested && !status.isFinished ? { ...status, state: 'Cancelling' } : status
    this.changed(this.status, connectionLost)
  }

  cancel() {
    if (this.status.isFinished) return
    this.cancelRequested = true
    this.publish(this.status)
    void this.sendCancel()
  }

  private async sendCancel() {
    if (!this.started || this.cancelling || this.cancelAcknowledged || !this.cancelRequested || this.status.isFinished) return
    this.cancelling = true
    try {
      const status = await this.transport.cancelEventDeletion(this.status.id)
      this.cancelAcknowledged = true
      this.publish(status)
    } catch { this.publish(this.status, true) }
    finally { this.cancelling = false }
  }

  async run(selection: Selection): Promise<EventDeletionStatus> {
    this.publish(this.status)
    while (!this.status.isFinished) {
      try {
        const status = this.started
          ? await this.transport.eventDeletion(this.status.id)
          : await this.transport.startEventDeletion(selection, this.status.id)
        this.started = true
        this.publish(status)
        await this.sendCancel()
      } catch (error) {
        const code = (error as { status?: number }).status
        if (code && code >= 400 && code < 500) {
          this.publish({ ...this.status, state: 'Failed', isFinished: true, httpStatus: code, error: error instanceof Error ? error.message : 'Deletion request failed.' })
          break
        }
        // Keep the operation ID and retry status/start after transient failures.
        // The popup remains cancellable while the connection recovers.
        this.publish(this.status, true)
        await this.delay(1000)
      }
      if (!this.status.isFinished) await this.delay(250)
    }
    return this.status
  }
}
