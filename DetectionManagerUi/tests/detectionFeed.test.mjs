import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import test from "node:test";
import ts from "typescript";
import { MutationObserver, QueryClient, QueryObserver } from "@tanstack/react-query";

const source = await readFile(new URL("../src/detectionFeed.ts", import.meta.url), "utf8");
const { outputText } = ts.transpileModule(source, { compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.ES2022 } });
const { detectionPanelQuery, detectionPanelLimit, mergeDetectionEvents, reconcileDetectionEvents, updateDetectionPanelFeeds, updateRejectedPlateFeeds, removeDeletedRejectedPlate, refreshRejectedPlateArchive, refreshHistoryAfterDeletion, updateHistoryArtifacts, withHistoryArtifacts } = await import(`data:text/javascript;base64,${Buffer.from(outputText).toString("base64")}`);
const event = (sequence, recordKind = "Detection", extra = {}) => ({ eventId: `event-${sequence}`, sequence, recordKind, ...extra });

test("archive deletion removes only the confirmed rejected date range and snapshot, including delayed live messages", async () => {
  const c = new QueryClient();
  const timestamp = "2026-03-15T00:00:00Z";
  const outside = event(1, "RejectedPlate", { occurredAtUtc: "2026-03-14T00:00:00Z", source: {} });
  const match = event(2, "RejectedPlate", { occurredAtUtc: timestamp, source: {} });
  const fresh = event(3, "RejectedPlate", { occurredAtUtc: timestamp, source: {} });
  const keys = [["rejected-plates", 25], ["rejected-plates", 51, 10]];
  const normal = ["events", "", 25];
  for (const key of keys) c.setQueryData(key, [fresh, match, outside]);
  c.setQueryData(["rejected-plate", match.eventId], match);
  c.setQueryData(normal, [event(2)]);
  const selection = { scope: "range", fromUtc: timestamp, toUtc: "2026-03-15T23:59:59.9999999Z" };
  await refreshRejectedPlateArchive(c, { state: "Cancelled", maximumSequence: 2 }, selection);
  assert.equal(c.getQueryData(keys[0]).length, 3);
  await refreshRejectedPlateArchive(c, { state: "Completed", maximumSequence: 2 }, selection);
  updateRejectedPlateFeeds(c, [match]);
  for (const key of keys) assert.deepEqual(c.getQueryData(key), [fresh, outside]);
  assert.equal(c.getQueryData(["rejected-plate", match.eventId]), undefined);
  await refreshRejectedPlateArchive(c, { state: "Completed", maximumSequence: 2 }, { scope: "all" });
  updateRejectedPlateFeeds(c, [outside, match]);
  for (const key of keys) assert.deepEqual(c.getQueryData(key), [fresh]);
  assert.deepEqual(c.getQueryData(normal), [event(2)]);
  c.clear();
});

test("rejected plate updates use their own sequence, preserve later sightings and cannot resurrect locally deleted rows", async () => {
  const client = new QueryClient();
  const current = ["rejected-plates", 25, undefined];
  const older = ["rejected-plates", 51, 10];
  const normal = ["events", detectionPanelQuery("processing"), 25];
  const rejected = event(20, "RejectedPlate", { source: { sightingCount: 1 }, artifacts: [] });
  const polled = { ...rejected, source: { sightingCount: 4, lastSeenAtUtc: "2026-03-01T10:00:00Z" } };
  const normalEvent = event(20);
  client.setQueryData(normal, [normalEvent]);
  client.setQueryData(["event", rejected.eventId], normalEvent);
  client.setQueryData(current, [polled]);
  client.setQueryData(older, []);
  client.setQueryData(["rejected-plate", rejected.eventId], polled);
  const withPhotos = { ...rejected, artifacts: [{ artifactId: "crop" }, { artifactId: "frame" }] };
  updateRejectedPlateFeeds(client, [withPhotos]);
  assert.deepEqual(client.getQueryData(current), [{ ...withPhotos, source: polled.source }]);
  assert.deepEqual(client.getQueryData(["rejected-plate", rejected.eventId]), { ...withPhotos, source: polled.source });
  assert.deepEqual(client.getQueryData(normal), [normalEvent]);
  assert.deepEqual(client.getQueryData(["event", rejected.eventId]), normalEvent);
  assert.deepEqual(client.getQueryData(older), []);
  await removeDeletedRejectedPlate(client, rejected.eventId);
  updateRejectedPlateFeeds(client, [withPhotos]);
  assert.deepEqual(client.getQueryData(current), []);
  assert.equal(client.getQueryData(["rejected-plate", rejected.eventId]), undefined);
  assert.deepEqual(client.getQueryData(normal), [normalEvent]);
  assert.equal(detectionPanelQuery("rejected"), "&recordKind=RejectedPlate");
  client.clear();
});

