import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import test from 'node:test'
import ts from 'typescript'

async function asModule(name, replace) {
  let source = replace(await readFile(new URL('../src/' + name, import.meta.url), 'utf8'))
  if (name === 'parking.ts') source = source.replace("'./parkingLiveFrames'", JSON.stringify(await asModule('parkingLiveFrames.ts', source => source)))
  const { outputText } = ts.transpileModule(source, { compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.ES2022 } })
  return 'data:text/javascript;base64,' + Buffer.from(outputText).toString('base64')
}
const api = await asModule('api.ts', source => source.replaceAll('import.meta.env', '({})'))
const module = await asModule('parking.ts', source => source.replace("'./api'", JSON.stringify(api)))
const { parkingApi, newParkingCamera, parkingBoxesCoveringSpots, parkingDisplayStates, parkingDateRange, validParkingSupportPoints } = await import(module)
const { validParkingDiscoveryOptions, parkingVisibleBoxes } = await import(module)

test('new and recreated cameras show detected targets before any parking spots exist', () => {
  const boxes = [{ x: .1, y: .2, width: .3, height: .5 }, { x: .6, y: .2, width: .3, height: .5 }]
  const original = structuredClone(boxes)
  assert.deepEqual(parkingVisibleBoxes(boxes, []), boxes)
  assert.deepEqual(parkingVisibleBoxes([], []), [])
  assert.deepEqual(boxes, original)
})

test('editing shows unmatched targets even after the first spot is placed or controls are temporarily locked', () => {
  const boxes = [{ x: .1, y: .2, width: .3, height: .5 }, { x: .6, y: .2, width: .3, height: .5 }]
  const spots = [{ id: 'a', name: 'A1', x: .25, y: .45 }]
  assert.deepEqual(parkingVisibleBoxes(boxes, spots, true), boxes)
  assert.deepEqual(parkingVisibleBoxes(boxes, spots, false), [boxes[0]])
  assert.deepEqual(parkingVisibleBoxes([], spots, true), [])
})

test('automatic discovery sends the complete draft and naming inputs without saving it', async t => {
  const draft = { ...newParkingCamera(), name: 'Camera', revision: 3, sourceKind: 'shared', sharedCameraId: 'existing',
    spots: [{ id: 'keep', name: ' Custom ', x: .2, y: .4, supportPoints: [{ id: 'p', x: .21, y: .4 }] }] }
  const before = structuredClone(draft)
  const controller = new AbortController()
  const options = { label: ' A ', startNumber: 5, durationSeconds: 10 }
  const output = { spots: draft.spots, added: 0, updated: 1, needsReview: 0, samples: 10, sample: null }
  let calls = 0
  t.mock.method(globalThis, 'fetch', async (path, init) => {
    calls++
    assert.equal(path, '/api/v1/parking/discover')
    assert.equal(init.method, 'POST')
    assert.equal(init.signal, controller.signal)
    assert.equal(init.cache, 'no-store')
    const sent = JSON.parse(init.body)
    assert.deepEqual(sent.options, { ...options, label: 'A' })
    assert.equal(sent.camera.revision, 3)
    assert.deepEqual(sent.camera.spots, [{ ...draft.spots[0], name: 'Custom' }])
    return Response.json(output)
  })
  assert.deepEqual(await parkingApi.discover(draft, options, controller.signal), output)
  assert.equal(calls, 1)
  assert.deepEqual(draft, before)
})

test('discovery inputs enforce whole numbers, bounded duration and concise labels', () => {
  const valid = { label: 'A', startNumber: 1, durationSeconds: 10 }
  assert.equal(validParkingDiscoveryOptions(valid), true)
  assert.equal(validParkingDiscoveryOptions({ ...valid, label: 'ب', startNumber: 1_000_000_000, durationSeconds: 30 }), true)
  for (const change of [{ label: ' ' }, { label: 'A\n' }, { label: 'A'.repeat(33) }, { startNumber: 0 },
    { startNumber: 1.5 }, { startNumber: NaN }, { startNumber: 1_000_000_001 }, { durationSeconds: 4 },
    { durationSeconds: 31 }, { durationSeconds: 5.5 }])
    assert.equal(validParkingDiscoveryOptions({ ...valid, ...change }), false)
})

