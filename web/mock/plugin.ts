import { existsSync, readFileSync } from 'node:fs'
import type { ServerResponse } from 'node:http'
import type { Plugin } from 'vite'
import { clipPath, clips, danm, models } from './rig.ts'
import { sequences } from './sequences.ts'
import { dtex, png, textures } from './textures.ts'

class Failure extends Error {
  status: number
  extra: object
  constructor(status: number, message: string, extra: object = {}) {
    super(message)
    this.status = status
    this.extra = extra
  }
}
class Binary {
  data: Buffer
  type: string
  constructor(data: Buffer, type = 'application/octet-stream') {
    this.data = data
    this.type = type
  }
}

const base = { patch: 0, version: '1.0.0', package: 'Base-001' }
const patch = (n: number) => ({ patch: n, version: `1.0.${n}`, package: `Patch-1.0.${n}-001` })
const name = (path: string) => path.slice(path.lastIndexOf('/') + 1).replace(/\.[^.]*$/, '')
function found<T>(value: T | null | undefined, what: string | null): T {
  if (value === null || value === undefined) throw new Failure(404, `not found: ${what}`)
  return value
}

const files = [
  ...Object.keys(models), ...Object.keys(textures).map((t) => `Mock/Textures/${t}.uasset`), ...Object.keys(clips).map(clipPath), ...Object.keys(sequences),
  ...['Data/item.data', 'Data/text_th.data', 'Config/game.ini', 'Config/readme.json', 'Proto/cmd_id.proto', 'Proto/login.proto', 'Movie/intro.usm', 'Movie/locked.usm'].map((f) => `Mock/${f}`),
  ...Array.from({ length: 6000 }, (_, i) => `Mock/Filler/Folder${i % 40}/asset_${i}.bin`),
].map((path, i) => ({ path, size: ((i * 7919) % 900000) + 100, ext: path.slice(path.lastIndexOf('.') + 1), patches: i % 5 === 0 ? [base, patch(2), patch(3)] : [base] }))

const tables = [
  { path: 'Mock/Data/item.data', name: 'item', patches: [base, patch(2)] },
  ...Array.from({ length: 300 }, (_, i) => ({ path: `Mock/Data/table_${i}.data`, name: `table_${i}`, patches: [base] })),
]
type Column = { name: string; type: string; repeated: boolean }
const column = (n: string, type = 'int32', repeated = false): Column => ({ name: n, type, repeated })
const columns = [column('id'), column('title', 'string'), column('tags', 'string', true), ...Array.from({ length: 40 }, (_, i) => column(`value_${i}`))]
const rows = Array.from({ length: 5000 }, (_, id) => Object.fromEntries(columns.map((c, k) => [c.name, [id, `Item ${id}`, ['a', `t${id % 7}`]][k] ?? (id * (k + 3)) % 997])))
const languages: Record<string, string> = { th: 'ข้อความ', en: 'Text', ja: 'テキスト' }
const proto = 'syntax = "proto2";\n\nmessage LoginReq {\n  optional string token = 1;\n}\n'
const commands = Array.from({ length: 400 }, (_, i) => ({ id: 1000 + i, name: i ? `CMD_DEMO_${i}` : 'CMD_LOGIN', direction: i % 2 ? 'S2C' : 'C2S', comment: `demo ${i}`, message: i ? null : 'LoginReq', match: null }))
const poses = new Map<string, { model: string; name: string; saved: string; pose: unknown }>()
let settings = { language: 'th', outputDir: 'D:/out', cacheDir: 'D:/cache', cacheBytes: 123456789 }

function page<T>(list: T[], q: URLSearchParams, text: (item: T) => string) {
  const word = q.get('q')?.toLowerCase(), hits = word ? list.filter((x) => text(x).toLowerCase().includes(word)) : list
  const offset = Number(q.get('offset') ?? 0)
  return { total: hits.length, items: hits.slice(offset, offset + Number(q.get('limit') ?? 100)) }
}
function tablePage(list: object[], q: URLSearchParams, cols: Column[], title: string) {
  const { total, items } = page(list, q, (r) => JSON.stringify(r))
  const schema = `message ${title} {\n${cols.map((c, i) => `  ${c.repeated ? 'repeated' : 'optional'} ${c.type} ${c.name} = ${i + 1};`).join('\n')}\n}`
  return { name: title, schema, columns: cols, total, rows: items, unknownFields: 0 }
}

