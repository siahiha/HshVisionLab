import type { DetectionEvent } from "./types";
import type { RejectedPlateDeletionRequest, EventDeletionStatus } from "./api";
import type { QueryClient } from "@tanstack/react-query";

export const detectionPanelKinds = { scenario: "Scenario", processing: "Detection" } as const;
export type DetectionPanelMode = keyof typeof detectionPanelKinds | "rejected";
export const detectionPanelLimit = 25;
export const detectionPanelQuery = (mode: DetectionPanelMode) => `&recordKind=${mode === "rejected" ? "RejectedPlate" : detectionPanelKinds[mode]}`;

export type HistoryArtifacts = Pick<DetectionEvent, "eventId" | "sequence" | "artifacts">;

// Keep recent completions for REST reads and live batches that began before
// the images were available. Once the write completes, new REST reads include them.
const recentArtifacts = new WeakMap<QueryClient, Map<string, HistoryArtifacts>>();
const artifactUpdateLimit = 256;

export function withHistoryArtifacts(client: QueryClient, item: DetectionEvent): DetectionEvent {
  const update = recentArtifacts.get(client)?.get(item.eventId);
  return update?.sequence === item.sequence && update.artifacts.length > (item.artifacts?.length ?? 0)
    ? { ...item, artifacts: update.artifacts } : item;
}

export function updateHistoryArtifacts(client: QueryClient, updates: readonly HistoryArtifacts[]) {
  if (!updates.length) return;
  const latest = new Map(updates.map(update => [update.eventId, update]));
  const recent = recentArtifacts.get(client) ?? new Map<string, HistoryArtifacts>();
  recentArtifacts.set(client, recent);
  for (const [id, update] of latest) {
    recent.delete(id);
    recent.set(id, update);
    if (recent.size > artifactUpdateLimit) recent.delete(recent.keys().next().value!);
  }
  const patch = (item: DetectionEvent) => {
    const update = latest.get(item.eventId);
    return update?.sequence === item.sequence ? { ...item, artifacts: update.artifacts } : item;
  };
  for (const [key, items] of client.getQueriesData<DetectionEvent[]>({ queryKey: ["events"] })) {
    if (items?.some(item => latest.get(item.eventId)?.sequence === item.sequence)) client.setQueryData(key, items.map(patch));
  }
  // Detail URLs accept either an event ID or its sequence.
  for (const [key, item] of client.getQueriesData<DetectionEvent>({ queryKey: ["event"] })) {
    if (item && latest.get(item.eventId)?.sequence === item.sequence) client.setQueryData(key, patch(item));
  }
}

export async function refreshHistoryAfterDeletion(client: QueryClient) {
  // Clear both kinds: deleting processing also removes dependent scenarios.
  // Cancel older reads before clearing so they cannot restore deleted rows.
  await client.cancelQueries({ queryKey: ["events"] });
  await client.cancelQueries({ queryKey: ["event"] });
  recentArtifacts.delete(client);
  client.setQueriesData<DetectionEvent[]>({ queryKey: ["events"] }, () => []);
  client.removeQueries({ queryKey: ["event"] });
  // Deletion has already succeeded. A slow/offline refresh must not keep the
  // mutation pending and disable history controls indefinitely.
  void client.invalidateQueries({ queryKey: ["events"] });
  void client.invalidateQueries({ queryKey: ["invocation-logs"] });
}

export function updateDetectionPanelFeeds(client: QueryClient, batch: readonly DetectionEvent[]) {
  // Updating existing queries avoids creating or fetching an inactive mode.
  for (const mode of Object.keys(detectionPanelKinds) as (keyof typeof detectionPanelKinds)[]) {
    client.setQueriesData<DetectionEvent[]>({
      queryKey: ["events", detectionPanelQuery(mode), detectionPanelLimit], exact: true,
    }, old => mergeDetectionEvents(old ?? [], batch, detectionPanelLimit, detectionPanelKinds[mode]));
  }
}

// Rejected plate IDs and sequences belong to an independent table and cursor.
const deletedRejectedPlates = new WeakMap<QueryClient, Set<string>>();
type DeletedRange = { maximum: number; from: number; to: number };
const deletedRejectedRanges = new WeakMap<QueryClient, DeletedRange[]>();

function inDeletedRange(item: DetectionEvent, range: DeletedRange) {
  const time = Date.parse(item.occurredAtUtc);
  return item.sequence <= range.maximum && time >= range.from && time <= range.to;
}