function discoveryStream(parts) {
  const encoder = new TextEncoder(), chunks = []
  for (const part of parts) {
    const data = part instanceof Uint8Array ? part : encoder.encode(JSON.stringify(part))
    chunks.push(encoder.encode(`--scan\r\nContent-Type: ${part instanceof Uint8Array ? 'image/jpeg' : 'application/json'}\r\nContent-Length: ${data.length}\r\nX-Capture-Time: 2026-12-10T12:00:00Z\r\n\r\n`), data, encoder.encode('\r\n'))
  }
  return new Response(new ReadableStream({ start(controller) {
    for (const chunk of chunks) for (let i = 0; i < chunk.length; i += 7) controller.enqueue(chunk.slice(i, i + 7))
    controller.close()
  } }), { headers: { 'Content-Type': 'multipart/x-mixed-replace; boundary=scan' } })
}

test('live discovery publishes video and real progress before returning its final result', async t => {
  const result = { spots: [], added: 0, updated: 0, needsReview: 0, samples: 3, sample: null, reviewBoxes: [] }
  const updates = [], frames = []
  const update = { elapsedMilliseconds: 3000, durationMilliseconds: 10000, samples: 3, phase: 'checking', preview: result }
  t.mock.method(globalThis, 'fetch', async (path, init) => {
    assert.equal(path, '/api/v1/parking/discover/live')
    assert.equal(init.redirect, 'error')
    assert.equal(init.headers.Accept, 'multipart/x-mixed-replace')
    return discoveryStream([{ type: 'progress', update }, new Uint8Array([255, 216, 255, 217]), { type: 'result', result }])
  })
  const actual = await parkingApi.discoverLive(newParkingCamera(), { label: 'A', startNumber: 1, durationSeconds: 10 },
    new AbortController().signal, value => updates.push(value), value => frames.push(value))
  assert.deepEqual(actual, result)
  assert.deepEqual(updates, [update])
  assert.deepEqual([...frames[0].jpeg], [255, 216, 255, 217])
})

test('interrupted or failed live discovery cannot publish a partial final layout', async t => {
  const run = () => parkingApi.discoverLive(newParkingCamera(), { label: 'A', startNumber: 1, durationSeconds: 10 },
    new AbortController().signal, () => {}, () => {})
  t.mock.method(globalThis, 'fetch', async () => discoveryStream([{ type: 'progress', update: { samples: 1 } }]))
  await assert.rejects(run, error => error.code === 'parking_discovery_interrupted')
  t.mock.method(globalThis, 'fetch', async () => discoveryStream([{ type: 'error', code: 'parking_detection_unavailable' }]))
  await assert.rejects(run, error => error.code === 'parking_detection_unavailable')
})

test('support points round-trip without changing the primary point or other spots', async t => {
  const spot = { id: 'a', name: ' A ', x: .1, y: .4, supportPoints: [
    { id: 'p1', x: .35, y: .35 }, { id: 'p2', x: .45, y: .45 },
  ] }
  const other = { id: 'b', name: 'B', x: .9, y: .4 }
  const draft = { ...newParkingCamera(), name: 'Test', spots: [spot, other] }
  const before = structuredClone(draft)
  let sent
  t.mock.method(globalThis, 'fetch', async (_path, init) => {
    sent = JSON.parse(init.body)
    return Response.json(sent)
  })
  const saved = await parkingApi.save(draft)
  assert.deepEqual(saved.spots, [{ ...spot, name: 'A' }, other])
  assert.deepEqual(sent.spots[0].supportPoints, spot.supportPoints)
  assert.deepEqual(draft, before)
})

