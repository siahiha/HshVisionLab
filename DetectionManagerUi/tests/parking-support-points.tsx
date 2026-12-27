// Isolated browser fixture: no requests reach a real service or camera.
// Run Vite, then open /tests/parking-support-points.html.
import { createRoot } from 'react-dom/client'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { ActionBarOutlet, ActionBarProvider } from '../src/ActionBar'
import { DeleteConfirmationProvider } from '../src/DeleteConfirmation'
import { LanguageProvider, useLanguage } from '../src/i18n'
import { ParkingPage, ParkingSessionProvider } from '../src/ParkingPage'
import { newParkingCamera, type ParkingCamera } from '../src/parking'
import '../src/styles.css'

const storage = 'parking-support-point-fixture'
let camera: ParkingCamera = JSON.parse(localStorage.getItem(storage) ?? 'null') ?? {
  ...newParkingCamera(), id: 'fixture', name: 'دوربین آزمایشی', revision: 1, sourceKind: 'shared', sharedCameraId: 'fixture',
  enabled: false, model: 'fixture-model', spots: [
    { id: 'a', name: 'A', x: .3, y: .55, supportPoints: [{ id: 'a1', x: .2, y: .45 }, { id: 'a2', x: .4, y: .65 }] },
    { id: 'b', name: 'B', x: .7, y: .55, supportPoints: [{ id: 'b1', x: .6, y: .45 }, { id: 'b2', x: .8, y: .65 }] },
  ],
}
const canvas = document.createElement('canvas')
canvas.width = 960; canvas.height = 540
const ctx = canvas.getContext('2d')!
ctx.fillStyle = '#303d49'; ctx.fillRect(0, 0, canvas.width, canvas.height)
ctx.strokeStyle = '#e2e8ef'; ctx.lineWidth = 3
for (const x of [70, 480, 890]) { ctx.beginPath(); ctx.moveTo(x, 90); ctx.lineTo(x, 470); ctx.stroke() }
ctx.font = '32px sans-serif'; ctx.fillStyle = '#e2e8ef'; ctx.fillText('A', 270, 460); ctx.fillText('B', 670, 460)
const jpeg = canvas.toDataURL('image/jpeg').split(',')[1]
window.fetch = async (input, init) => {
  const url = new URL(input instanceof Request ? input.url : String(input), location.href)
  const path = url.pathname
  if (path.endsWith('/parking/options')) return Response.json({ sharedCameras: [{ id: 'fixture', name: 'دوربین آزمایشی' }], models: ['fixture-model'], modelInputSizes: { 'fixture-model': [640] } })
  if (path.endsWith('/parking/preview') || path.endsWith('/checkpoints')) return Response.json({
    status: 'ok', capturedAtUtc: new Date().toISOString(), lastSuccessUtc: null, jpeg, boxes: [], spots: [],
  })
  if (path.endsWith('/parking/cameras/fixture') && init?.method === 'PUT') {
    camera = { ...JSON.parse(String(init.body)), revision: camera.revision + 1 }
    localStorage.setItem(storage, JSON.stringify(camera))
    return Response.json(camera)
  }
  if (path.endsWith('/parking/cameras')) return Response.json([camera])
  throw new Error('Unexpected request in the isolated parking fixture')
}

function Fixture() {
  const { setLanguage } = useLanguage()
  return <>
    <header style={{ padding: 12, display: 'flex', gap: 12 }}>
      <button onClick={() => setLanguage('fa')}>فارسی</button><button onClick={() => setLanguage('en')}>English</button>
      <button onClick={() => { localStorage.removeItem(storage); location.reload() }}>Reset fixture</button>
    </header>
    <main style={{ padding: '12px 20px 150px' }}><ParkingPage /></main><ActionBarOutlet />
  </>
}
createRoot(document.getElementById('root')!).render(<LanguageProvider><QueryClientProvider client={new QueryClient()}>
  <DeleteConfirmationProvider><ActionBarProvider><ParkingSessionProvider><Fixture /></ParkingSessionProvider></ActionBarProvider></DeleteConfirmationProvider>
</QueryClientProvider></LanguageProvider>)
