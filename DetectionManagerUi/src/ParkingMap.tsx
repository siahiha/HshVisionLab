import { useId, useLayoutEffect, useRef, type PointerEvent, type ReactNode, type RefObject } from 'react'
import { Check, ImageOff, Trash2 } from 'lucide-react'
import { parkingBoxesCoveringSpots, type ParkingCamera, type ParkingSample, type ParkingSpot, type ParkingSpotState, type SpotState } from './parking'
import { useParkingLiveImage, type LiveImageRef } from './useParkingLiveImage'

export type ParkingText = (fa: string, en: string) => string
export function stateText(state: SpotState, t: ParkingText, person: boolean) {
  if (person && state === 'occupied') return t('حاضر', 'Present')
  if (person && state === 'empty') return t('غایب', 'Absent')
  if (state === 'occupied') return t('پُر', 'Occupied')
  if (state === 'empty') return t('خالی', 'Empty')
  return t('نامشخص', 'Unknown')
}
export function spotStatusText(spot: ParkingSpotState | undefined, t: ParkingText, person: boolean) {
  const label = stateText(spot?.state ?? 'unknown', t, person)
  return spot?.savedAtUtc ? label + ' · ' + t('آخرین وضعیت ثبت‌شده', 'Last recorded') : label
}

type Props = {
  t: ParkingText; sample?: ParkingSample | null; boxes: ParkingSample['boxes']; spots: ParkingSpot[]; states: Map<string, ParkingSpotState>;
  liveCamera?: ParkingCamera; liveImage: LiveImageRef; person: boolean;
  editable: boolean; placing: boolean; selected?: ParkingSpot; spotForm: ReactNode; onSelect: (id: string) => boolean;
  onAdd: (x: number, y: number) => void; onMove: (id: string, x: number, y: number) => void;
}
const clamp = (v: number) => Math.min(1, Math.max(0, v))

export function SpotNameEditor({ t, dir, inputRef, name, error, busy, onChange, onDone, onCancel, onDelete }: {
  t: ParkingText; dir: 'rtl' | 'ltr'; inputRef: RefObject<HTMLInputElement>; name: string; error?: string; busy: boolean;
  onChange: (value: string) => void; onDone: () => boolean; onCancel: () => void; onDelete: () => void;
}) {
  const errorId = useId()
  useLayoutEffect(() => {
    inputRef.current?.focus({ preventScroll: true })
    inputRef.current?.select()
  }, [inputRef])
  const focusMap = () => inputRef.current?.closest('.parking-image')?.querySelector<HTMLButtonElement>('.parking-image-hit, .parking-point.selected')?.focus({ preventScroll: true })
  const done = () => { if (onDone()) focusMap() }
  return <div className="parking-name-editor" dir={dir} role="group" aria-label={t('ویرایش جایگاه', 'Edit spot')}
    onKeyDown={e => {
      if (e.key === 'Escape' && !e.nativeEvent.isComposing && !busy) {
        e.preventDefault(); e.stopPropagation(); onCancel(); focusMap()
      }
    }}>
    <div className="parking-name-row">
      <input ref={inputRef} dir="auto" aria-label={t('نام جایگاه', 'Spot name')} placeholder={t('نام جایگاه', 'Spot name')}
        autoComplete="off" disabled={busy} value={name} aria-invalid={!!error} aria-describedby={error ? errorId : undefined}
        onChange={e => onChange(e.target.value)} onKeyDown={e => {
          if (!e.nativeEvent.isComposing && e.key === 'Enter') { e.preventDefault(); done() }
        }} />
      {error && <span role="alert" id={errorId} className="parking-name-error">{error}</span>}
    </div>
    <footer className="parking-name-actions">
      <button type="button" className="button" disabled={busy} aria-label={t('تأیید نام', 'Confirm name')} onClick={done}><Check size={14} />{t('تأیید', 'Done')}</button>
      <button type="button" className="button danger" disabled={busy} aria-label={t('حذف جایگاه', 'Delete spot')} onClick={onDelete}><Trash2 size={14} />{t('حذف', 'Delete')}</button>
    </footer>
  </div>
}

function PointEditorAnchor({ spot, children }: { spot: ParkingSpot; children: ReactNode }) {
  const anchor = useRef<HTMLDivElement>(null)
  useLayoutEffect(() => {
    const panel = anchor.current
    const image = panel?.parentElement
    if (!panel || !image) return
    const place = () => {
      const gap = 12, margin = 4
      const x = spot.x * image.clientWidth, y = spot.y * image.clientHeight
      const above = y - panel.offsetHeight - gap
      const top = above >= margin ? above : y + gap
      panel.style.left = Math.max(margin, Math.min(x - 20, image.clientWidth - panel.offsetWidth - margin)) + 'px'
      panel.style.top = Math.max(margin, Math.min(top, image.clientHeight - panel.offsetHeight - margin)) + 'px'
    }
    place()
    const observer = new ResizeObserver(place)
    observer.observe(image)
    observer.observe(panel)
    return () => observer.disconnect()
  }, [spot.x, spot.y])
  return <div ref={anchor} className="parking-point-editor">{children}</div>
}

