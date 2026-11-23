// Invoked only by ScenarioFlow --history-deletion-web-contract. The parent hosts
// the real API over a disposable database; no fetch mocks or live service data.
import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import ts from 'typescript'

const base = new URL(process.argv[2])
assert.equal(base.hostname, '127.0.0.1')
async function load(name) {
  const source = (await readFile(new URL(`../src/${name}.ts`, import.meta.url), 'utf8'))
    .replaceAll('import.meta.env', `(${JSON.stringify({ VITE_HSH_API_BASE_URL: base.origin })})`)
  const { outputText } = ts.transpileModule(source, { compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.ES2022 } })
  return import(`data:text/javascript;base64,${Buffer.from(outputText).toString('base64')}`)
}
const { api } = await load('api')
const { HistoryDeletionSession } = await load('historyDeletion')
const seen = []
const session = new HistoryDeletionSession(api, status => seen.push(status))
const result = await session.run({ recordKind: 'Detection', taskId: 'plate-task' })
assert.equal(result.state, 'Completed', `Actual HTTP deletion returned ${result.state}: ${result.error ?? ''}`)
assert.equal(result.totalCount, 1)
assert.equal(result.processedCount, 1)
assert.equal(result.deletedCount, 2)
assert.ok(seen[0].id)
assert.equal((await api.cancelEventDeletion(result.id)).state, 'Completed')
console.log('PASS: generated web ID, JSON request, polling, filtered deletion and cascade over real HTTP.')
