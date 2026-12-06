import { levelKey } from './world'

/** `GET story/levels`: the dungeon sublevels a sequence's story graph loads and unloads. */
export interface StoryLevels {
  graph: string | null
  world: number
  levels: { id: number; path: string; defaultHidden: boolean }[]
  /** Earlier cuts whose changes give the state the sequence starts in. */
  before: string[]
  /** Level id → shown when the sequence starts. */
  start: Record<string, boolean>
  toggles: { time: number; id: number; shown: boolean; how: string; node: number }[]
  unresolved: number
}

/**
 * Sublevel state (`levelKey` → shown) at `time`. A level the sequence possesses actors from starts shown: the
 * game binds those actors, so the level was loaded when the cut began, whatever the earlier cuts' tables say
 * (Cut014 possesses Assets04 actors although Cut004's graph unloads it). The cut's own toggles still apply.
 */
export function levelStateAt(data: StoryLevels, possessed: ReadonlySet<string>, time: number): Map<string, boolean> {
  const keyOf = new Map(data.levels.map((l) => [l.id, levelKey(l.path)]))
  const state = new Map<string, boolean>()
  for (const [id, shown] of Object.entries(data.start)) {
    const key = keyOf.get(Number(id))
    if (key) state.set(key, shown || possessed.has(key))
  }
  for (const t of data.toggles) {
    if (t.time > time) break
    const key = keyOf.get(t.id)
    if (key) state.set(key, t.shown)
  }
  return state
}
