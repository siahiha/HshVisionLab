export type DatabaseMaintenanceSettings = {
  enabled: boolean; intervalDays: number; localTime: string; minimumFreeMb: number;
  minimumFreePercent: number; events: boolean; identity: boolean;
}
export type DatabaseFileStatus = {
  id: string; fileName: string; state: string; sizeBytes: number; walBytes: number;
  freeBytes: number; logicalBytes: number; autoVacuum: number; beforeBytes: number | null;
  reclaimedBytes: number; error: string | null;
}
export type DatabaseMaintenanceStatus = {
  state: string; isRunning: boolean; startedAtUtc: string | null; finishedAtUtc: string | null;
  nextRunAtUtc: string | null; currentDatabase: string | null; databases: DatabaseFileStatus[]; error: string | null;
}
export type DatabaseMaintenanceResponse = {
  revision: number; settings: DatabaseMaintenanceSettings; status: DatabaseMaintenanceStatus;
}

export function maintenanceState(state: string, fa: boolean) {
  const labels: Record<string, [string, string]> = {
    Idle: ['آماده', 'Idle'], Ready: ['آماده', 'Ready'], Pending: ['در انتظار', 'Pending'],
    Running: ['در حال کوچک‌سازی', 'Shrinking'], Cancelling: ['در حال لغو…', 'Cancelling…'],
    Cancelled: ['لغو شد', 'Cancelled'], Completed: ['انجام شد', 'Completed'], Skipped: ['نیاز نیست', 'Not needed'],
    Deferred: ['به تعویق افتاد', 'Deferred'], Partial: ['بخشی انجام شد', 'Partially completed'],
    Failed: ['ناموفق', 'Failed'], Missing: ['فایل موجود نیست', 'File not found'], Interrupted: ['متوقف شد', 'Interrupted'],
  }
  return labels[state]?.[fa ? 0 : 1] ?? state
}
export function maintenanceError(code: string | null | undefined, fa: boolean) {
  const labels: Record<string, [string, string]> = {
    database_busy: ['دیتابیس مشغول است.', 'Database is busy.'],
    checkpoint_busy: ['آزادسازی فایل WAL به تعویق افتاد؛ دیتابیس در حال استفاده است.', 'WAL reclamation deferred; the database is in use.'],
    time_budget: ['مهلت عملیات تمام شد؛ اجرای دوباره لازم است.', 'Time limit reached; another run is needed.'],
    disk_full: ['فضای خالی دیسک کافی نیست.', 'Insufficient free disk space.'],
    database_invalid: ['ساختار دیتابیس نیاز به بررسی دارد.', 'The database needs an integrity check.'],
    file_access: ['دسترسی به فایل ناموفق بود.', 'File access failed.'],
    state_write_failed: ['ذخیره وضعیت زمان‌بندی ناموفق بود.', 'Could not save the schedule state.'],
  }
  if (!code) return ''
  return labels[code]?.[fa ? 0 : 1] ?? (fa ? 'عملیات دیتابیس ناموفق بود.' : 'Database operation failed.')
}
