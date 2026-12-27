export type ParkingFrame = { jpeg: Uint8Array<ArrayBuffer>; capturedAtUtc: string }

// Each part carries a length. Allocate once per frame, even when the network splits it into small chunks.
export async function readParkingFrames(response: Response, publish: (frame: ParkingFrame) => void,
  publishJson?: (message: unknown) => void) {
  const type = response.headers.get('Content-Type') ?? ''
  if (!response.ok || !response.body || !/^multipart\/x-mixed-replace\b/i.test(type))
    throw new Error('Parking stream unavailable')
  const boundary = /;\s*boundary=(?:"([^"]+)"|([^;\s]+))/i.exec(type)
  if (!boundary) throw new Error('Missing frame boundary')
  const marker = '--' + (boundary[1] ?? boundary[2])
  const header = new Uint8Array(2048)
  const decoder = new TextDecoder()
  let headerSize = 0, written = 0
  let jpeg: Uint8Array<ArrayBuffer> | undefined
  let capturedAtUtc = ''
  let contentType = 'image/jpeg'
  const reader = response.body.getReader()
  try {
    while (true) {
      const { value, done } = await reader.read()
      if (done) return
      let offset = 0
      while (offset < value.length) {
        if (jpeg) {
          const count = Math.min(value.length - offset, jpeg.length - written)
          jpeg.set(value.subarray(offset, offset + count), written)
          written += count
          offset += count
          if (written === jpeg.length) {
            if (contentType === 'application/json' && publishJson) publishJson(JSON.parse(decoder.decode(jpeg)))
            else if (contentType === 'image/jpeg') publish({ jpeg, capturedAtUtc })
            else throw new Error('Unsupported parking stream part')
            jpeg = undefined
          }
          continue
        }
        if (headerSize === header.length) throw new Error('Frame header too large')
        header[headerSize++] = value[offset++]
        if (headerSize < 4 || header[headerSize - 1] !== 10 || header[headerSize - 2] !== 13 ||
            header[headerSize - 3] !== 10 || header[headerSize - 4] !== 13) continue
        const fields = decoder.decode(header.subarray(0, headerSize)).trim()
        const length = Number(/^Content-Length:\s*(\d+)\s*$/im.exec(fields)?.[1])
        if (fields.split('\r\n', 1)[0] !== marker || !Number.isInteger(length) || length < 1 || length > 4 * 1024 * 1024)
          throw new Error('Invalid parking frame')
        capturedAtUtc = /^X-Capture-Time:[ \t]*([^\r\n]+)/im.exec(fields)?.[1]?.trim() || new Date().toISOString()
        contentType = /^Content-Type:[ \t]*([^;\r\n]+)/im.exec(fields)?.[1]?.trim().toLowerCase() || 'image/jpeg'
        jpeg = new Uint8Array(length)
        written = 0
        headerSize = 0
      }
    }
  } finally {
    try { await reader.cancel() } finally { reader.releaseLock() }
  }
}