export function ParkingMap({ t, sample, boxes, spots, states, liveCamera, liveImage, person, editable, placing, selected, spotForm, onSelect, onAdd, onMove }: Props) {
  const live = useParkingLiveImage(liveCamera, liveImage)
  const hasImage = live.hasFrame || !!sample?.jpeg
  const map = useRef<HTMLDivElement>(null)
  const drag = useRef<{ id: string; pointer: number; dx: number; dy: number } | null>(null)
  const coordinates = (clientX: number, clientY: number) => {
    const r = map.current!.getBoundingClientRect()
    return { x: (clientX - r.left) / r.width, y: (clientY - r.top) / r.height }
  }
  const begin = (e: PointerEvent<HTMLButtonElement>, spot: ParkingSpot) => {
    if (!editable || e.button !== 0 || !e.isPrimary) return
    if (!onSelect(spot.id)) return
    const p = coordinates(e.clientX, e.clientY)
    drag.current = { id: spot.id, pointer: e.pointerId, dx: spot.x - p.x, dy: spot.y - p.y }
    e.currentTarget.setPointerCapture(e.pointerId)
  }
  const imageLabel = t('تصویر دوربین', 'Camera image')
  const connecting = liveCamera && live.status === 'connecting'
  return <div className="parking-image-frame" ref={live.viewport}>
    {!hasImage && <div className="parking-empty parking-empty-image"><ImageOff aria-hidden="true" size={28} />
      {connecting ? t('در حال اتصال به دوربین', 'Connecting to camera') : t('تصویر در دسترس نیست', 'No image available')}{spotForm}</div>}
    <div className={'parking-image' + (editable ? ' editing' : '')} ref={map} dir="ltr" hidden={!hasImage}>
      {liveCamera && <canvas ref={live.canvas} role="img" aria-label={imageLabel} hidden={!live.hasFrame} />}
      {!live.hasFrame && sample?.jpeg && <img alt={imageLabel} draggable={false} src={'data:image/jpeg;base64,' + sample.jpeg} />}
      {liveCamera && live.status !== 'live' && hasImage && <span className="parking-live-status" role="status">
        {connecting ? t('در حال اتصال به دوربین', 'Connecting to camera') : t('تصویر زنده قطع است', 'Live view disconnected')}</span>}
      {placing && <button type="button" className="parking-image-hit" aria-label={t('تعریف جایگاه روی تصویر', 'Place a spot on the image')}
        onClick={e => {
          const point = e.detail === 0 ? { x: .5, y: .5 } : coordinates(e.clientX, e.clientY)
          onAdd(clamp(point.x), clamp(point.y))
        }} />}
      {hasImage && (!live.hasFrame || live.status === 'live') && parkingBoxesCoveringSpots(boxes, spots).map((box, i) => <span key={i} className="parking-vehicle-box" aria-hidden="true" style={{
        left: box.x * 100 + '%', top: box.y * 100 + '%', width: box.width * 100 + '%', height: box.height * 100 + '%',
      }} />)}
      {spots.map(spot => {
        const status = states.get(spot.id)
        const label = spot.name || t('جایگاه جدید', 'New spot')
        return <button key={spot.id} type="button" aria-label={editable ? label : label + ' · ' + spotStatusText(status, t, person)}
          aria-pressed={editable ? selected?.id === spot.id : undefined}
          className={'parking-point' + (editable ? ' edit' : '') + (editable && selected?.id === spot.id ? ' selected' : '')}
          data-occupancy={editable ? undefined : status?.state ?? 'unknown'}
          style={{ left: spot.x * 100 + '%', top: spot.y * 100 + '%' }}
          onClick={() => {
            if (onSelect(spot.id) && selected?.id === spot.id)
              map.current?.querySelector<HTMLInputElement>('.parking-name-row input')?.focus({ preventScroll: true })
          }} onPointerDown={e => begin(e, spot)}
          onLostPointerCapture={() => { drag.current = null }}
          onPointerMove={e => {
            const current = drag.current
            if (!editable || current?.id !== spot.id || current.pointer !== e.pointerId) return
            const p = coordinates(e.clientX, e.clientY)
            onMove(spot.id, clamp(p.x + current.dx), clamp(p.y + current.dy))
          }}
          onKeyDown={e => {
            if (!editable) return
            const offsets: Record<string, [number, number]> = { ArrowRight: [.005, 0], ArrowLeft: [-.005, 0], ArrowUp: [0, -.005], ArrowDown: [0, .005] }
            const offset = offsets[e.key]
            if (offset) {
              e.preventDefault()
              if (onSelect(spot.id)) onMove(spot.id, clamp(spot.x + offset[0]), clamp(spot.y + offset[1]))
            }
          }}><span className={'parking-point-name' + (spot.x > .8 ? ' inward' : '') + (spot.y < .12 ? ' below' : '')} dir="auto">{label}</span></button>
      })}
      {hasImage && selected && <PointEditorAnchor spot={selected}>{spotForm}</PointEditorAnchor>}
    </div>
  </div>
}