type Handler = (q: URLSearchParams, body: any, method: string) => unknown
const routes: Record<string, Handler> = {
  status: () => ({ ready: true, gameDir: 'D:/Mock', version: '1.0.3', counts: { paks: 3, utocs: 4, lockedPaks: 2, lockedUtocs: 1, files: files.length } }),
  files: (q) => page(files.filter((f) => (!q.get('ext') || f.ext === q.get('ext')) && f.path.startsWith(q.get('dir') ?? '')
    && (!q.get('patch') || f.patches.some((p) => p.patch === Number(q.get('patch'))))), q, (f) => f.path),
  locked: (q) => ({
    packs: Array.from({ length: 120 }, (_, i) => ({ name: `pack_${i}.pak`, package: `Locked-${i % 4}`, category: ['Audio', 'Level', 'Character'][i % 3], bytes: (i + 1) * 9e6, packages: i % 3 ? i : 0 }))
      .filter((p) => p.name.includes(q.get('q') ?? '')),
    knownNames: { total: 2, items: [{ pack: 'pack_1', name: 'Mock/Known/One' }, { pack: 'pack_2', name: 'Mock/Known/Two' }] },
  }),
  raw: (q) => {
    const ext = q.get('path')!.split('.').at(-1)
    const text = { ini: '[Demo]\nName=Mock\nSpeed=2\n', json: '{"demo":true,"list":[1,2,3]}', proto }[ext!]
    return new Binary(text ? Buffer.from(text) : Buffer.from(Array.from({ length: 600 }, (_, i) => (i * 37) & 255)))
  },
  export: (_, body) => ({ written: (body.paths as string[]).map((p) => `D:/out/${body.kind}/${p}`), errors: [] }),
  tables: (q) => page(tables, q, (t) => t.path),
  table: (q) => tablePage(rows, q, columns, name(q.get('path')!)),
  text: (q) => {
    const word = found(languages[q.get('lang') ?? ''], `language ${q.get('lang')}`)
    return tablePage(Array.from({ length: 3000 }, (_, i) => ({ id: i, text: `${word} ${i}` })), q, [column('id'), column('text', 'string')], 'text')
  },
  'text/languages': () => Object.keys(languages).map((lang) => ({ lang, path: `Mock/Data/text_${lang}.data` })),
  patches: () => [2, 3].map((p) => ({ patch: p, version: `1.0.${p}`, files: [
    { path: 'Mock/Data/item.data', kind: 'changed' }, { path: 'Mock/Config/game.ini', kind: 'changed' },
    ...Array.from({ length: 500 }, (_, i) => ({ path: `Mock/New/file_${p}_${i}.bin`, kind: 'added' }))] })),
  patchdiff: (q) => {
    const path = q.get('path')!
    const head = { path, kind: 'binary', from: base as object | null, to: patch(Number(q.get('patch'))), fromSize: 100, toSize: 140, identical: false, key: null, added: null, removed: null, changed: null, hunks: null }
    if (path.endsWith('.data')) return { ...head, kind: 'table', key: 'id', added: [rows[10], rows[11]], removed: [rows[12]],
      changed: [{ key: 3, fields: [{ name: 'title', before: 'Old', after: 'New' }, { name: 'tags', before: ['a'], after: ['a', 'b'] }] }] }
    if (path.endsWith('.ini')) return { ...head, kind: 'text', hunks: [{ oldStart: 1, oldCount: 2, newStart: 1, newCount: 2, lines: [{ op: ' ', text: '[Demo]' }, { op: '-', text: 'Speed=1' }, { op: '+', text: 'Speed=2' }] }] }
    return { ...head, from: null, fromSize: 0 }
  },
  'protocol/commands': (q) => commands.filter((c) => `${c.id} ${c.name}`.toLowerCase().includes((q.get('q') ?? '').toLowerCase())),
  'protocol/files': () => ['cmd_id', 'login'].map((n) => ({ path: `Mock/Proto/${n}.proto`, name: n, size: 90, messages: n === 'login' ? ['LoginReq'] : [] })),
  'protocol/file': () => new Binary(Buffer.from(proto), 'text/plain; charset=utf-8'),
  models: (q) => page(Object.keys(models).map((path) => ({ path, name: name(path), kind: path.includes('SM_') ? 'static' : 'skeletal', size: 4e5 }))
    .filter((m) => !q.get('kind') || m.kind === q.get('kind')), q, (m) => m.path),
  model: (q) => new Binary(found(models[q.get('path')!], q.get('path'))()),
  // The hat does not exist on purpose.
  'model/character': (q) => (q.get('path')!.includes('SK_')
    ? { parts: ['Body', 'Face', 'Hair', 'Hat'].map((n) => ({ path: `Mock/Char/SK_Demo_${n}.uasset`, role: n.toLowerCase() })), skeleton: 'Mock/Char/SKEL_Demo' }
    : { parts: [], skeleton: null }),
  texture: (q) => new Binary(found(dtex(q.get('path')!), q.get('path'))),
  'texture.png': (q) => new Binary(found(png(q.get('path')!), q.get('path')), 'image/png'),
  anims: (q) => (q.get('model')?.includes('SK_') ? page([
    ...Object.entries(clips).map(([n, c]) => ({ path: clipPath(n), name: n, duration: c.duration, frames: c.frames, additive: c.additive })),
    ...Array.from({ length: 800 }, (_, i) => ({ path: clipPath(`AN_Missing_${i}`), name: `AN_Missing_${i}`, duration: 1, frames: 30, additive: 'none' })),
  ], q, (a) => a.name) : { total: 0, items: [] }),
  anim: (q) => new Binary(found(danm(name(q.get('path')!)), q.get('path'))),
  sequences: (q) => page(Object.values(sequences).map((s) => ({ path: s.path, name: s.name })), q, (s) => s.name),
  // Every mock sequence is a scene the game plays; the first one has a voice line.
  timelines: (q) => ({
    ready: true, lockedScenes: 1, groups: [{ name: 'Chapter000', scenes: Object.keys(sequences).length, all: Object.keys(sequences).length }],
    ...page(Object.values(sequences).map((s, i) => ({ path: s.path, name: s.name, group: 'Chapter000', role: 'scene', hero: false,
      sound: { voice: i === 0 ? 1 : 0, sound: 0, music: 0, locked: 0 } }))
      .filter((s) => !q.get('role') || s.role === q.get('role')).filter((s) => q.get('sound') !== 'voice' || s.sound.voice > 0), q, (s) => s.name),
  }),
  sequence: (q) => found(sequences[q.get('path')!], q.get('path')),
  videos: () => ['intro', 'locked'].map((n) => ({ path: `Mock/Movie/${n}.usm`, name: n, size: 5e6 })),
  video: (q) => {
    if (q.get('path')!.includes('locked')) throw new Failure(422, 'the video frames look encrypted', { encrypted: true })
    const file = new URL('demo.webm', import.meta.url)
    if (!existsSync(file)) throw new Failure(404, 'mock/demo.webm is missing')
    return new Binary(readFileSync(file), 'video/webm')
  },
  settings: (_, body, method) => (method === 'PUT' ? (settings = { ...settings, ...body }) : settings),
  'cache/clear': () => {
    const freedBytes = settings.cacheBytes
    settings.cacheBytes = 0
    return { freedBytes }
  },
  poses: (q, body, method) => {
    const model = q.get('model') ?? '', n = q.get('name'), key = `${model}|${n}`
    if (method === 'PUT') {
      const saved = new Date().toISOString()
      poses.set(key, { model, name: n!, saved, pose: body })
      return { model, name: n, saved }
    }
    if (method === 'DELETE') return { deleted: poses.delete(key) }
    if (n) return found(poses.get(key), n).pose
    return [...poses.values()].filter((p) => !model || p.model === model).map(({ pose: _, ...info }) => info)
  },
}

