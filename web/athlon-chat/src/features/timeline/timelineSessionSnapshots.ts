import type { TimelineEntry } from "../../protocol/types";

export interface SessionSnapshot {
  revision: string;
  entries: Map<string, TimelineEntry>;
  liveTurn: number;
  liveContentOrdinal: number;
  maxSeq: number;
  scrollTop: number;
}

/** Matches Alma `maxLiveThreads`: recently visited sessions keep a live timeline. */
export const MAX_SESSION_SNAPSHOTS = 12;

export function rememberSessionSnapshot(
  snapshots: Map<string, SessionSnapshot>,
  sessionId: string,
  snapshot: SessionSnapshot
): void {
  if (snapshots.has(sessionId)) {
    snapshots.delete(sessionId);
  }
  snapshots.set(sessionId, snapshot);
  while (snapshots.size > MAX_SESSION_SNAPSHOTS) {
    const oldestKey = snapshots.keys().next().value;
    if (oldestKey !== undefined) {
      snapshots.delete(oldestKey);
    }
  }
}

export function takeSessionSnapshot(
  snapshots: Map<string, SessionSnapshot>,
  sessionId: string
): SessionSnapshot | undefined {
  const snap = snapshots.get(sessionId);
  if (!snap) {
    return undefined;
  }
  snapshots.delete(sessionId);
  snapshots.set(sessionId, snap);
  return snap;
}

/**
 * Paint-first restore omits `revision` and accepts any cached snapshot.
 * Authoritative replay still requires the stored revision to match.
 */
export function snapshotMatchesRevision(snap: SessionSnapshot, revision?: string): boolean {
  if (!revision) {
    return true;
  }
  return snap.revision === revision;
}