test('support point validation accepts zero through eight points and rejects duplicate, nonfinite and unbounded points', () => {
  const spot = { id: 'a', name: 'A', x: .1, y: .4 }
  const points = [{ id: 'p1', x: .35, y: .35 }, { id: 'p2', x: .45, y: .45 }]
  for (const supportPoints of [undefined, null, [], [points[0]], points,
    Array.from({ length: 8 }, (_, i) => ({ id: 'p' + i, x: i / 10, y: .2 }))])
    assert.equal(validParkingSupportPoints({ ...spot, supportPoints }), true)
  for (const supportPoints of [[{ ...points[0], x: spot.x, y: spot.y }], [points[0], points[0]],
    [points[0], { ...points[1], x: NaN }], [points[0], { ...points[1], y: 1.1 }],
    [points[0], { ...points[1], id: 'bad id' }], [points[0], { id: 'p3', x: spot.x, y: spot.y }],
    [points[0], { ...points[0], id: 'p3' }], Array.from({ length: 9 }, (_, i) => ({ id: 'p' + i, x: i / 10, y: .2 }))])
    assert.equal(validParkingSupportPoints({ ...spot, supportPoints }), false)
})

test('a vehicle covering support points remains visible when it misses the primary', () => {
  const relevant = { x: .2, y: .2, width: .4, height: .4 }
  const irrelevant = { x: .7, y: .7, width: .1, height: .1 }
  const spots = [{ id: 'a', name: 'A', x: .1, y: .4, supportPoints: [{ id: 'p1', x: .35, y: .35 }, { id: 'p2', x: .45, y: .45 }] }]
  assert.deepEqual(parkingBoxesCoveringSpots([relevant, irrelevant], spots), [relevant])
})
test('history bounds are local midnights and include the last selected calendar day', () => {
  assert.deepEqual(parkingDateRange('2026-12-30', '2026-12-31'), {
    fromUtc: new Date(2026, 11, 30).toISOString(), untilUtc: new Date(2027, 0, 1).toISOString(),
  })
  assert.equal(parkingDateRange('2026-12-31', '2026-12-30'), undefined)
})
const { readParkingFrames } = await import(await asModule('parkingLiveFrames.ts', source => source))
const controller = new AbortController()
const camera = { ...newParkingCamera(), sourceKind: 'shared', sharedCameraId: 'existing', name: 'Test', model: 'model', revision: 3 }

test('input size defaults for legacy cameras and survives preview and save', async t => {
  const { inputSize, ...legacy } = camera
  assert.equal(inputSize, 0)
  const sent = []
  t.mock.method(globalThis, 'fetch', async (_path, init) => {
    if (!init.body) return Response.json([legacy])
    sent.push(JSON.parse(init.body))
    return Response.json(sent.at(-1))
  })
  const [restored] = await parkingApi.cameras(controller.signal)
  assert.equal(restored.inputSize, 0)
  const draft = { ...restored, inputSize: 960 }
  await parkingApi.preview(draft, controller.signal)
  const saved = await parkingApi.save(draft)
  assert.deepEqual(sent.map(body => body.inputSize), [960, 960])
  assert.equal(saved.inputSize, 960)
  assert.equal(restored.inputSize, 0)
})

test('USB and camera identity properties round-trip independently of an installed processing model', async t => {
  const { cameraCode, enabled, reconnectDelaySec, ...legacy } = camera
  const deviceId = 'usb:' + 'A'.repeat(64)
  let saved
  t.mock.method(globalThis, 'fetch', async (_path, init) => {
    if (!init.body) return Response.json([legacy])
    saved = JSON.parse(init.body)
    return Response.json(saved)
  })
  const [restored] = await parkingApi.cameras(controller.signal)
  assert.deepEqual([restored.cameraCode, restored.enabled, restored.reconnectDelaySec], ['', true, 3])
  const fresh = newParkingCamera()
  assert.deepEqual([fresh.sourceKind, fresh.sharedCameraId, fresh.name, fresh.model], ['rtsp', null, '', ''])
  const usb = await parkingApi.save({ ...fresh, sourceKind: 'usb', sourceUrl: deviceId, cameraCode: ' U3 ', enabled: false, reconnectDelaySec: 8 })
  assert.deepEqual([usb.cameraCode, usb.enabled, usb.reconnectDelaySec, usb.sourceKind, usb.sharedCameraId, usb.model], ['U3', false, 8, 'usb', null, ''])
  assert.equal(saved.sourceUrl, deviceId)
})