test("image completion updates the same card and detail even when REST or replay returns the earlier envelope", () => {
  const client = new QueryClient();
  const record = event(36, "Detection", { artifacts: [] });
  const update = { eventId: record.eventId, sequence: record.sequence, artifacts: [{ artifactId: "crop" }] };
  const recent = event(37);
  const panel = ["events", detectionPanelQuery("processing"), detectionPanelLimit];
  const filtered = ["events", "&taskId=4", 500];
  client.setQueryData(panel, [recent, record]);
  client.setQueryData(filtered, [record]);
  client.setQueryData(["event", record.eventId], record);
  client.setQueryData(["event", String(record.sequence)], record);
  updateHistoryArtifacts(client, [update, update]);
  const complete = { ...record, artifacts: update.artifacts };
  assert.deepEqual(client.getQueryData(panel), [recent, complete]);
  assert.deepEqual(client.getQueryData(filtered), [complete]);
  assert.deepEqual(client.getQueryData(["event", "36"]), complete);
  assert.deepEqual(client.getQueryData(["event", "event-36"]), complete);
  assert.deepEqual(mergeDetectionEvents([complete], [record], 25), [complete]);
  assert.deepEqual(withHistoryArtifacts(client, record), complete);
  assert.deepEqual(withHistoryArtifacts(client, { ...record, sequence: 99 }).artifacts, []);
  client.clear();
});

test("an image completion preceding a pending first fetch or live batch never creates or resurrects a record", async () => {
  const client = new QueryClient();
  const record = event(7, "Detection", { artifacts: [] });
  const update = { eventId: record.eventId, sequence: 7, artifacts: [{ artifactId: "frame" }] };
  const key = ["events", detectionPanelQuery("processing"), detectionPanelLimit];
  client.setQueryData(key, []);
  updateHistoryArtifacts(client, [update]);
  assert.deepEqual(client.getQueryData(key), []);
  assert.equal(client.getQueryData(["event", record.eventId]), undefined);
  const enriched = withHistoryArtifacts(client, record);
  updateDetectionPanelFeeds(client, [enriched]);
  assert.deepEqual(client.getQueryData(key), [{ ...record, artifacts: update.artifacts }]);
  await refreshHistoryAfterDeletion(client);
  assert.equal(withHistoryArtifacts(client, record), record);
  client.clear();
});

test("scenario image completion replaces partial artifacts on the original card without changing its order or sighting count", () => {
  const client = new QueryClient();
  const plate = { artifactId: "plate" }, face = { artifactId: "face" };
  const scenario = event(8, "Scenario", { artifacts: [plate], source: { sightingCount: 3 } });
  const key = ["events", detectionPanelQuery("scenario"), detectionPanelLimit];
  const newer = event(9, "Scenario");
  client.setQueryData(key, [newer, scenario]);
  updateHistoryArtifacts(client, [{ eventId: scenario.eventId, sequence: 8, artifacts: [plate, face] }]);
  const complete = { ...scenario, artifacts: [plate, face] };
  assert.deepEqual(client.getQueryData(key), [newer, complete]);
  assert.deepEqual(withHistoryArtifacts(client, scenario), complete);
  assert.deepEqual(mergeDetectionEvents([complete], [scenario], 25), [complete]);
  client.clear();
});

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
