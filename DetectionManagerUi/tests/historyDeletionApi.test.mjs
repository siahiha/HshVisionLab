import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import ts from 'typescript';

const source = (await readFile(new URL('../src/api.ts', import.meta.url), 'utf8')).replaceAll('import.meta.env', '({})');
const { outputText } = ts.transpileModule(source, { compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.ES2022 } });
const { api, eventHistoryQuery } = await import(`data:text/javascript;base64,${Buffer.from(outputText).toString('base64')}`);

test('progress API preserves deletion filters, operation identity and cancel path', async (t) => {
  const requests = [];
  t.mock.method(globalThis, 'fetch', async (path, init) => {
    requests.push({ path, method: init.method ?? 'GET', body: init.body && JSON.parse(init.body) });
    return new Response(JSON.stringify({ id: 'operation' }));
  });
  const selection = { recordKind: 'Scenario', scenarioId: 'entry', triggerId: 'trigger/1', toUtc: '2026-01-02T23:59:59.999Z' };
  await api.startEventDeletion(selection, 'operation');
  await api.eventDeletion('operation');
  await api.cancelEventDeletion('operation');
  assert.deepEqual(requests, [
    { path: '/api/v1/event-deletions', method: 'POST', body: { ...selection, operationId: 'operation' } },
    { path: '/api/v1/event-deletions/operation', method: 'GET', body: undefined },
    { path: '/api/v1/event-deletions/operation/cancel', method: 'POST', body: undefined },
  ]);
});

test('bulk history deletion sends type, scenario and exact time bounds to the server', async (t) => {
  let request;
  t.mock.method(globalThis, 'fetch', async (path, init) => {
    request = { url: new URL(path, 'http://localhost'), method: init.method };
    return new Response(JSON.stringify({ deletedCount: 2 }));
  });
  const selection = { recordKind: 'Scenario', scenario: 'PlateFaceAssociation', fromUtc: '2026-01-01T00:00:00.000Z', toUtc: '2026-01-02T23:59:59.999Z' };
  assert.deepEqual(await api.deleteEvents(selection), { deletedCount: 2 });
  assert.equal(request.method, 'DELETE');
  assert.equal(request.url.pathname, '/api/v1/events');
  assert.deepEqual(Object.fromEntries(request.url.searchParams), selection);
});

test('single record deletion uses an encoded identity and never falls back to bulk deletion', async (t) => {
  let request;
  t.mock.method(globalThis, 'fetch', async (path, init) => {
    request = { path, method: init.method };
    return new Response(JSON.stringify({ deletedCount: 3 }));
  });
  await api.deleteEvents({ eventId: 'record/with?reserved', recordKind: 'Detection' });
  assert.deepEqual(request, { path: '/api/v1/events/record%2Fwith%3Freserved', method: 'DELETE' });
});

test('failed deletion is reported to the caller instead of being shown as success', async (t) => {
  t.mock.method(globalThis, 'fetch', async () => new Response(JSON.stringify({ error: 'Invalid range' }), { status: 400 }));
  await assert.rejects(api.deleteEvents({ recordKind: 'Scenario' }), { status: 400, message: 'Invalid range' });
});

for (const filters of [
  { recordKind: 'Scenario', scenario: 'PlateFaceAssociation', scenarioId: 'entry & 1', triggerId: 'client/a?' },
  { recordKind: 'Detection', scenario: 'PlateOnly', taskId: 'plate task & 2' },
]) test(`grid and deletion use identical identity filters for ${filters.recordKind}`, async (t) => {
  const requests = [];
  t.mock.method(globalThis, 'fetch', async (path, init) => {
    requests.push({ url: new URL(path, 'http://localhost'), method: init.method ?? 'GET' });
    return new Response(JSON.stringify(init.method === 'DELETE' ? { deletedCount: 0 } : []));
  });
  await api.events(`&${eventHistoryQuery(filters)}`, undefined, 500);
  await api.deleteEvents(filters);
  assert.equal(requests[0].method, 'GET');
  assert.equal(requests[0].url.searchParams.get('limit'), '500');
  requests[0].url.searchParams.delete('limit');
  assert.deepEqual(Object.fromEntries(requests[0].url.searchParams), filters);
  assert.equal(requests[1].method, 'DELETE');
  assert.deepEqual(Object.fromEntries(requests[1].url.searchParams), filters);
});