test('one-frame tests can use a saved private source by revision without sending camera processing or spots', async t => {
  const calls = []
  t.mock.method(globalThis, 'fetch', async (path, init) => {
    calls.push(JSON.parse(init.body))
    assert.ok(path.endsWith('/api/v1/parking/source-test'))
    assert.equal(init.redirect, 'error')
    assert.equal(init.signal, controller.signal)
    return new Response(new Uint8Array([0xff, 0xd8]), { headers: { 'Content-Type': 'image/jpeg' } })
  })
  const draft = { ...camera, name: '', model: '', sourceKind: 'rtsp', hasSourceUrl: true, sourceUrl: null }
  const response = await parkingApi.testSource(draft, controller.signal)
  assert.equal(response.headers.get('Content-Type'), 'image/jpeg')
  assert.deepEqual(calls[0], { id: draft.id, revision: 3, sourceKind: 'rtsp', sharedCameraId: null, sourceUrl: null, transport: 'tcp' })
})

test('a newly selected camera loads SQLite states and carries each one until its own live confirmation', async t => {
  const savedAtUtc = '2026-01-02T03:04:05Z'
  const baseline = [{ id: 'a', state: 'occupied', savedAtUtc }, { id: 'b', state: 'empty', savedAtUtc }, { id: 'c', state: 'unknown' }]
  let live = baseline.map(({ id }) => ({ id, state: 'unknown' }))
  const read = []
  t.mock.method(globalThis, 'fetch', async (path, init) => {
    const url = new URL(path, 'https://test.invalid')
    read.push(url.pathname)
    if (url.pathname.endsWith('/checkpoints')) {
      assert.equal(url.searchParams.get('revision'), '3')
      assert.equal(init.cache, 'no-store')
      return Response.json({status:'restored', spots:baseline, boxes:[], capturedAtUtc:null, jpeg:null})
    }
    return Response.json({ status:'ok', spots:live, boxes:[], capturedAtUtc:'2026-01-02T04:00:00Z', jpeg:null })
  })
  let shown = await parkingApi.checkpoints(camera, controller.signal)
  shown = await parkingApi.sample(camera, shown, controller.signal)
  assert.deepEqual(shown.spots, baseline)
  live[0] = { id:'a', state:'empty' }
  shown = await parkingApi.sample(camera, shown, controller.signal)
  assert.deepEqual(shown.spots, [live[0], baseline[1], baseline[2]])
  assert.deepEqual([...parkingDisplayStates(shown, true).keys()], ['b'])
  live[0] = { id:'a', state:'unknown' }
  shown = await parkingApi.sample(camera, shown, controller.signal)
  assert.deepEqual(shown.spots, [live[0], baseline[1], baseline[2]])
  assert.equal(read.filter(p => p.endsWith('/checkpoints')).length, 1)
})

test('monitoring shows saved spot states before capture and distinguishes them from live confirmations', () => {
  const saved = { id: 'a', state: 'occupied', savedAtUtc: '2026-01-02T03:04:05Z' }
  const fresh = { id: 'b', state: 'empty' }
  for (const status of ['restored', 'unavailable', 'stale']) {
    const displayed = parkingDisplayStates({ status, spots: [saved, fresh] })
    assert.deepEqual([...displayed.values()], [saved])
  }
  assert.deepEqual([...parkingDisplayStates({ status: 'ok', spots: [saved, fresh] }).values()], [saved, fresh])
  assert.equal(parkingDisplayStates(null).size, 0)
})

