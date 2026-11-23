import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import test from "node:test";
import ts from "typescript";
import { MutationObserver, QueryClient, QueryObserver } from "@tanstack/react-query";

const source = await readFile(new URL("../src/detectionFeed.ts", import.meta.url), "utf8");
const { outputText } = ts.transpileModule(source, { compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.ES2022 } });
const { detectionPanelQuery, detectionPanelLimit, mergeDetectionEvents, reconcileDetectionEvents, updateDetectionPanelFeeds, refreshHistoryAfterDeletion } = await import(`data:text/javascript;base64,${Buffer.from(outputText).toString("base64")}`);
const event = (sequence, recordKind = "Detection", extra = {}) => ({ eventId: `event-${sequence}`, sequence, recordKind, ...extra });

test("successful deletion releases controls even when history refresh never responds", async () => {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false, gcTime: Infinity } } });
  const historyKey = ["events", "&recordKind=Scenario", 500];
  const processingKey = ["events", "&recordKind=Detection", 500];
  client.setQueryData(historyKey, [event(2, "Scenario")]);
  client.setQueryData(processingKey, [event(1)]);
  client.setQueryData(["event", "event-1"], event(1));
  let refreshes = 0;
  const observer = new QueryObserver(client, {
    queryKey: historyKey, staleTime: Infinity,
    queryFn: () => { refreshes++; return new Promise(() => {}); },
  });
  const unsubscribe = observer.subscribe(() => {});
  const mutation = new MutationObserver(client, {
    mutationFn: async () => ({ deletedCount: 2 }),
    onSuccess: () => refreshHistoryAfterDeletion(client),
  });
  let timeout;
  try {
    const result = await Promise.race([
      mutation.mutate(),
      new Promise((_, reject) => { timeout = setTimeout(() => reject(new Error("Deletion waited for the stalled refresh")), 1000); }),
    ]);
    assert.equal(result.deletedCount, 2);
    assert.equal(mutation.getCurrentResult().isPending, false);
    assert.equal(mutation.getCurrentResult().isSuccess, true);
    assert.equal(refreshes, 1);
    assert.equal(observer.getCurrentResult().fetchStatus, "fetching");
    assert.deepEqual(client.getQueryData(historyKey), []);
    assert.deepEqual(client.getQueryData(processingKey), []);
    assert.equal(client.getQueryData(["event", "event-1"]), undefined);
  } finally {
    clearTimeout(timeout);
    unsubscribe();
    client.clear();
  }
});

test("completed scenarios remain visible through a busy processing stream, regardless of client trigger match", () => {
  const scenario = event(1, "Scenario", { trigger: { matched: false }, detectionIds: { face: 10, plate: 11 } });
  const batch = Array.from({ length: 300 }, (_, i) => event(i + 2));
  const result = mergeDetectionEvents([], [scenario, ...batch, event(302, "Legacy"), event(303, undefined, { recordKind: undefined })], 25, "Scenario");
  assert.deepEqual(result, [scenario]);
  assert.equal(detectionPanelQuery("scenario"), "&recordKind=Scenario");
  assert.equal(detectionPanelQuery("processing"), "&recordKind=Detection");
});

test("processing feed excludes scenario and legacy records and retains only the latest bounded records", () => {
  const current = [event(1), event(100, "Scenario"), event(101, "Legacy")];
  const batch = Array.from({ length: 40 }, (_, i) => event(i + 2));
  const before = JSON.stringify([current, batch]);
  const result = mergeDetectionEvents(current, batch, detectionPanelLimit, "Detection");
  assert.equal(result.length, 25);
  assert.deepEqual(result.map(item => item.sequence), Array.from({ length: 25 }, (_, i) => 41 - i));
  assert.equal(JSON.stringify([current, batch]), before);
});

test("polling preserves newer live events and repeated sightings update the canonical record", () => {
  const live = event(10, "Scenario");
  const first = event(9, "Scenario", { source: { sightingCount: 1 } });
  const update = event(9, "Scenario", { source: { sightingCount: 3 } });
  const result = mergeDetectionEvents([live, first], [update, event(8, "Scenario"), event(11)], 25, "Scenario");
  assert.deepEqual(result.map(item => item.sequence), [10, 9, 8]);
  assert.equal(result[1].source.sightingCount, 3);
});

test("switching mode uses independent live caches without creating inactive feeds", () => {
  const client = new QueryClient();
  const key = mode => ["events", detectionPanelQuery(mode), detectionPanelLimit];
  client.setQueryData(key("scenario"), [event(1, "Scenario")]);
  client.setQueryData(["events", "&scenario=custom", 500], [event(4, "Scenario")]);
  updateDetectionPanelFeeds(client, [event(2), event(3, "Scenario")]);
  assert.deepEqual(client.getQueryData(key("scenario")).map(item => item.sequence), [3, 1]);
  assert.equal(client.getQueryData(key("processing")), undefined);
  client.setQueryData(key("processing"), [event(2)]);
  updateDetectionPanelFeeds(client, [event(5), event(6, "Scenario")]);
  assert.deepEqual(client.getQueryData(key("processing")).map(item => item.sequence), [5, 2]);
  assert.deepEqual(client.getQueryData(key("scenario")).map(item => item.sequence), [6, 3, 1]);
  assert.deepEqual(client.getQueryData(["events", "&scenario=custom", 500]).map(item => item.sequence), [4]);
  client.clear();
});

test("polling removes deleted processing records and their cascaded scenarios from every cached kind", () => {
  const detection = event(10);
  const scenario = event(12, "Scenario", { detectionIds: { plate: 10 } });
  const survivor = event(8);
  const before = [scenario, detection, survivor];
  assert.deepEqual(reconcileDetectionEvents(before, before, [survivor], 25), [survivor]);
  assert.deepEqual(reconcileDetectionEvents([scenario], [scenario], [], 25, "Scenario"), []);
  assert.deepEqual(reconcileDetectionEvents(before, before, [], 25), []);
});

test("an older polling response keeps only live changes received during the request", () => {
  const deleted = event(1);
  const unchanged = event(2);
  const live = event(3);
  const result = reconcileDetectionEvents([deleted, unchanged], [live, unchanged, deleted], [unchanged], 25);
  assert.deepEqual(result, [live, unchanged]);
});

test("a live repeat update wins over a stale REST snapshot without retaining unrelated old records", () => {
  const first = event(1, "Scenario", { source: { sightingCount: 1 } });
  const updated = event(1, "Scenario", { source: { sightingCount: 2 } });
  const deleted = event(2, "Scenario");
  assert.deepEqual(reconcileDetectionEvents([first, deleted], [updated, deleted], [first], 25, "Scenario"), [updated]);
});

test("reconciled history remains bounded and cannot mix processing records into trigger history", () => {
  const live = Array.from({length: 60}, (_, i) => event(i + 1, i % 2 ? "Scenario" : "Detection"));
  const result = reconcileDetectionEvents([], live, [], 25, "Scenario");
  assert.equal(result.length, 25);
  assert.ok(result.every(item => item.recordKind === "Scenario"));
  assert.equal(result[0].sequence, 60);
});
