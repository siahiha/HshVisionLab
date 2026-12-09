import { useEffect, useRef, useState, type MutableRefObject } from 'react'
import { parkingApi, type ParkingCamera } from './parking'
import { readParkingFrames, type ParkingFrame } from './parkingLiveFrames'

export type LiveImageHandle = {
  id: string; revision: number; freeze: () => { jpeg: string; capturedAtUtc: string }
}
export type LiveImageRef = MutableRefObject<LiveImageHandle | null>

export function useParkingLiveImage(camera: ParkingCamera | undefined, imageRef: LiveImageRef) {
  const viewport = useRef<HTMLDivElement>(null)
  const canvas = useRef<HTMLCanvasElement>(null)
  const [hasFrame, setHasFrame] = useState(false)
  const [status, setStatus] = useState<'connecting' | 'live' | 'offline'>('connecting')
  const id = camera?.id, revision = camera?.revision
  useEffect(() => {
    const surface = canvas.current, area = viewport.current
    const draw = surface?.getContext('2d', { alpha: false })
    if (!surface || !area || !draw || !id || revision === undefined) return
    let active = true, inView = false, retryDelay = 1000
    let connection: AbortController | null = null
    let retry: ReturnType<typeof setTimeout> | undefined
    let capturedAtUtc = ''
    const handle = { id, revision, freeze: () => ({
      capturedAtUtc, jpeg: surface.toDataURL('image/jpeg', 0.9).split(',')[1],
    }) }
    const visible = () => active && inView && !document.hidden
    async function connect() {
      if (!visible() || connection) return
      const current = new AbortController()
      connection = current
      let timeout: ReturnType<typeof setTimeout> | undefined
      const watch = () => {
        clearTimeout(timeout)
        timeout = setTimeout(() => current.abort(), 12000)
      }
      let pending: ParkingFrame | undefined
      let decoding = false, first = true
      const paint = async () => {
        decoding = true
        try {
          while (pending && !current.signal.aborted) {
            const frame = pending
            pending = undefined
            const bitmap = await createImageBitmap(new Blob([frame.jpeg], { type: 'image/jpeg' }))
            try {
              if (current.signal.aborted || !visible()) return
              if (surface!.width !== bitmap.width) surface!.width = bitmap.width
              if (surface!.height !== bitmap.height) surface!.height = bitmap.height
              draw!.drawImage(bitmap, 0, 0)
              capturedAtUtc = frame.capturedAtUtc
              if (first) {
                first = false
                retryDelay = 1000
                imageRef.current = handle
                setHasFrame(true)
                setStatus('live')
              }
              watch()
            } finally { bitmap.close() }
          }
        } catch { current.abort() }
        finally { decoding = false }
      }
      try {
        watch()
        const response = await parkingApi.live(id!, revision!, current.signal)
        await readParkingFrames(response, frame => {
          pending = frame
          if (!decoding) void paint()
        })
      } catch { /* Reconnect only while the camera is visible. */ }
      finally {
        clearTimeout(timeout)
        current.abort()
        pending = undefined
        if (connection === current) {
          connection = null
          if (visible()) {
            setStatus('offline')
            retry = setTimeout(connect, retryDelay)
            retryDelay = Math.min(8000, retryDelay * 2)
          }
        }
      }
    }
    const update = () => {
      clearTimeout(retry)
      if (visible()) { void connect(); return }
      connection?.abort()
      connection = null
      retryDelay = 1000
      if (active) setStatus('connecting')
    }
    const observer = new IntersectionObserver(([entry]) => { inView = entry.isIntersecting; update() })
    observer.observe(area)
    document.addEventListener('visibilitychange', update)
    return () => {
      active = false
      update()
      observer.disconnect()
      document.removeEventListener('visibilitychange', update)
      if (imageRef.current === handle) imageRef.current = null
    }
  }, [id, revision, imageRef])
  return { canvas, viewport, hasFrame, status }
}