test('only displays boxes containing a current spot, including edges and corners', () => {
  const left = { x: 0, y: .25, width: .5, height: .25 }
  const right = { x: .5, y: .25, width: .25, height: .25 }
  const lane = { x: 0, y: .75, width: 1, height: .25 }
  const boxes = [left, lane, right]
  const interior = { id: 'a', name: 'A', x: .25, y: .375 }
  const corner = { id: 'b', name: 'B', x: .5, y: .5 }
  assert.deepEqual(parkingBoxesCoveringSpots(boxes, [interior, corner]), [left, right])
  assert.deepEqual(parkingBoxesCoveringSpots(boxes, [{ ...corner, y: .501 }]), [])
  assert.deepEqual(parkingBoxesCoveringSpots(boxes, [interior]), [left])
  assert.deepEqual(parkingBoxesCoveringSpots(boxes, []), [])
  assert.deepEqual(boxes, [left, lane, right])
})

test('confirmation counts, shared ambiguity timeout and box visibility round-trip for new and legacy cameras', async t => {
  const { occupiedConfirmations, emptyConfirmations, ambiguityTimeoutSeconds, showVehicleBoxes, targetType, ...legacy } = camera
  assert.equal(targetType, 'vehicle')
  assert.equal(showVehicleBoxes, true)
  assert.deepEqual([occupiedConfirmations, emptyConfirmations], [3, 2])
  assert.equal(ambiguityTimeoutSeconds, 30)
  const methods = []
  t.mock.method(globalThis, 'fetch', async (_path, init) => {
    if (!init.body) return Response.json([legacy, { ...legacy, emptyConfirmations: 4, showVehicleBoxes: false }])
    methods.push(init.method)
    return Response.json(JSON.parse(init.body))
  })
  const [stored, partial] = await parkingApi.cameras(controller.signal)
  assert.deepEqual([stored.showVehicleBoxes, partial.showVehicleBoxes], [true, false])
  assert.deepEqual([stored.occupiedConfirmations, stored.emptyConfirmations], [3, 2])
  assert.deepEqual([partial.occupiedConfirmations, partial.emptyConfirmations], [3, 4])
  assert.equal(stored.targetType, 'vehicle')
  assert.deepEqual([stored.ambiguityTimeoutSeconds, partial.ambiguityTimeoutSeconds], [30, 30])
  const added = await parkingApi.save({ ...stored, targetType: 'person', revision: 0, occupiedConfirmations: 4, emptyConfirmations: 1, ambiguityTimeoutSeconds: 12, showVehicleBoxes: false })
  assert.equal(added.targetType, 'person')
  assert.equal(added.showVehicleBoxes, false)
  assert.deepEqual([added.occupiedConfirmations, added.emptyConfirmations], [4, 1])
  assert.equal(added.ambiguityTimeoutSeconds, 12)
  const edited = await parkingApi.save({ ...added, revision: 1, emptyConfirmations: 6, ambiguityTimeoutSeconds: 0, showVehicleBoxes: true })
  assert.equal(edited.showVehicleBoxes, true)
  assert.equal(edited.targetType, 'person')
  assert.deepEqual([edited.occupiedConfirmations, edited.emptyConfirmations], [4, 6])
  assert.equal(edited.ambiguityTimeoutSeconds, 0)
  assert.deepEqual(methods, ['POST', 'PUT'])
})

