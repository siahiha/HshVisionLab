import { Fragment, useId, useLayoutEffect, useRef, type PointerEvent, type ReactNode, type RefObject } from 'react'
import { Check, ImageOff, Plus, Trash2 } from 'lucide-react'
import { maximumSupportPoints, parkingVisibleBoxes, type ParkingCamera, type ParkingSample, type ParkingSpot, type ParkingSpotState, type ParkingSupportPoint, type SpotState } from './parking'
import { useParkingLiveImage, type LiveImageRef } from './useParkingLiveImage'
import { useParkingDiscoveryImage, type ParkingFrameSink } from './useParkingDiscoveryImage'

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
  discoveryFrames?: ParkingFrameSink; previewing?: boolean;
  defining?: boolean;
  reviewBoxes?: ParkingSample['boxes'];
  t: ParkingText; sample?: ParkingSample | null; boxes: ParkingSample['boxes']; spots: ParkingSpot[]; states: Map<string, ParkingSpotState>;
  liveCamera?: ParkingCamera; liveImage: LiveImageRef; person: boolean;
  editable: boolean; placing: boolean; selected?: ParkingSpot; spotForm: ReactNode; onSelect: (id: string) => boolean;
  onSelectView: (id: string) => void;
  onAdd: (x: number, y: number) => void; onMove: (id: string, x: number, y: number) => void;
  supportPlacing: boolean; selectedSupportPointId?: string; onSelectSupportPoint: (id: string) => void;
  onAddSupportPoint: (x: number, y: number) => void; onMoveSupportPoint: (id: string, x: number, y: number) => void;
  onStopPlacing: () => void;
}
const clamp = (v: number) => Math.min(1, Math.max(0, v))

export function SpotNameEditor({ t, dir, inputRef, name, supportCount, supportPlacing, canAddSupport, canDeleteSupport,
  onToggleSupport, onDeleteSupport, onStopSupport, error, busy, onChange, onDone, onCancel }: {
  t: ParkingText; dir: 'rtl' | 'ltr'; inputRef: RefObject<HTMLInputElement>; name: string; error?: string; busy: boolean;
  supportCount: number; onChange: (value: string) => void; onDone: () => boolean; onCancel: () => void;
  supportPlacing: boolean; canAddSupport: boolean; canDeleteSupport: boolean;
  onToggleSupport: () => void; onDeleteSupport: () => void; onStopSupport: () => void;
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
        e.preventDefault(); e.stopPropagation()
        if (supportPlacing) onStopSupport()
        else onCancel()
        focusMap()
      }
    }}>
    <div className="parking-name-row">
      <input ref={inputRef} dir="auto" aria-label={t('نام جایگاه', 'Spot name')} placeholder={t('نام جایگاه', 'Spot name')}
        autoComplete="off" disabled={busy} value={name} aria-invalid={!!error} aria-describedby={error ? errorId : undefined}
        onChange={e => onChange(e.target.value)} onKeyDown={e => {
          if (!e.nativeEvent.isComposing && e.key === 'Enter') { e.preventDefault(); done() }
        }} />
      <div className="parking-support-actions" role="group" aria-label={t('نقاط فرعی', 'Support points')}>
        <button type="button" className="parking-support-action" disabled={!canAddSupport} aria-pressed={supportPlacing}
          aria-label={supportPlacing ? t('پایان افزودن نقاط', 'Finish adding points') : t('افزودن نقطهٔ فرعی', 'Add support point')}
          title={supportPlacing ? t('پایان افزودن نقاط', 'Finish adding points') : t('افزودن نقطهٔ فرعی', 'Add support point')}
          onClick={onToggleSupport}>{supportPlacing ? <Check size={14} aria-hidden="true" /> : <Plus size={14} aria-hidden="true" />}</button>
        <button type="button" className="parking-support-action danger" disabled={!canDeleteSupport}
          aria-label={t('حذف نقطهٔ فرعی', 'Delete support point')} title={t('حذف نقطهٔ فرعی', 'Delete support point')}
          onClick={onDeleteSupport}><Trash2 size={14} aria-hidden="true" /></button>
      </div>
    </div>
    {error && <span role="alert" id={errorId} className="parking-name-error">{error}</span>}
    <span className="parking-support-count">{t('نقاط فرعی', 'Support points')} · {supportCount}/{maximumSupportPoints}</span>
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
      const width = panel.offsetWidth, height = panel.offsetHeight
      const points = [spot, ...(spot.supportPoints ?? [])].map(point => ({ x: point.x * image.clientWidth, y: point.y * image.clientHeight }))
      const candidates = [[x - 20, y - height - gap], [x - 20, y + gap], [x - width - gap, y - height / 2], [x + gap, y - height / 2]]
        .map(([left, top], index) => {
          left = Math.max(margin, Math.min(left, image.clientWidth - width - margin))
          top = Math.max(margin, Math.min(top, image.clientHeight - height - margin))
          const collisions = points.filter(p => p.x >= left - 12 && p.x <= left + width + 12 && p.y >= top - 12 && p.y <= top + height + 12).length
          return { left, top, score: collisions * 10 + index }
        }).sort((a, b) => a.score - b.score)
      panel.style.left = candidates[0].left + 'px'
      panel.style.top = candidates[0].top + 'px'
    }
    place()
    const observer = new ResizeObserver(place)
    observer.observe(image)
    observer.observe(panel)
    return () => observer.disconnect()
  }, [spot.x, spot.y, spot.supportPoints])
  return <div ref={anchor} className="parking-point-editor">{children}</div>
}

