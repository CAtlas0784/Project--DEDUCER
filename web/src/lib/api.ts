export type Patch = { patch: number; version: string; package: string }
export type Page<T> = { total: number; items: T[] }
export type FileItem = { path: string; size: number; ext: string; patches: Patch[] }
export type Status = {
  ready: boolean; gameDir: string; version: string; error?: string
  /** True when the game folder or key is missing or wrong: the first-run screen is shown. */
  setup?: boolean
  counts: { paks: number; utocs: number; lockedPaks: number; lockedUtocs: number; files: number }
}
export type LockedPack = { name: string; package: string; category: string; bytes: number; packages: number }
export type Locked = { packs: LockedPack[]; knownNames?: Page<{ pack: string; name: string }> | null }
export type Row = Record<string, unknown>
export type TableItem = { path: string; name: string; patches: Patch[] }
export type TableData = { name: string; schema: string; columns: { name: string; type: string; repeated: boolean; comment?: string }[]; total: number; rows: Row[]; unknownFields?: number }
export type PatchInfo = { patch: number; version: string; files: { path: string; kind: 'added' | 'changed' }[] }
export type Hunk = { oldStart: number; oldCount: number; newStart: number; newCount: number; lines: { op: string; text: string }[] }
export type PatchDiff = {
  path: string; kind: 'table' | 'text' | 'binary'; from: Patch | null; to: Patch; fromSize: number; toSize: number; identical: boolean
  key?: string | null; added?: Row[] | null; removed?: Row[] | null
  changed?: { key: unknown; fields: { name: string; before: unknown; after: unknown }[] }[] | null
  hunks?: Hunk[] | null
}
export type Command = { id: number; name: string; direction: string; comment?: string; message?: string }
export type ModelItem = { path: string; name: string; kind: 'static' | 'skeletal'; size: number }
export type ProtoFile = { path: string; name: string; size: number; messages: string[] }
export type ExportResult = { written: string[]; errors: { path: string; error: string }[] }
export type PoseInfo = { model: string; name: string; saved: string }
export type PartRole = 'body' | 'face' | 'hair' | 'hat' | 'other'
export type CharacterInfo = { parts: { path: string; role: PartRole }[]; skeleton: string }
/** `timeline`: the scene this clip plays in and where, when it is part of one. */
export type AnimItem = { path: string; name: string; duration: number; frames: number; additive: 'none' | 'local' | 'mesh' | boolean | null; timeline?: { scene: string; at: number } | null }
export type VideoItem = { path: string; name?: string; size?: number; encrypted?: boolean }
export type Settings = { language: 'th' | 'en'; outputDir: string; cacheDir: string; cacheBytes: number }
export type Key = { t: number; v: number | boolean; interp?: string }
export type Section = {
  start: number; end: number; anim?: string | null; model?: string | null; binding?: string | null; sequence?: string | null
  startOffset?: number | null; playRate?: number | null; channels?: Record<string, Key[]> | null
}
export type Track = { id: string; binding?: string | null; type: string; rawType: string; name: string; sections: Section[] }
export type Binding = { id: string; name: string; kind: 'actor' | 'camera' | 'spawnable'; model?: string | null; missing?: boolean | string | null; assemble?: boolean }
export type Sequence = {
  path: string; name: string; fps: number; start: number; end: number
  bindings: Binding[]; tracks: Track[]; missing: { path: string; reason: string }[]
}
export type AudioCue = {
  time: number; duration: number; kind: 'voice' | 'sound' | 'music'; label: string; text?: string | null
  path?: string | null; readable: boolean; approximate: boolean; how: string
  /** Repeats until the end; `after` is the path of the intro it follows. */
  loop?: boolean; after?: string | null
}
export type CueSheet = { scenario?: string | null; candidates: string[]; voice: string; voices: string[]; timing: Record<string, number>; cues: AudioCue[] }
export type AudioMedia = { path: string; name: string; readable: boolean }
export type AudioEventItem = { path: string; name: string; group: string; duration: number; media: AudioMedia[] }
export type VoiceLine = { plotId: number; scenario: string; variant: string; files: Record<string, string | null> }
export type PoseData = {
  version: 1
  /** s scales the bone with its children, l only its own surface, len its length. */
  bones: Record<string, { t?: number[]; r?: number[]; s?: number[]; l?: number[]; len?: number }>
  /** Size of the whole model. */
  size?: number
  /** Hidden parts and pieces. Absent in older poses. */
  hidden?: string[]
  morphs: Record<string, number>
}

export class ApiError extends Error {
  status: number
  body: Record<string, unknown>
  constructor(status: number, body: Record<string, unknown>) {
    super(typeof body.error === 'string' ? body.error : `HTTP ${status}`)
    this.status = status
    this.body = body
  }
}

export type Params = Record<string, string | number | undefined | null>

export function url(route: string, params: Params = {}) {
  const result = new URL(`api/${route}`, document.baseURI)
  result.hash = ''
  for (const [key, value] of Object.entries(params))
    if (value !== undefined && value !== null && value !== '') result.searchParams.set(key, String(value))
  return result.href
}

export async function request(route: string, params?: Params, init?: RequestInit) {
  const response = await fetch(url(route, params), init)
  if (response.ok) return response
  throw new ApiError(response.status, await response.json().catch(() => ({})))
}

export async function get<T>(route: string, params?: Params, signal?: AbortSignal): Promise<T> {
  return (await request(route, params, { signal })).json()
}

export async function send<T>(method: string, route: string, body?: unknown, params?: Params): Promise<T> {
  const response = await request(route, params, {
    method,
    headers: body === undefined ? undefined : { 'content-type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body),
  })
  const text = await response.text()
  return (text ? JSON.parse(text) : undefined) as T
}

export async function getBinary(route: string, params?: Params, signal?: AbortSignal) {
  return (await request(route, params, { signal })).arrayBuffer()
}

/** The contract leaves some routes as "list"; accept a bare array or a page. */
export const asPage = <T,>(value: T[] | Page<T>): Page<T> =>
  Array.isArray(value) ? { total: value.length, items: value } : { total: value.total ?? value.items?.length ?? 0, items: value.items ?? [] }
export const asList = <T,>(value: T[] | Page<T>): T[] => asPage(value).items
