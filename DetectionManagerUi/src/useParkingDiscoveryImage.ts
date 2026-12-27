import { useEffect, useRef, useState, type MutableRefObject } from 'react'
import type { ParkingFrame } from './parkingLiveFrames'

export type ParkingFrameSink = MutableRefObject<((frame: ParkingFrame) => void) | null>

// Video bypasses React state. One image may be decoding and one newer image may
// wait; every superseded image is discarded rather than queued for painting.
export function useParkingDiscoveryImage(sink?: ParkingFrameSink) {
  const canvas = useRef<HTMLCanvasElement>(null)
  const [hasFrame, setHasFrame] = useState(false)
  useEffect(() => {
    setHasFrame(false)
    const surface = canvas.current, draw = surface?.getContext('2d', { alpha: false })
    if (!surface || !draw || !sink) return
    let active = true, decoding = false, first = true
    let pending: ParkingFrame | undefined
    const paint = async () => {
      decoding = true
      try {
        while (active && pending) {
          const frame = pending; pending = undefined
          const bitmap = await createImageBitmap(new Blob([frame.jpeg], { type: 'image/jpeg' }))
          try {
            if (!active || document.hidden) continue
            if (surface.width !== bitmap.width) surface.width = bitmap.width
            if (surface.height !== bitmap.height) surface.height = bitmap.height
            draw.drawImage(bitmap, 0, 0)
            if (first) { first = false; setHasFrame(true) }
          } finally { bitmap.close() }
        }
      } catch { /* A later good frame can recover without retaining corrupt data. */ }
      finally { decoding = false }
    }
    const receive = (frame: ParkingFrame) => {
      if (!active || document.hidden) return
      pending = frame
      if (!decoding) void paint()
    }
    sink.current = receive
    return () => { active = false; pending = undefined; if (sink.current === receive) sink.current = null }
  }, [sink])
  return { canvas, hasFrame }
}
