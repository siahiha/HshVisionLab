// Isolated UI contract tests. Never connects to a service, real camera or saved settings.
import { createRoot } from 'react-dom/client'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { ActionBarOutlet, ActionBarProvider } from '../src/ActionBar'
import { DeleteConfirmationProvider } from '../src/DeleteConfirmation'
import { LanguageProvider, useLanguage } from '../src/i18n'
import { ParkingPage, ParkingSessionProvider } from '../src/ParkingPage'
import { newParkingCamera, type ParkingCamera } from '../src/parking'
import '../src/styles.css'

let camera: ParkingCamera = { ...newParkingCamera(), id: 'fixture', name: 'Camera', sourceKind: 'shared', sharedCameraId: 'fixture',
  enabled: false, model: 'fixture', revision: 1, spots: [{ id: 'old', name: 'Custom', x: .25, y: .5 }] }
const canvas = document.createElement('canvas'); canvas.width = 960; canvas.height = 540
const ctx = canvas.getContext('2d')!
ctx.fillStyle = '#303d49'; ctx.fillRect(0, 0, 960, 540)
ctx.strokeStyle = '#ddd'; ctx.lineWidth = 3
for (const x of [70, 480, 890]) { ctx.beginPath(); ctx.moveTo(x, 90); ctx.lineTo(x, 470); ctx.stroke() }
const jpeg = canvas.toDataURL('image/jpeg').split(',')[1]
let saves = 0, scans = 0, cancelled = false
let registered = true, deletions = 0, creations = 0
const sample = { status: 'ok', capturedAtUtc: new Date().toISOString(), lastSuccessUtc: null, jpeg, boxes: [
  { x: .1, y: .2, width: .3, height: .5, classId: 2, confidence: .9 },
  { x: .55, y: .2, width: .3, height: .5, classId: 2, confidence: .9 },
], spots: [] }
function liveScan(init: RequestInit | undefined) {
  scans++
  const number = scans, body = JSON.parse(String(init?.body))
  const encoder = new TextEncoder(), bytes = Uint8Array.from(atob(jpeg), value => value.charCodeAt(0))
  const result = { added: 1, updated: 1, needsReview: 1, samples: 5, sample,
    reviewBoxes: [{ x: .8, y: .2, width: .15, height: .3 }], spots: [
      { ...body.camera.spots[0], supportPoints: [{ id: 's1', x: .2, y: .4 }, { id: 's2', x: .3, y: .4 }, { id: 's3', x: .25, y: .6 }] },
      { id: 'new', name: 'B5', x: .65, y: .5, supportPoints: [{ id: 's4', x: .6, y: .4 }, { id: 's5', x: .7, y: .4 }, { id: 's6', x: .65, y: .6 }] },
    ] }
  let interval: ReturnType<typeof setInterval>, later: ReturnType<typeof setTimeout>, ended = false
  function clear() { ended = true; clearInterval(interval); clearTimeout(later) }
  return new Response(new ReadableStream({ start(controller) {
    function part(data: Uint8Array, type: string) {
      if (ended) return
      controller.enqueue(encoder.encode(`--scan\r\nContent-Type: ${type}\r\nContent-Length: ${data.length}\r\nX-Capture-Time: ${new Date().toISOString()}\r\n\r\n`))
      controller.enqueue(data); controller.enqueue(encoder.encode('\r\n'))
    }
    const message = (value: unknown) => part(encoder.encode(JSON.stringify(value)), 'application/json')
    message({ type: 'progress', update: { elapsedMilliseconds: 0, durationMilliseconds: 5000, samples: 0, phase: 'connecting', preview: null } })
    interval = setInterval(() => part(bytes, 'image/jpeg'), 30)
    init?.signal?.addEventListener('abort', () => { if (!ended) { cancelled = true; clear(); controller.error(new DOMException('Aborted', 'AbortError')) } }, { once: true })
    if (number === 1) return
    assert(body.options.label === 'B' && body.options.startNumber === 5 && body.options.durationSeconds === 5, 'naming and duration payload')
    later = setTimeout(() => {
      message({ type: 'progress', update: { elapsedMilliseconds: 3000, durationMilliseconds: 5000, samples: 3, phase: 'checking',
        preview: { ...result, sample: { ...sample, jpeg: null } } } })
      later = setTimeout(() => { message({ type: 'result', result }); clear(); controller.close() }, 600)
    }, 100)
  }, cancel() { clear() } }), { headers: { 'Content-Type': 'multipart/x-mixed-replace; boundary=scan' } })
}
window.fetch = async (input, init) => {
  const path = new URL(input instanceof Request ? input.url : String(input), location.href).pathname
  if (path.endsWith('/parking/options')) return Response.json({ sharedCameras: [{ id: 'fixture', name: 'Camera' }], models: ['fixture'], modelInputSizes: { fixture: [640] } })
  if (path.endsWith('/checkpoints') || path.endsWith('/parking/preview') || path.endsWith('/sample')) return Response.json(sample)
  if (path.endsWith('/live') && !path.endsWith('/parking/discover/live')) return new Response(null, { status: 503 })
  if (path.endsWith('/parking/cameras/' + camera.id) && init?.method === 'DELETE') {
    deletions++; registered = false; return new Response(null, { status: 204 })
  }
  if (path.endsWith('/parking/cameras/' + camera.id) && init?.method === 'PUT') {
    saves++; camera = { ...JSON.parse(String(init.body)), revision: camera.revision + 1 }; return Response.json(camera)
  }
  if (path.endsWith('/parking/cameras') && init?.method === 'POST') {
    creations++; camera = { ...JSON.parse(String(init.body)), revision: 1 }; registered = true; return Response.json(camera)
  }
  if (path.endsWith('/parking/cameras')) return Response.json(registered ? [camera] : [])
  if (path.endsWith('/parking/discover/live')) return liveScan(init)
  if (path.endsWith('/parking/discover')) {
    scans++
    if (scans === 1) return new Promise((_resolve, reject) => {
      init?.signal?.addEventListener('abort', () => { cancelled = true; reject(new DOMException('Aborted', 'AbortError')) }, { once: true })
    })
    const body = JSON.parse(String(init?.body))
    assert(body.options.label === 'B' && body.options.startNumber === 5 && body.options.durationSeconds === 5, 'naming and duration payload')
    assert(body.camera.spots[0].id === 'old', 'existing place supplied for refinement')
    return Response.json({ added: 1, updated: 1, needsReview: 1, samples: 5, sample,
      reviewBoxes: [{ x: .8, y: .2, width: .15, height: .3 }], spots: [
        { ...body.camera.spots[0], supportPoints: [{ id: 's1', x: .2, y: .4 }, { id: 's2', x: .3, y: .4 }, { id: 's3', x: .25, y: .6 }] },
        { id: 'new', name: 'B5', x: .65, y: .5, supportPoints: [{ id: 's4', x: .6, y: .4 }, { id: 's5', x: .7, y: .4 }, { id: 's6', x: .65, y: .6 }] },
      ] })
  }
  throw new Error('Unexpected request in isolated discovery fixture')
}
function Fixture() {
  const { setLanguage } = useLanguage()
  return <div className="app-shell"><header><button onClick={() => setLanguage('fa')}>فارسی</button><button onClick={() => setLanguage('en')}>English</button></header>
    <main style={{ padding: 20, flex: 1, overflow: 'auto', minHeight: 0 }}><ParkingPage /></main><ActionBarOutlet /></div>
}
createRoot(document.getElementById('root')!).render(<LanguageProvider><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
  <DeleteConfirmationProvider><ActionBarProvider><ParkingSessionProvider><Fixture /></ParkingSessionProvider></ActionBarProvider></DeleteConfirmationProvider>
</QueryClientProvider></LanguageProvider>)
function assert(value: unknown, message: string): asserts value { if (!value) throw new Error(message) }
const pause = () => new Promise(resolve => setTimeout(resolve, 25))
async function until(test: () => boolean) { for (let i = 0; i < 120; i++) { if (test()) return; await pause() } throw new Error('UI timeout') }
function button(text: string) { const result = Array.from(document.querySelectorAll('button')).find(b => (b.getAttribute('aria-label') ?? b.textContent) === text); assert(result, 'Missing button: ' + text); return result }
function input(label: string) { const result = Array.from(document.querySelectorAll('label')).find(l => l.textContent === label)?.querySelector('input'); assert(result, 'Missing input: ' + label); return result }
function fill(label: string, value: string) {
  const field = input(label)
  Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!.call(field, value)
  field.dispatchEvent(new Event('input', { bubbles: true }))
}
async function select(label: string, value: string) {
  const field = document.querySelector<HTMLSelectElement>('select[aria-label="' + label + '"]')
  assert(field, 'Missing selector: ' + label)
  field.value = value; field.dispatchEvent(new Event('change', { bubbles: true })); await pause()
}
async function run() {
  await until(() => !!document.querySelector('.parking-camera'))
  button('English').click(); await pause()
  for (const action of ['Create', 'Edit', 'Delete']) {
    assert(button(action).closest('.parking-list-head') && !button(action).closest('.app-action-bar'), 'camera command is above its grid: ' + action)
  }
  const cameraHeader = document.querySelector<HTMLElement>('.parking-list-head')!
  assert(cameraHeader.getBoundingClientRect().bottom <= document.querySelector('.parking-camera-list')!.getBoundingClientRect().top + 1, 'camera commands are outside and above the scrolling list')
  button('Edit').click(); await until(() => !!document.querySelector('.parking-editor-tabs'))
  assert(input('Camera name').value === 'Camera' && !document.querySelector('.parking-camera-actions'), 'relocated Edit opens the selected camera and protects its draft')
  button('Cancel').click(); await until(() => !!document.querySelector('.parking-camera-actions'))
  button('Define spots').click()
  await until(() => !!document.querySelector('.parking-image.editing img') && document.querySelectorAll('.parking-vehicle-box').length === 2)
  assert(document.querySelectorAll('.parking-vehicle-box').length === 2, 'editing shows the unmatched second vehicle')
  const discoveryDialog = () => document.querySelector<HTMLDialogElement>('dialog.parking-discovery-dialog[open]')
  const auto = button('Auto define')
  assert(auto.closest('.app-action-bar'), 'auto command belongs to shared footer')
  assert(auto.getBoundingClientRect().bottom <= innerHeight, 'footer actions remain in viewport')
  assert(!document.querySelector('.app-action-bar input'), 'discovery settings are absent from the bottom bar')
  auto.focus(); auto.click(); await until(() => !!discoveryDialog())
  assert(scans === 0 && !document.querySelector('progress'), 'opening options cannot start camera examination')
  assert(input('Label').value === 'A' && input('Start number').value === '1' && input('Duration (s)').value === '10', 'dialog starts with the saved defaults')
  assert(document.activeElement === input('Label'), 'dialog focuses its first input')
  fill('Label', 'Discard'); await pause()
  discoveryDialog()!.querySelector<HTMLButtonElement>('.button.soft')!.click(); await until(() => !discoveryDialog())
  assert(scans === 0 && document.activeElement === auto, 'cancel starts nothing and returns focus to the trigger')
  auto.click(); await until(() => !!discoveryDialog())
  assert(input('Label').value === 'A', 'cancel does not commit unconfirmed options')
  discoveryDialog()!.dispatchEvent(new Event('cancel', { cancelable: true })); await until(() => !discoveryDialog())
  assert(scans === 0, 'Escape cancellation cannot start a scan')
  auto.click(); await until(() => !!discoveryDialog())
  fill('Label', 'B'); await pause(); fill('Start number', '5'); await pause(); fill('Duration (s)', '4'); await pause()
  button('Confirm and start').click(); await pause()
  assert(scans === 0 && !!discoveryDialog()?.querySelector('[role="alert"]') && input('Duration (s)').getAttribute('aria-invalid') === 'true', 'invalid options keep the dialog open without starting')
  fill('Duration (s)', '5'); await pause()
  assert(button('Confirm and start').closest('.parking-discovery-footer') && !button('Confirm and start').closest('.parking-discovery-fields'), 'modal actions have a footer outside the scrollable fields')
  button('Confirm and start').click(); await until(() => scans === 1)
  assert(!discoveryDialog(), 'confirmation closes options before showing live progress')
  await until(() => !!document.querySelector('.parking-image canvas:not([hidden])'))
  assert(document.querySelector('progress')?.max === 5000, 'real progress bar is visible during the live scan')
  assert(button('Save').disabled, 'save is disabled during discovery')
  assert(document.querySelector('.parking-point')?.getAttribute('class')?.includes('edit') === false, 'map is locked during discovery')
  button('Stop').click(); await until(() => cancelled && !button('Save').disabled)
  assert(document.querySelectorAll('.parking-point').length === 1 && saves === 0, 'cancellation keeps original draft and never saves')
  button('Auto define').click(); await until(() => !!discoveryDialog())
  assert(input('Label').value === 'B' && input('Start number').value === '5', 'the next dialog keeps previously confirmed options')
  button('Confirm and start').click(); await until(() => document.querySelector('progress')?.value === 3000)
  assert(document.querySelectorAll('.parking-point').length === 2 && document.querySelectorAll('.parking-support-point').length === 6,
    'proposed primary and support points appear before the operation finishes')
  assert(saves === 0 && camera.spots.length === 1 && button('Save').disabled, 'incremental suggestions never replace or save the original draft')
  document.documentElement.dataset.stage = 'streaming'
  await until(() => !document.querySelector('progress') && document.querySelectorAll('.parking-point').length === 2)
  assert(saves === 0 && camera.spots.length === 1, 'discovery only changes draft')
  assert(document.querySelector('.parking-review-box'), 'ambiguous area is visibly marked')
  assert(document.querySelector('.parking-spots')?.textContent?.includes('B5'), 'generated name is shown')
  button('فارسی').click(); await pause()
  assert(document.querySelector('.app-action-bar')?.getAttribute('dir') === 'rtl', 'Persian footer direction')
  button('تعریف خودکار').click(); await until(() => !!discoveryDialog())
  assert(input('برچسب').value === 'B' && input('شمارهٔ شروع').value === '5', 'naming inputs survive language change')
  assert(discoveryDialog()!.dir === 'rtl' && button('تأیید و آغاز').closest('.parking-discovery-footer'), 'Persian modal title, inputs and confirmation are localized')
  assert(!document.querySelector('.app-action-bar input') && scans === 2, 'reopening localized settings starts nothing and does not restore footer fields')
  document.documentElement.dataset.stage = 'discovery-dialog'
  await new Promise(resolve => setTimeout(resolve, 450))
  discoveryDialog()!.querySelector<HTMLButtonElement>('.button.soft')!.click(); await until(() => !discoveryDialog())
  button('English').click(); await pause()
  button('Save').click(); await until(() => saves === 1 && !Array.from(document.querySelectorAll('button')).some(b => b.textContent === 'Save'))
  assert(camera.spots.length === 2 && camera.spots[0].id === 'old' && camera.spots[0].name === 'Custom' && camera.spots[1].name === 'B5', 'explicit save persists refined and new places')
  button('Define spots').click(); await until(() => !!document.querySelector('.parking-image img'))
  document.querySelector<HTMLButtonElement>('.parking-point[aria-label="B5"]')!.click(); await pause()
  assert(document.querySelectorAll('.parking-support-point').length === 3, 'generated support points can be reviewed and edited')
  assert(!Array.from(document.querySelectorAll('button')).some(b => b.textContent === 'Auto define'), 'spot selection publishes only selected-record actions')
  const popup = () => document.querySelector<HTMLElement>('.parking-name-editor')!
  const supportAction = (label: string) => popup().querySelector<HTMLButtonElement>('button[aria-label="' + label + '"]')!
  const addSupport = supportAction('Add support point'), deleteSupport = supportAction('Delete support point')
  assert(addSupport && deleteSupport && !addSupport.textContent?.trim() && !!addSupport.querySelector('svg'), 'support commands are icons beside the name')
  assert(addSupport.title === 'Add support point' && deleteSupport.title === 'Delete support point', 'support icons have localized tooltips')
  assert(!addSupport.closest('.app-action-bar') && !document.querySelector('.app-action-bar button[aria-label="Delete support point"]'), 'support commands no longer appear in the bottom bar')
  assert(deleteSupport.disabled && popup().querySelector('input')?.value === 'B5', 'deletion waits for a selected support point')
  addSupport.click(); await pause()
  assert(popup() && supportAction('Finish adding points').getAttribute('aria-pressed') === 'true', 'name and actions stay visible during placement')
  document.querySelector<HTMLButtonElement>('.parking-image-hit')!.click(); await pause()
  assert(document.querySelectorAll('.parking-support-point').length === 4 && !supportAction('Delete support point').disabled, 'placing a support point enables the nearby delete icon')
  supportAction('Delete support point').click(); await until(() => !!document.querySelector('dialog[open]'))
  assert(document.querySelectorAll('.parking-support-point').length === 4, 'opening delete confirmation does not change points')
  document.querySelector<HTMLButtonElement>('dialog[open] .button.ghost')!.click(); await pause()
  assert(document.querySelectorAll('.parking-support-point').length === 4, 'cancelled deletion preserves points')
  supportAction('Delete support point').click(); await until(() => !!document.querySelector('dialog[open]'))
  document.querySelector<HTMLButtonElement>('dialog[open] .button.danger')!.click(); await pause()
  assert(document.querySelectorAll('.parking-support-point').length === 3 && popup().querySelector('input')?.value === 'B5', 'confirmed deletion removes only the selected support and keeps the editor open')
  supportAction('Finish adding points').dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true })); await pause()
  assert(supportAction('Add support point') && document.querySelectorAll('.parking-support-point').length === 3, 'Escape ends placement without discarding edited points')
  for (const point of document.querySelectorAll<HTMLElement>('.parking-support-point')) {
    const bounds = point.getBoundingClientRect()
    assert(document.elementFromPoint(bounds.x + bounds.width / 2, bounds.y + bounds.height / 2) === point, 'name/actions popup does not obstruct the support point')
  }
  button('فارسی').click(); await pause()
  assert(supportAction('افزودن نقطهٔ فرعی').title === 'افزودن نقطهٔ فرعی' && supportAction('حذف نقطهٔ فرعی').title === 'حذف نقطهٔ فرعی', 'Persian action labels and tooltips')
  document.documentElement.dataset.stage = 'support-actions'
  await new Promise(resolve => setTimeout(resolve, 450))
  button('English').click(); await pause()
  button('Done editing spot').click(); await pause()
  button('Cancel').click(); await pause()
  button('Delete').click()
  await until(() => !!document.querySelector('dialog[open]'))
  assert(deletions === 0, 'deletion waits for confirmation')
  document.querySelector<HTMLButtonElement>('dialog[open] .button.danger')!.click()
  await until(() => deletions === 1 && !document.querySelector('.parking-camera'))
  assert(button('Create').closest('.parking-list-head') && !Array.from(document.querySelectorAll('.parking-camera-actions button')).some(b => ['Edit', 'Delete'].includes(b.getAttribute('aria-label') ?? b.textContent ?? '')),
    'an empty camera list keeps Create in its header and has no commands for an absent selection')
  button('Create').click(); await pause()
  await select('Source type', 'shared')
  await select('Existing camera', 'fixture')
  fill('Camera name', 'Recreated camera'); await pause()
  button('Processing').click(); await pause()
  await select('Vehicle detection model', 'fixture')
  button('Save').click()
  await until(() => creations === 1 && document.querySelectorAll('.parking-vehicle-box').length === 2)
  assert(camera.spots.length === 0 && camera.model === 'fixture', 'recreated camera has detection enabled and no place definitions')
  button('Define spots').click()
  await until(() => !!document.querySelector('.parking-image.editing img') && document.querySelectorAll('.parking-vehicle-box').length === 2)
  assert(document.querySelectorAll('.parking-vehicle-box').length === 2, 'both detections remain visible in the empty-place editor')
  document.querySelector<HTMLButtonElement>('.parking-image-hit')!.click(); await pause()
  const name = document.querySelector<HTMLInputElement>('input[aria-label="Spot name"]')!
  Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!.call(name, 'A1')
  name.dispatchEvent(new Event('input', { bubbles: true })); await pause()
  button('Done editing spot').click(); await pause()
  assert(document.querySelectorAll('.parking-vehicle-box').length === 2, 'placing a first point cannot hide unmatched detections while editing')
  button('Save').click(); await until(() => saves === 2 && !!document.querySelector('.parking-camera-actions'))
  assert(camera.spots.length === 1 && !camera.spots[0].supportPoints?.length, 'one primary point saves without any support points')
  button('Edit').click(); await pause()
  button('Processing').click(); await until(() => !!document.querySelector('.parking-image.editing img'))
  document.querySelector<HTMLButtonElement>('.parking-point[aria-label="A1"]')!.click(); await pause()
  supportAction('Add support point').click(); await pause()
  const image = document.querySelector('.parking-image.editing')!.getBoundingClientRect()
  document.querySelector<HTMLButtonElement>('.parking-image-hit')!.dispatchEvent(new MouseEvent('click', {
    bubbles: true, detail: 1, clientX: image.x + image.width * .7, clientY: image.y + image.height * .6,
  })); await pause()
  assert(document.querySelectorAll('.parking-support-point').length === 1, 'the first support point is visible before saving')
  button('Save').click(); await until(() => saves === 3 && !!document.querySelector('.parking-camera-actions'))
  assert(camera.spots[0].supportPoints?.length === 1 && !document.querySelector('[role="alert"]'), 'editing a camera saves one support point without a validation error')
  button('Edit').click(); await pause()
  button('Processing').click(); await until(() => !!document.querySelector('.parking-image.editing img'))
  document.querySelector<HTMLButtonElement>('.parking-point[aria-label="A1"]')!.click(); await pause()
  assert(document.querySelectorAll('.parking-support-point').length === 1, 'reopening the camera restores the single saved support point')
  document.querySelector<HTMLButtonElement>('.parking-support-point')!.click(); await pause()
  supportAction('Delete support point').click(); await until(() => !!document.querySelector('dialog[open]'))
  document.querySelector<HTMLButtonElement>('dialog[open] .button.danger')!.click(); await pause()
  button('Save').click(); await until(() => saves === 4 && !!document.querySelector('.parking-camera-actions'))
  assert(camera.spots[0].supportPoints?.length === 0, 'removing the final support point saves an explicit empty list')
  button('فارسی').click(); await pause()
  for (const action of ['ایجاد', 'ویرایش', 'حذف']) assert(button(action).closest('.parking-list-head'), 'localized camera header action: ' + action)
  document.documentElement.dataset.stage = 'camera-actions'
  await new Promise(resolve => setTimeout(resolve, 450))
  document.getElementById('result')!.textContent = 'PASS: single primary/support point save and reopen, confirmed removal, camera actions, discovery dialog, support icons and live progress'
}
run().catch(error => { document.getElementById('result')!.textContent = 'FAIL: ' + error.message })