export async function refreshRejectedPlateArchive(client: QueryClient, status: EventDeletionStatus, selection: RejectedPlateDeletionRequest) {
  await Promise.all([client.cancelQueries({ queryKey: ["rejected-plates"] }), client.cancelQueries({ queryKey: ["rejected-plate"] })]);
  // Only a completed operation establishes exactly which rows were removed.
  // The sequence cutoff keeps observations captured during deletion visible.
  if (status.state === "Completed" && status.maximumSequence != null) {
    const range = { maximum: status.maximumSequence, from: selection.scope === "range" ? Date.parse(selection.fromUtc) : -Infinity,
      to: selection.scope === "range" ? Date.parse(selection.toUtc) : Infinity };
    const ranges = (deletedRejectedRanges.get(client) ?? []).filter(old =>
      old.maximum > range.maximum || old.from < range.from || old.to > range.to);
    deletedRejectedRanges.set(client, [...ranges.slice(-63), range]);
    client.setQueriesData<DetectionEvent[]>({ queryKey: ["rejected-plates"] }, rows => rows?.filter(item => !inDeletedRange(item, range)));
    for (const [key, item] of client.getQueriesData<DetectionEvent>({ queryKey: ["rejected-plate"] })) {
      if (item && inDeletedRange(item, range)) client.removeQueries({ queryKey: key, exact: true });
    }
  }
  void client.invalidateQueries({ queryKey: ["rejected-plates"] });
  void client.invalidateQueries({ queryKey: ["rejected-plate"] });
}

export async function removeDeletedRejectedPlate(client: QueryClient, id: string) {
  const deleted = deletedRejectedPlates.get(client) ?? new Set<string>();
  deleted.add(id);
  if (deleted.size > 256) deleted.delete(deleted.values().next().value!);
  deletedRejectedPlates.set(client, deleted);
  await Promise.all([client.cancelQueries({ queryKey: ["rejected-plates"] }), client.cancelQueries({ queryKey: ["rejected-plate", id] })]);
  client.setQueriesData<DetectionEvent[]>({ queryKey: ["rejected-plates"] }, old => old?.filter(item => item.eventId !== id));
  client.removeQueries({ queryKey: ["rejected-plate", id] });
  void client.invalidateQueries({ queryKey: ["rejected-plates"] });
}

export function updateRejectedPlateFeeds(client: QueryClient, batch: readonly DetectionEvent[]) {
  if (!batch.length) return;
  const deleted = deletedRejectedPlates.get(client);
  const ranges = deletedRejectedRanges.get(client);
  if (deleted || ranges) batch = batch.filter(item => !deleted?.has(item.eventId) && !ranges?.some(range => inDeletedRange(item, range)));
  for (const [key, items] of client.getQueriesData<DetectionEvent[]>({ queryKey: ["rejected-plates"] })) {
    const before = key[2];
    const applicable = typeof before === "number" ? batch.filter(item => item.sequence < before) : batch;
    if (applicable.length) client.setQueryData(key, mergeDetectionEvents(items ?? [], applicable, Number(key[1]), "RejectedPlate"));
  }
  for (const [key, cached] of client.getQueriesData<DetectionEvent>({ queryKey: ["rejected-plate"] })) {
    const updates = batch.filter(item => item.eventId === key[1]);
    if (updates.length) client.setQueryData(key, mergeDetectionEvents(cached ? [cached] : [], updates, 1, "RejectedPlate")[0]);
  }
}

// Filter before trimming: a busy processing stream must never evict scenarios
// from their own feed. Repeated sightings replace the same canonical record.
export function mergeDetectionEvents(
  current: readonly DetectionEvent[], incoming: readonly DetectionEvent[], limit: number, recordKind?: string,
): DetectionEvent[] {
  const kind = recordKind?.toLowerCase();
  const merged = new Map<string, DetectionEvent>();
  for (const batch of [current, incoming]) {
    for (let item of batch) {
      if (kind && item.recordKind?.toLowerCase() !== kind) continue;
      const previous = merged.get(item.eventId);
      if (previous && item.recordKind === "RejectedPlate") {
        const previousCount = Number(previous.source.sightingCount ?? 1), incomingCount = Number(item.source.sightingCount ?? 1);
        const previousTime = Date.parse(String(previous.source.lastSeenAtUtc ?? previous.occurredAtUtc));
        const incomingTime = Date.parse(String(item.source.lastSeenAtUtc ?? item.occurredAtUtc));
        if (previousCount > incomingCount || previousTime > incomingTime) {
          item = { ...item, source: { ...item.source, sightingCount: Math.max(previousCount, incomingCount),
            lastSeenAtUtc: previousTime > incomingTime || !Number.isFinite(incomingTime)
              ? previous.source.lastSeenAtUtc ?? previous.occurredAtUtc : item.source.lastSeenAtUtc ?? item.occurredAtUtc } };
        }
      }
      merged.set(item.eventId, previous?.sequence === item.sequence && (previous.artifacts?.length ?? 0) > (item.artifacts?.length ?? 0)
        ? { ...item, artifacts: previous.artifacts } : item);
    }
  }
  return [...merged.values()].sort((a, b) => b.sequence - a.sequence).slice(0, limit);
}

// REST is authoritative for records already cached when polling began. Only
// live additions/updates received during that request may override its snapshot.
// Merging the entire old cache forever would resurrect deleted records.
export function reconcileDetectionEvents(
  atRequestStart: readonly DetectionEvent[], current: readonly DetectionEvent[],
  incoming: readonly DetectionEvent[], limit: number, recordKind?: string,
): DetectionEvent[] {
  const previous = new Map(atRequestStart.map(item => [item.eventId, item]));
  const liveChanges = current.filter(item => previous.get(item.eventId) !== item);
  return mergeDetectionEvents(incoming, liveChanges, limit, recordKind);
}
