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
  /** Sublevel files the game's table gives to another world (another place listed by the same persistent map). */
  foreign?: string[] | null
}

/**
 * Sublevel state (`levelKey` → shown) at `time`. `firstShown` is, per level, the first time the sequence shows one
 * of its possessed actors. A level starts loaded when the earlier cuts leave it loaded, or when the sequence shows
 * its actors before its own graph loads it: the game could not show them otherwise. Possessing alone proves
 * nothing (Cut014 possesses AmbientLight02's lights only to hide them; Cut020 shows them once node 26 loads it).
 * It also starts loaded when the sequence's own graph first unloads it later on: gameplay between cuts loads levels
 * no sequence graph records (Cut004 unloads `Assets02`, yet Cut020 shows its confetti and unloads it at 71 s).
 */
export function levelStateAt(data: StoryLevels, firstShown: ReadonlyMap<string, number>, time: number): Map<string, boolean> {
  const keyOf = new Map(data.levels.map((l) => [l.id, levelKey(l.path)]))
  const firstEnable = new Map<string, number>()
  const first = new Map<string, { time: number; shown: boolean }>()
  for (const t of data.toggles) {
    const key = keyOf.get(t.id)
    if (key && t.shown && !firstEnable.has(key)) firstEnable.set(key, t.time)
    if (key && !first.has(key)) first.set(key, t)
  }
  const state = new Map<string, boolean>()
  for (const [id, shown] of Object.entries(data.start)) {
    const key = keyOf.get(Number(id))
    const seen = key ? firstShown.get(key) : undefined
    const change = key ? first.get(key) : undefined
    // An unload in the opening second only sets the scene up; a later one ends something that was there.
    const unloadedLater = !!change && !change.shown && change.time > 1
    if (key) state.set(key, shown || unloadedLater || (seen !== undefined && seen < (firstEnable.get(key) ?? Infinity)))
  }
  for (const t of data.toggles) {
    if (t.time > time) break
    const key = keyOf.get(t.id)
    if (key) state.set(key, t.shown)
  }
  // Other places' levels stay out, unless the sequence itself shows one of their actors.
  for (const path of data.foreign ?? []) {
    const key = levelKey(path)
    if (!state.has(key) && !firstShown.has(key)) state.set(key, false)
  }
  return state
}