export function ParkingMap({ t, sample, boxes, reviewBoxes, spots, states, liveCamera, liveImage, person, editable, defining, discoveryFrames, previewing, placing, selected, spotForm,
  onSelect, onSelectView, onAdd, onMove, supportPlacing, selectedSupportPointId, onSelectSupportPoint, onAddSupportPoint, onMoveSupportPoint, onStopPlacing }: Props) {
  const live = useParkingLiveImage(liveCamera, liveImage)
  const discovery = useParkingDiscoveryImage(discoveryFrames)
  const hasVideo = discoveryFrames ? discovery.hasFrame : live.hasFrame
  const hasImage = hasVideo || !!sample?.jpeg
  const supportSpots = selected ? [selected] : previewing ? spots : []
  const map = useRef<HTMLDivElement>(null)
  const drag = useRef<{ id: string; support: boolean; pointer: number; dx: number; dy: number } | null>(null)
  const offsets: Record<string, [number, number]> = { ArrowRight: [.005, 0], ArrowLeft: [-.005, 0], ArrowUp: [0, -.005], ArrowDown: [0, .005] }
  const coordinates = (clientX: number, clientY: number) => {
    const r = map.current!.getBoundingClientRect()
    return { x: (clientX - r.left) / r.width, y: (clientY - r.top) / r.height }
  }
  const begin = (e: PointerEvent<HTMLButtonElement>, spot: ParkingSpot | ParkingSupportPoint, support = false) => {
    if (!editable || e.button !== 0 || !e.isPrimary) return
    if (support) onSelectSupportPoint(spot.id)
    else if (!onSelect(spot.id)) return
    const p = coordinates(e.clientX, e.clientY)
    drag.current = { id: spot.id, support, pointer: e.pointerId, dx: spot.x - p.x, dy: spot.y - p.y }
    e.currentTarget.setPointerCapture(e.pointerId)
  }
  const imageLabel = t('تصویر دوربین', 'Camera image')
  const connecting = liveCamera && live.status === 'connecting'
  return <div className="parking-image-frame" ref={live.viewport}>
    {!hasImage && <div className="parking-empty parking-empty-image"><ImageOff aria-hidden="true" size={28} />
      {connecting ? t('در حال اتصال به دوربین', 'Connecting to camera') : t('تصویر در دسترس نیست', 'No image available')}{spotForm}</div>}
    <div className={'parking-image' + (editable ? ' editing' : '')} ref={map} dir="ltr" hidden={!hasImage}
      onKeyDown={e => { if (e.key === 'Escape' && (placing || supportPlacing)) { e.preventDefault(); onStopPlacing() } }}>
      {discoveryFrames ? <canvas ref={discovery.canvas} role="img" aria-label={imageLabel} hidden={!discovery.hasFrame} />
        : liveCamera && <canvas ref={live.canvas} role="img" aria-label={imageLabel} hidden={!live.hasFrame} />}
      {!hasVideo && sample?.jpeg && <img alt={imageLabel} draggable={false} src={'data:image/jpeg;base64,' + sample.jpeg} />}
      {liveCamera && live.status !== 'live' && hasImage && <span className="parking-live-status" role="status">
        {connecting ? t('در حال اتصال به دوربین', 'Connecting to camera') : t('تصویر زنده قطع است', 'Live view disconnected')}</span>}
      {editable && (placing || supportPlacing) && <button type="button" className="parking-image-hit"
        aria-label={supportPlacing ? t('افزودن نقطهٔ فرعی روی تصویر', 'Place a support point on the image') : t('تعریف جایگاه روی تصویر', 'Place a spot on the image')}
        onClick={e => {
          const point = e.detail === 0 ? { x: .5, y: .5 } : coordinates(e.clientX, e.clientY)
          if (supportPlacing) onAddSupportPoint(clamp(point.x), clamp(point.y))
          else onAdd(clamp(point.x), clamp(point.y))
        }} />}
      {hasImage && (discoveryFrames || !live.hasFrame || live.status === 'live') && parkingVisibleBoxes(boxes, spots, defining).map((box, i) => <span key={i} className="parking-vehicle-box" aria-hidden="true" style={{
        left: box.x * 100 + '%', top: box.y * 100 + '%', width: box.width * 100 + '%', height: box.height * 100 + '%',
      }} />)}
      {reviewBoxes?.map((box, i) => <span key={'review-' + i} className="parking-review-box" role="img" aria-label={t('نیازمند بازبینی', 'Needs review')} style={{
        left: box.x * 100 + '%', top: box.y * 100 + '%', width: box.width * 100 + '%', height: box.height * 100 + '%',
      }} />)}
      {supportSpots.map(supportSpot => <Fragment key={supportSpot.id}>
        <svg className="parking-support-lines" viewBox="0 0 1 1" preserveAspectRatio="none" aria-hidden="true">
          {supportSpot.supportPoints?.map(point => <line key={point.id} x1={supportSpot.x} y1={supportSpot.y} x2={point.x} y2={point.y} vectorEffect="non-scaling-stroke" />)}
        </svg>
        {supportSpot.supportPoints?.map((point, index) => editable ? <button key={point.id} type="button"
          className={'parking-support-point' + (selectedSupportPointId === point.id ? ' selected' : '')}
          aria-label={t('نقطهٔ فرعی', 'Support point') + ' ' + (index + 1)} aria-pressed={selectedSupportPointId === point.id}
          style={{ left: point.x * 100 + '%', top: point.y * 100 + '%' }}
          onClick={() => onSelectSupportPoint(point.id)} onPointerDown={e => begin(e, point, true)}
          onLostPointerCapture={() => { drag.current = null }} onPointerMove={e => {
            const current = drag.current
            if (!editable || !current?.support || current.id !== point.id || current.pointer !== e.pointerId) return
            const p = coordinates(e.clientX, e.clientY)
            onMoveSupportPoint(point.id, clamp(p.x + current.dx), clamp(p.y + current.dy))
          }} onKeyDown={e => {
            const offset = offsets[e.key]
            if (offset) {
              e.preventDefault(); onSelectSupportPoint(point.id)
              onMoveSupportPoint(point.id, clamp(point.x + offset[0]), clamp(point.y + offset[1]))
            }
          }} /> : <span key={point.id} className="parking-support-point readonly" aria-hidden="true"
            style={{ left: point.x * 100 + '%', top: point.y * 100 + '%' }} />)}
      </Fragment>)}
      {spots.map(spot => {
        const status = states.get(spot.id)
        const label = spot.name || t('جایگاه جدید', 'New spot')
        return <button key={spot.id} type="button" aria-label={editable ? label : label + ' · ' + spotStatusText(status, t, person)}
          aria-pressed={selected?.id === spot.id}
          className={'parking-point' + (editable ? ' edit' : '') + (selected?.id === spot.id ? ' selected' : '')}
          data-occupancy={editable ? undefined : status?.state ?? 'unknown'}
          style={{ left: spot.x * 100 + '%', top: spot.y * 100 + '%' }}
          onClick={() => {
            if (!editable) { onSelectView(spot.id); return }
            if (onSelect(spot.id) && selected?.id === spot.id)
              map.current?.querySelector<HTMLInputElement>('.parking-name-row input')?.focus({ preventScroll: true })
          }} onDoubleClick={() => { if (!editable) onSelect(spot.id) }} onPointerDown={e => begin(e, spot)}
          onLostPointerCapture={() => { drag.current = null }}
          onPointerMove={e => {
            const current = drag.current
            if (!editable || current?.support || current?.id !== spot.id || current.pointer !== e.pointerId) return
            const p = coordinates(e.clientX, e.clientY)
            onMove(spot.id, clamp(p.x + current.dx), clamp(p.y + current.dy))
          }}
          onKeyDown={e => {
            if (!editable) return
            const offset = offsets[e.key]
            if (offset) {
              e.preventDefault()
              if (onSelect(spot.id)) onMove(spot.id, clamp(spot.x + offset[0]), clamp(spot.y + offset[1]))
            }
          }}><span className={'parking-point-name' + (spot.x > .8 ? ' inward' : '') + (spot.y < .12 ? ' below' : '')} dir="auto">{label}</span></button>
      })}
      {hasImage && selected && spotForm && <PointEditorAnchor spot={selected}>{spotForm}</PointEditorAnchor>}
    </div>
  </div>
}
