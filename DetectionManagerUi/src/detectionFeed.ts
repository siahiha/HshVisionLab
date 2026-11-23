import type { DetectionEvent } from "./types";
import type { QueryClient } from "@tanstack/react-query";

export const detectionPanelKinds = { scenario: "Scenario", processing: "Detection" } as const;
export type DetectionPanelMode = keyof typeof detectionPanelKinds;
export const detectionPanelLimit = 25;
export const detectionPanelQuery = (mode: DetectionPanelMode) => `&recordKind=${detectionPanelKinds[mode]}`;

export async function refreshHistoryAfterDeletion(client: QueryClient) {
  // Clear both kinds: deleting processing also removes dependent scenarios.
  // Cancel older reads before clearing so they cannot restore deleted rows.
  await client.cancelQueries({ queryKey: ["events"] });
  await client.cancelQueries({ queryKey: ["event"] });
  client.setQueriesData<DetectionEvent[]>({ queryKey: ["events"] }, () => []);
  client.removeQueries({ queryKey: ["event"] });
  // Deletion has already succeeded. A slow/offline refresh must not keep the
  // mutation pending and disable history controls indefinitely.
  void client.invalidateQueries({ queryKey: ["events"] });
  void client.invalidateQueries({ queryKey: ["invocation-logs"] });
}

export function updateDetectionPanelFeeds(client: QueryClient, batch: readonly DetectionEvent[]) {
  // Updating existing queries avoids creating or fetching an inactive mode.
  for (const mode of Object.keys(detectionPanelKinds) as DetectionPanelMode[]) {
    client.setQueriesData<DetectionEvent[]>({
      queryKey: ["events", detectionPanelQuery(mode), detectionPanelLimit], exact: true,
    }, old => mergeDetectionEvents(old ?? [], batch, detectionPanelLimit, detectionPanelKinds[mode]));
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
    for (const item of batch) {
      if (!kind || item.recordKind?.toLowerCase() === kind) merged.set(item.eventId, item);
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