function reply(res: ServerResponse, status: number, value: unknown, range?: string) {
  if (!(value instanceof Binary)) {
    res.writeHead(status, { 'content-type': 'application/json; charset=utf-8' })
    res.end(JSON.stringify(value))
    return
  }
  const { data, type } = value, m = /^bytes=(\d+)-(\d*)/.exec(range ?? '')
  const start = m ? Number(m[1]) : 0, end = m?.[2] ? Math.min(data.length - 1, Number(m[2])) : data.length - 1
  res.writeHead(m ? 206 : status, {
    'content-type': type, 'content-length': end - start + 1, 'accept-ranges': 'bytes',
    ...(m && { 'content-range': `bytes ${start}-${end}/${data.length}` }),
  })
  res.end(data.subarray(start, end + 1))
}

export const mockApi = (): Plugin => ({
  name: 'mock-api',
  configureServer(server) {
    server.middlewares.use('/api', (req, res) => {
      const chunks: Buffer[] = []
      req.on('data', (c: Buffer) => chunks.push(c))
      req.on('end', () => {
        const url = new URL(req.url!, 'http://mock'), route = url.pathname.slice(1), text = Buffer.concat(chunks).toString()
        try {
          reply(res, 200, found(routes[route], `route ${route}`)(url.searchParams, text ? JSON.parse(text) : {}, req.method!), req.headers.range)
        } catch (e) {
          const f = e instanceof Failure ? e : new Failure(500, String(e))
          reply(res, f.status, { error: f.message, ...f.extra })
        }
      })
    })
  },
})