test('expired ambiguity overrides saved checkpoints and remains unknown until fresh confirmation', async t => {
  const prior = { id: 'a', state: 'occupied', savedAtUtc: '2026-01-02T03:04:05Z' }
  const expired = { id: 'a', state: 'unknown', ambiguityExpired: true }
  let live = expired
  t.mock.method(globalThis, 'fetch', async () => Response.json({
    status: 'ok', spots: [live], boxes: [], capturedAtUtc: '2026-01-02T04:00:00Z', jpeg: null,
  }))
  let shown = await parkingApi.sample(camera, { spots: [prior] }, controller.signal)
  assert.deepEqual(shown.spots, [expired])
  assert.deepEqual([...parkingDisplayStates(shown).values()], [expired])
  shown = await parkingApi.sample(camera, shown, controller.signal)
  assert.deepEqual(shown.spots, [expired])
  live = { id: 'a', state: 'occupied' }
  shown = await parkingApi.sample(camera, shown, controller.signal)
  assert.deepEqual(shown.spots, [live])
})

test('monitoring can poll occupancy alone while the video has its own authenticated request', async t => {
  const withKey = await asModule('api.ts', source => source.replaceAll('import.meta.env', '({ VITE_HSH_API_KEY: "test-only" })'))
  const { parkingApi: secured } = await import(await asModule('parking.ts', source => source.replace("'./api'", JSON.stringify(withKey))))
  const requests = []
  t.mock.method(globalThis, 'fetch', async (path, init) => {
    requests.push(new URL(path, 'https://test.invalid'))
    assert.equal(new Headers(init.headers).get('X-Hsh-Api-Key'), 'test-only')
    assert.equal(init.signal, controller.signal)
    return Response.json({ capturedAtUtc: 'later', jpeg: null, status: 'ok' })
  })
  await secured.live('cam/1', 3, controller.signal)
  await secured.sample(camera, { jpeg: 'old', capturedAtUtc: 'earlier' }, controller.signal, false)
  assert.equal(requests[0].pathname + requests[0].search, '/api/v1/parking/cameras/cam%2F1/live?revision=3')
  assert.equal(requests[1].searchParams.get('includeImage'), 'false')
  assert.equal(requests[1].searchParams.has('knownCapture'), false)
})

test('history follows the server cursor per camera and retrieves occupancy photos using the API key', async t => {
  const withKey = await asModule('api.ts', source => source.replaceAll('import.meta.env', '({ VITE_HSH_API_KEY: "test-only" })'))
  const { parkingApi: secured } = await import(await asModule('parking.ts', source => source.replace("'./api'", JSON.stringify(withKey))))
  const { api, serviceUrl } = await import(withKey)
  const paths = []
  t.mock.method(globalThis, 'fetch', async (path, init) => {
    const url = new URL(path, 'https://test.invalid')
    paths.push(url.pathname + url.search)
    assert.equal(new Headers(init.headers).get('X-Hsh-Api-Key'), 'test-only')
    assert.equal(init.signal, controller.signal)
    if (url.pathname.endsWith('/photo')) {
      assert.equal(init.redirect, 'error')
      return new Response(new Uint8Array([0xff, 0xd8]), { headers: { 'Content-Type': 'image/jpeg' } })
    }
    return Response.json({ items: [], nextBefore: paths.length === 1 ? 573 : null })
  })
  const newest = await secured.history('cam/1', null, controller.signal)
  const older = await secured.history('cam/1', newest.nextBefore, controller.signal)
  assert.equal(older.nextBefore, null)
  const photo = await api.loadImage(serviceUrl(secured.photoPath('event/5')), { signal: controller.signal, redirect: 'error' })
  URL.revokeObjectURL(photo)
  assert.deepEqual(paths, ['/api/v1/parking/cameras/cam%2F1/history?limit=25',
    '/api/v1/parking/cameras/cam%2F1/history?limit=25&before=573', '/api/v1/parking/history/event%2F5/photo'])
})

const multipart = { 'Content-Type': 'multipart/x-mixed-replace; boundary="parking-frame"' }

