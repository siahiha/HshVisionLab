import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import test from 'node:test'
import ts from 'typescript'

const source = await readFile(new URL('../src/historyDeletion.ts', import.meta.url), 'utf8')
const { outputText } = ts.transpileModule(source, { compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.ES2022 } })
const { HistoryDeletionSession, deletionFailureMessage, rejectedPlateDateRange } = await import(`data:text/javascript;base64,${Buffer.from(outputText).toString('base64')}`)
const state = (name, count = 0) => ({ id: 'operation', state: name, totalCount: 1000, processedCount: count, deletedCount: count, isFinished: ['Completed', 'Cancelled', 'Failed'].includes(name) })
const noDelay = async () => {}

test('rejected archive calendar days cover local midnight through the last .NET tick of the end date', () => {
  const selection = rejectedPlateDateRange('2026-03-10', '2026-03-11')
  assert.equal(selection.fromUtc, new Date(2026, 2, 10).toISOString())
  assert.equal(selection.toUtc, new Date(2026, 2, 11, 23, 59, 59, 999).toISOString().replace('999Z', '9999999Z'))
  assert.equal(rejectedPlateDateRange('', ''), undefined)
  assert.equal(rejectedPlateDateRange('2026-03-12', '2026-03-11'), undefined)
})

test('operation identity works on LAN HTTP without crypto.randomUUID', async (t) => {
  t.mock.method(crypto, 'randomUUID', () => { throw new Error('unavailable on HTTP') })
  let operationId
  const session = new HistoryDeletionSession({
    startEventDeletion: async (_selection, id) => { operationId = id; return { ...state('Completed', 0), id } },
  }, () => {})
  await session.run({})
  assert.match(operationId, /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/)
})

test('cancel during start waits for server acknowledgement and returns committed partial count', async () => {
  let finishStart
  const started = new Promise(resolve => { finishStart = resolve })
  let cancelCalls = 0
  const seen = []
  const session = new HistoryDeletionSession({
    startEventDeletion: () => started,
    eventDeletion: async () => state('Cancelled', 200),
    cancelEventDeletion: async () => { cancelCalls++; return state('Cancelling', 200) },
  }, value => seen.push(value), 'operation', noDelay)
  const result = session.run({ recordKind: 'Scenario', triggerId: 'selected-trigger' })
  session.cancel()
  assert.equal(cancelCalls, 0)
  assert.equal(seen.at(-1).state, 'Cancelling')
  finishStart(state('Running', 200))
  assert.deepEqual(await result, state('Cancelled', 200))
  assert.equal(cancelCalls, 1)
  assert.equal(seen.some(value => value.state === 'Completed'), false)
})

test('a lost start response retries the same operation and exact filter scope', async () => {
  const requests = []
  const selection = { recordKind: 'Detection', taskId: 'plate task', fromUtc: '2026-01-01T00:00:00Z' }
  const session = new HistoryDeletionSession({
    startEventDeletion: async (filter, id) => {
      requests.push({ filter, id })
      if (requests.length === 1) throw new TypeError('connection lost')
      return state('Running', 400)
    },
    eventDeletion: async () => state('Completed', 1000),
    cancelEventDeletion: async () => { throw new Error('unexpected cancel') },
  }, () => {}, 'operation', noDelay)
  assert.equal((await session.run(selection)).state, 'Completed')
  assert.deepEqual(requests, [{ filter: selection, id: 'operation' }, { filter: selection, id: 'operation' }])
})

test('temporary polling and cancellation errors keep the popup active and retry cancel', async () => {
  let polls = 0
  let cancellations = 0
  let session
  const updates = []
  session = new HistoryDeletionSession({
    startEventDeletion: async () => state('Running', 200),
    eventDeletion: async () => {
      polls++
      if (polls === 1) throw new TypeError('offline')
      return cancellations >= 2 ? state('Cancelled', 400) : state('Running', 400)
    },
    cancelEventDeletion: async () => {
      cancellations++
      if (cancellations === 1) throw new TypeError('offline')
      return state('Cancelling', 400)
    },
  }, (value, lost) => {
    updates.push({ value, lost })
    if (value.state === 'Running') session.cancel()
  }, 'operation', noDelay)
  assert.deepEqual(await session.run({}), state('Cancelled', 400))
  assert.equal(cancellations, 2)
  assert.ok(updates.some(update => update.lost))
  assert.equal(updates.at(-1).lost, false)
})

test('validation and missing operation failures stop polling and show failure', async () => {
  let calls = 0
  const session = new HistoryDeletionSession({
    startEventDeletion: async () => { calls++; throw Object.assign(new Error('unsupported endpoint'), { status: 404 }) },
  }, () => {}, 'operation', noDelay)
  const result = await session.run({})
  assert.equal(result.state, 'Failed')
  assert.equal(result.error, 'unsupported endpoint')
  assert.equal(result.httpStatus, 404)
  assert.equal(calls, 1)
})

test('a rejected start reports the HTTP error without claiming any deletion occurred', async () => {
  const session = new HistoryDeletionSession({
    startEventDeletion: async () => { throw Object.assign(new Error('400 Bad Request'), { status: 400 }) },
  }, () => {}, 'operation', noDelay)
  const result = await session.run({})
  assert.equal(result.deletedCount, 0)
  assert.equal(result.httpStatus, 400)
  assert.equal(deletionFailureMessage(result, 'fa'), 'درخواست حذف نامعتبر است (خطای ۴۰۰).')
  assert.equal(deletionFailureMessage(result, 'en'), '400 Bad Request')
})

test('server completion wins a late cancel without replacing success with cancellation', async () => {
  let cancelCalls = 0
  const session = new HistoryDeletionSession({
    startEventDeletion: async () => state('Completed', 1000),
    cancelEventDeletion: async () => { cancelCalls++; return state('Cancelled', 900) },
  }, () => {}, 'operation', noDelay)
  const result = await session.run({})
  session.cancel()
  assert.equal(result.state, 'Completed')
  assert.equal(cancelCalls, 0)
})

test('a delayed poll cannot move progress backwards after a newer cancellation response', async () => {
  let session
  let finishPoll
  let polling
  let polls = 0
  const pollStarted = new Promise(resolve => { polling = resolve })
  const delayedPoll = new Promise(resolve => { finishPoll = resolve })
  const seen = []
  session = new HistoryDeletionSession({
    startEventDeletion: async () => state('Running', 200),
    eventDeletion: async () => { if (++polls === 1) { polling(); return delayedPoll } return state('Cancelled', 600) },
    cancelEventDeletion: async () => state('Cancelling', 600),
  }, value => seen.push(value), 'operation', noDelay)
  const result = session.run({})
  await pollStarted
  session.cancel()
  await Promise.resolve()
  finishPoll(state('Running', 400))
  assert.equal((await result).deletedCount, 600)
  assert.ok(seen.every((value, i) => i === 0 || value.processedCount >= seen[i - 1].processedCount))
})