test('spot totals and expanded detail pages send the same merge filter, dates and snapshot', async t => {
  const queries = []
  t.mock.method(globalThis, 'fetch', async path => {
    queries.push(new URL(path, 'https://test.invalid').searchParams)
    return Response.json({ items: [], totalMs: 0, through: 17, nextOffset: null })
  })
  const range = parkingDateRange('2026-03-21', '2026-03-22')
  const merge = { mode: 'Both', minutes: 7 }
  await parkingApi.presenceGroups('cam', 0, 17, controller.signal, range, merge)
  await parkingApi.presence('cam', 50, 17, controller.signal, range, 'A', merge)
  for (const q of queries) {
    assert.equal(q.get('mergeMode'), 'Both')
    assert.equal(q.get('mergeMinutes'), '7')
    assert.equal(q.get('through'), '17')
    assert.equal(q.get('fromUtc'), range.fromUtc)
    assert.equal(q.get('untilUtc'), range.untilUtc)
  }
  assert.equal(queries[1].get('spotId'), 'A')
  assert.equal(queries[1].get('offset'), '50')
})

test('parking video preserves adjacent JPEGs across fragmented headers and binary payloads', async () => {
  const stamp = '2026-03-05T00:00:00Z'
  const frames = [Buffer.from([255, 216, 13, 10, 13, 10, 0, 255, 217]), Buffer.from([255, 216, 128, 255, 217])]
  const bytes = Buffer.concat(frames.flatMap(frame => [Buffer.from('--parking-frame\r\nContent-Type: image/jpeg\r\nContent-Length: ' +
    frame.length + '\r\nX-Capture-Time: ' + stamp + '\r\n\r\n'), frame, Buffer.from('\r\n')]).concat(Buffer.from('--parking-frame--\r\n')))
  for (const step of [1, 17, bytes.length]) {
    const body = new ReadableStream({ start(c) {
      for (let i = 0; i < bytes.length; i += step) c.enqueue(bytes.subarray(i, i + step))
      c.close()
    } })
    const received = []
    await readParkingFrames(new Response(body, { headers: multipart }), frame => received.push(frame))
    assert.deepEqual(received.map(frame => Buffer.from(frame.jpeg)), frames)
    assert.deepEqual(received.map(frame => frame.capturedAtUtc), [stamp, stamp])
  }
})

test('parking video rejects oversized frames and headers before allocating JPEG buffers', async () => {
  for (const text of ['--parking-frame\r\nContent-Length: 9876543210\r\n\r\n', 'x'.repeat(2049)]) {
    await assert.rejects(readParkingFrames(new Response(text, { headers: multipart }), () => assert.fail()))
  }
})

test('only reuses the JPEG of the same captured image and requests the matching settings revision', async t => {
  const previous = { jpeg: 'image1', capturedAtUtc: '2026-03-05T00:00:00Z' }
  let capturedAtUtc = previous.capturedAtUtc
  t.mock.method(globalThis, 'fetch', async path => {
    const url = new URL(path, 'https://test.invalid')
    assert.equal(url.searchParams.get('revision'), '3')
    assert.equal(url.searchParams.get('knownCapture'), previous.capturedAtUtc)
    return Response.json({ capturedAtUtc, jpeg: null, status: 'unavailable' })
  })
  assert.equal((await parkingApi.sample(camera, previous, controller.signal)).jpeg, 'image1')
  capturedAtUtc = '2026-03-05T00:00:01Z'
  assert.equal((await parkingApi.sample(camera, previous, controller.signal)).jpeg, null)
})

test('preview ignores unfinished spot names and only persists positions on save', async t => {
  const calls = []
  t.mock.method(globalThis, 'fetch', async (path, init) => {
    calls.push({ path, data: JSON.parse(init.body) })
    return Response.json({})
  })
  const spot = { id: 'p1', x: .25, y: .75, name: '' }
  const draft = { ...camera, sourceUrl: 'ignored', spots: [spot] }
  await parkingApi.preview(draft, controller.signal)
  await parkingApi.save({ ...draft, spots: [{ ...spot, name: ' A ' }] })
  assert.deepEqual(calls[0].data.spots, [])
  assert.equal(calls[0].data.sourceUrl, null)
  assert.deepEqual(calls[1].data.spots, [{ ...spot, name: 'A' }])
})
