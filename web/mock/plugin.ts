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
let settings = {
  language: 'th', outputDir: 'D:/out', cacheDir: 'D:/cache', cacheBytes: 123456789,
  gameDir: 'D:/Mock', autoProcessOnLaunch: true, autoExtractAllOnLaunch: false, maxConcurrency: 4, audioDecoder: 'C:/Tools/vgmstream-cli.exe',
  blenderPath: '', unrealEnginePath: '', unrealProjectPath: '',
}
let pipelineState: string = 'PARTIAL_COMPLETED'
const mockKnown = [
  { id: 'k1', containerName: 'pakchunk1000-ChineseChapter000-WindowsClient', packagePath: '/Game/ArtRes/ScenarioRes/ZH/Chapter000/Act001/Sec001/Cut005/Munin/PlotLip/DT_C_C_30092_PlotLip', normalizedPath: '/game/artres/scenariores/zh/chapter000/act001/sec001/cut005/munin/plotlip/dt_c_c_30092_plotlip', assetName: 'DT_C_C_30092_PlotLip', folderPrefix: '/Game/ArtRes/ScenarioRes/ZH/Chapter000/Act001/Sec001/Cut005/Munin/PlotLip', category: 'Scenario', categoryInferred: true, evidenceSource: 'locked_known_names.tsv', sourceBuild: '1.0.3', status: 'KEY_MISSING', statusReason: 'Matched package hash from TSV; payload not inspected' },
  { id: 'k2', containerName: 'pakchunk22-ArtResSeqRes-WindowsClient', packagePath: '/Game/ArtRes/SeqRes/Chapter001/LS_Demo_MainSeq', normalizedPath: '/game/artres/seqres/chapter001/ls_demo_mainseq', assetName: 'LS_Demo_MainSeq', folderPrefix: '/Game/ArtRes/SeqRes/Chapter001', category: 'Sequence', categoryInferred: true, evidenceSource: 'locked_known_names.tsv', sourceBuild: '1.0.3', status: 'KNOWN_PATH_ONLY', statusReason: 'Matched package hash from TSV; payload not inspected' },
]
const mockContainers = [
  { containerName: 'pakchunk0-WindowsClient', containerPath: 'D:/Mock/SilverPalace/Content/Paks/pakchunk0-WindowsClient', packageFolder: 'Base-1.0.3', category: 'Base', fileType: 'Pak', companionFiles: ['pakchunk0-WindowsClient.pak'], fileSizeBytes: 51200000, lastModifiedUtc: '2026-12-03T00:00:00Z', fingerprint: 'fp0', keyGuid: '00000000-00000000-00000000-00000000', isEncrypted: true, keySource: 'Settings (config/settings.json)', keyStatus: 'KEY_VALIDATED', indexStatus: 'READABLE', payloadStatus: 'READABLE', extractionStatus: 'EXTRACTED_VERIFIED', packageCount: null, fileCount: 6012, knownPathCount: 0, extractedCount: 12, verifiedCount: 12, sourceBuild: '1.0.3', scannedAt: '2026-12-03T00:00:00Z', evidence: ['Authorized key validated; mounted 6012 files'], error: null },
  { containerName: 'pakchunk1000-ChineseChapter000-WindowsClient', containerPath: 'D:/Mock/SilverPalace/Content/Paks/pakchunk1000-ChineseChapter000-WindowsClient', packageFolder: 'Chapter000', category: 'Chapter000', fileType: 'UtocUcas', companionFiles: ['pakchunk1000-ChineseChapter000-WindowsClient.utoc', 'pakchunk1000-ChineseChapter000-WindowsClient.ucas'], fileSizeBytes: 24000000, lastModifiedUtc: '2026-12-03T00:00:00Z', fingerprint: 'fp1', keyGuid: '11111111-22222222-33333333-44444444', isEncrypted: true, keySource: 'None', keyStatus: 'KEY_MISSING', indexStatus: 'PARTIAL_METADATA', payloadStatus: 'LOCKED', extractionStatus: 'BLOCKED', packageCount: 42, fileCount: null, knownPathCount: 1, extractedCount: 0, verifiedCount: 0, sourceBuild: '1.0.3', scannedAt: '2026-12-03T00:00:00Z', evidence: ['Unencrypted TOC chunk header lists 42 export bundle entries', 'Encrypted with GUID 11111111-22222222-33333333-44444444; no authorized key available'], error: null },
]
const mockExtracted = [
  { sourcePath: 'Mock/Data/item.data', outputPath: 'Tables/Mock/Data/item.data.json', fullOutputPath: 'D:/out/Library/SilverPalace/1.0.3/Extracted/Tables/Mock/Data/item.data.json', category: 'Tables', format: 'json', sizeBytes: 4096, sha256: 'abc123', sourceFingerprint: '0|4096|pak0', status: 'EXTRACTED_VERIFIED', verificationReason: 'Output exists, non-empty, and parsed cleanly as JSON', extractedAt: '2026-12-04T00:00:00Z', attempts: 1, sourceContainerPath: 'D:/Mock/SilverPalace/Content/Paks/pakchunk0-WindowsClient.pak' },
]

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
  status: () => ({ ready: true, gameDir: 'D:/Mock', version: '1.0.3', pipelineState, hasMainKey: true, hasKnownIndex: true, counts: { paks: 3, utocs: 4, lockedPaks: 2, lockedUtocs: 1, files: files.length, rawCopiesBeforeDedupe: files.length + 12 } }),
  'pipeline/status': () => ({
    state: pipelineState, headlineTh: 'เสร็จแล้ว (มีบางรายการที่ยังเปิดไม่ได้ เพราะไม่มีคีย์ที่ใช้ได้)', headlineEn: 'Finished with locked items awaiting authorized keys',
    detailTh: 'เปิดได้ 1 ชุด · รอคีย์ 1 ชุด', detailEn: 'Readable: 1 · Waiting for key: 1', waitingReason: null,
    autoProcessOnLaunch: settings.autoProcessOnLaunch, autoExtractAllOnLaunch: settings.autoExtractAllOnLaunch, extractScope: 'Core',
    done: 1, total: 1, currentItem: '', bytesProcessed: 4096, containersScanned: 2, containersTotal: 2, containersReadable: 1, containersWaitingForKey: 1,
    containersMissingFile: 0, containersError: 0, knownPathsTotal: mockKnown.length, assetsDiscovered: files.length,
    assetsExtracted: mockExtracted.length, assetsVerified: mockExtracted.length, assetsFailed: 0, outputBytes: 4096, freeDiskBytes: 50e9, minimumDiskBytes: 128e6,
    gameDir: settings.gameDir, gameDirSource: 'SavedSetting', gameBuild: '1.0.3', hasMainKey: true, hasKnownIndex: true, knownIndexVersionMismatch: false,
    knownIndexWarning: null, outputFolder: 'D:/out/Library/SilverPalace/1.0.3', blockers: [], recentLogs: ['[mock] Pipeline ready'], runId: 'mock1',
    startedAt: '2026-12-04T00:00:00Z', updatedAt: '2026-12-04T00:00:00Z',
    assetsSkippedUnchanged: 0, physicalArchiveFiles: 3, lockedPakContainers: 0, lockedUtocContainers: 1,
    totalBytes: 75200000, readableBytes: 51200000, lockedBytes: 24000000, itemsPerSecond: 0, bytesPerSecond: 0,
    keyCoverage: { expectedGuidCount: 2, validatedGuidCount: 1, candidateUnverifiedGuidCount: 0, invalidKeyGuidCount: 0, missingKeyGuidCount: 1, sourceUnavailableGuidCount: 0, coveragePercent: 50, providerSuccessCount: 1, providerFailureCount: 0, isAllKeysComplete: false, completionGate: 'NOT_COMPLETE', automaticallyDiscoveredValidatedCount: 0, manuallyProvidedValidatedCount: 0, configImportedValidatedCount: 1, executableStaticValidatedCount: 0, authorizedProviderValidatedCount: 0, totalCandidatesDiscovered: 1, staticCandidatesRejectedCount: 0 },
    extractedByCategory: { Tables: 1 },
    providerReports: [{ providerId: 'settings-primary', displayName: 'Settings (config/settings.json)', kind: 'Settings', authorizationScope: 'Local config', status: 'AVAILABLE', sourceFingerprint: 'mockfp', candidatesDiscovered: 1, issuesCount: 0, message: 'OK', checkedAt: '2026-12-04T00:00:00Z', origin: 'CONFIG_IMPORTED' }],
    keyDiscoveryRefreshed: true, keyDiscoveryReason: 'Initial mock scan',
    fileAccounting: { discoveredUniqueFiles: files.length, rawFileCopiesBeforeDedupe: files.length + 12, duplicatePatchOverrides: 12, indexedKnownPaths: mockKnown.length, indexedKnownReadable: 0, indexedKnownLocked: mockKnown.length, eligibleCoreFiles: 4, eligibleFullFiles: files.length, queuedLastRun: 4, extractedTotal: mockExtracted.length, verifiedTotal: mockExtracted.length, extractedUnverifiedTotal: 0, failedTotal: 0, pendingFullNonCoreFiles: files.length - 4, lockedContainers: 1, lockedBytes: 24000000, rawBinaryOnlyFiles: 6000, extensionCounts: { data: 2, proto: 2, bin: 6000 }, reconciliationNote: 'Mock accounting reconciliation' },
  }),
  'pipeline/start': () => { pipelineState = 'PARTIAL_COMPLETED'; return routes['pipeline/status'](new URLSearchParams(), {}, 'GET') },
  'pipeline/pause': () => { pipelineState = 'PAUSED'; return routes['pipeline/status'](new URLSearchParams(), {}, 'GET') },
  'pipeline/resume': () => { pipelineState = 'PARTIAL_COMPLETED'; return routes['pipeline/status'](new URLSearchParams(), {}, 'GET') },
  'pipeline/cancel': () => { pipelineState = 'CANCELLED'; return routes['pipeline/status'](new URLSearchParams(), {}, 'GET') },
  'pipeline/retry': () => routes['pipeline/status'](new URLSearchParams(), {}, 'GET'),
  'pipeline/history': () => [],
  'pipeline/logs': () => ['[mock] Pipeline ready'],
  'pipeline/report': () => ({ jsonPath: 'D:/out/Library/SilverPalace/1.0.3/Reports/diagnostic_report.json', markdownPath: 'D:/out/Library/SilverPalace/1.0.3/Reports/diagnostic_report.md' }),
  'system/pick-folder': () => ({ path: 'D:/Mock' }),
  'system/pick-file': () => ({ path: 'D:/Mock/locked_known_names.tsv' }),
  'system/detect-game': () => ({ candidates: [{ path: 'D:/Mock', source: 'Mock', version: '1.0.3', valid: true }], current: settings.gameDir }),
  'system/clear-library': () => ({ freedBytes: 4096 }),
  reveal: () => ({ shown: true }),
  'known-assets/meta': () => ({
    loaded: true,
    metadata: { sourceFilename: 'locked_known_names.tsv', sourcePath: 'D:/Mock/locked_known_names.tsv', fileSha256: 'mocksha', sourceBuild: '1.0.3', reportDate: '2026-12-03', importedAt: '2026-12-04T00:00:00Z', totalRows: mockKnown.length, validRows: mockKnown.length, uniqueContainers: 2, uniquePackagePaths: mockKnown.length, duplicateRows: 0, invalidRows: 0, invalidRowSamples: [], versionMismatch: false, liveGameBuild: '1.0.3', mismatchWarning: null },
    facets: { containers: [{ name: 'pakchunk1000-ChineseChapter000-WindowsClient', count: 1 }, { name: 'pakchunk22-ArtResSeqRes-WindowsClient', count: 1 }], categories: [{ name: 'Scenario', count: 1 }, { name: 'Sequence', count: 1 }], statuses: [{ status: 'KEY_MISSING', count: 1 }, { status: 'KNOWN_PATH_ONLY', count: 1 }] },
  }),
  'known-assets': (q) => ({ loaded: true, ...page(mockKnown.filter((k) => (!q.get('category') || k.category === q.get('category')) && (!q.get('container') || k.containerName === q.get('container')) && (!q.get('status') || k.status === q.get('status'))), q, (k) => `${k.packagePath} ${k.containerName}`), metadata: (routes['known-assets/meta'](new URLSearchParams(), {}, 'GET') as any).metadata, facets: (routes['known-assets/meta'](new URLSearchParams(), {}, 'GET') as any).facets }),
  'known-assets/analyze': () => ({ canImport: true, fatalError: null, metadata: (routes['known-assets/meta'](new URLSearchParams(), {}, 'GET') as any).metadata, hasExistingIndex: true, existingSourceBuild: '1.0.3', existingRecordCount: mockKnown.length, requiresConfirmation: false }),
  'known-assets/import': () => routes['known-assets/analyze'](new URLSearchParams(), {}, 'POST'),
  containers: (q) => ({ summary: { totalContainers: 2, readableContainers: 1, waitingForKeyContainers: 1, lockedPakContainers: 0, lockedUtocContainers: 1, missingFileContainers: 0, errorContainers: 0, totalBytes: 75200000, readableBytes: 51200000, lockedBytes: 24000000, knownIndexUniqueContainers: 2, knownIndexTotalPaths: 2, gameBuild: '1.0.3', scannedAt: '2026-12-04T00:00:00Z' }, ...page(mockContainers, q, (c) => `${c.containerName} ${c.keyGuid ?? ''}`) }),
  keys: () => ({
    mappings: [{ guid: '00000000000000000000000000000000', formattedGuid: '00000000-00000000-00000000-00000000', sourceName: 'Settings (config/settings.json)', status: 'KEY_VALIDATED', statusReason: 'Validated against container header', containerNames: ['pakchunk0-WindowsClient'], addedAt: null, removable: false, candidateSourceCount: 1, sourceNames: ['Settings (config/settings.json)'], validationEvidence: 'TestAesKey passed', hasConflict: false, origin: 'CONFIG_IMPORTED', validationState: 'CONFIG_IMPORTED' }],
    issues: [],
    coverage: { expectedGuidCount: 2, validatedGuidCount: 1, candidateUnverifiedGuidCount: 0, invalidKeyGuidCount: 0, missingKeyGuidCount: 1, sourceUnavailableGuidCount: 0, coveragePercent: 50, providerSuccessCount: 1, providerFailureCount: 0, isAllKeysComplete: false, completionGate: 'NOT_COMPLETE', automaticallyDiscoveredValidatedCount: 0, manuallyProvidedValidatedCount: 0, configImportedValidatedCount: 1, executableStaticValidatedCount: 0, authorizedProviderValidatedCount: 0, totalCandidatesDiscovered: 1, staticCandidatesRejectedCount: 0 },
    providers: [],
    executableInspections: [{ fileName: 'MockShipping.exe', fileSizeBytes: 1024000, executableFingerprint: 'mockfp0', timeStampUtc: null, sectionCount: 4, packedOrProtectedSections: [], maxCodeEntropy: 6.4, patternMatches: 0, uniqueCandidatesCount: 0, isPackedOrProtected: false, verdict: 'Mock PE analysis' }],
    missingGuids: [{ guid: '11111111222222223333333344444444', formattedGuid: '11111111-22222222-33333333-44444444', status: 'KEY_MISSING', validationState: 'KEY_MISSING', totalBytes: 24000000, totalKnownPaths: 1, containers: [{ containerName: 'pakchunk1000-ChineseChapter000-WindowsClient', fileType: 'UtocUcas', packageFolder: 'Chapter000', fileSizeBytes: 24000000, keyStatus: 'KEY_MISSING', indexStatus: 'PARTIAL_METADATA', knownPathCount: 1, packageCount: 42 }] }],
  }),
  'asset/provenance': (q) => ({
    sourcePath: q.get('path') ?? '', containerName: 'pakchunk0-WindowsClient', containerType: 'Pak', packageFolder: 'Base-1.0.3',
    keyGuid: '00000000-00000000-00000000-00000000', keyStatus: 'KEY_VALIDATED', keyOrigin: 'CONFIG_IMPORTED',
    keySource: 'Settings (config/settings.json)', validationState: 'CONFIG_IMPORTED',
    extractionStatus: 'EXTRACTED_VERIFIED', extractedOutputPath: 'Tables/Mock/Data/item.data.json', verificationReason: 'Mock verified', knownIndexStatus: null,
  }),
  'keys/preview': () => ({ canImport: true, parsedCount: 1, uniqueGuidsCount: 1, duplicateInputCount: 0, conflictCount: 0, matchingExpectedGuidsCount: 1, matchingMissingGuidsCount: 1, alreadyValidatedGuidsCount: 0, unmatchedGuidsCount: 0, currentExpectedGuidsCount: 2, currentValidatedGuidsCount: 1, projectedValidatedGuidsCount: 2, projectedMissingGuidsCount: 0, projectedCoveragePercent: 100, items: [], errors: [] }),
  'keys/import': () => ({ importedCount: 1, importedGuids: ['11111111222222223333333344444444'], errors: [] }),
  'library/extracted': (q) => ({ ...page(mockExtracted.filter((e) => (!q.get('category') || e.category === q.get('category')) && (!q.get('format') || e.format === q.get('format')) && (!q.get('status') || e.status === q.get('status'))), q, (e) => `${e.sourcePath} ${e.outputPath} ${e.sourceContainerPath ?? ''}`), verifiedCount: 1, unverifiedCount: 0, failedCount: 0, outputFolder: 'D:/out/Library/SilverPalace/1.0.3/Extracted' }),
  'library/failed': () => ({ total: 0, items: [] }),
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
  'environment/check': () => ({
    wingetAvailable: true,
    items: [
      {
        id: 'blender', name: 'Blender', status: settings.blenderPath ? 'found' : 'missing', required: false,
        foundPath: settings.blenderPath || null, source: settings.blenderPath ? 'Settings (blender_path)' : null,
        version: settings.blenderPath ? '5.3.0' : null, recommendedVersion: '5.3',
        unlocksTh: 'เรนเดอร์ภาพนิ่งคุณภาพสูง', unlocksEn: 'High-quality offline rendering',
        detail: settings.blenderPath ? `Blender 5.3.0 ready (${settings.blenderPath}).` : 'Blender 4.2+ (recommended 5.3) executable not found.',
        fix: { kind: 'winget', url: 'https://www.blender.org/download/', wingetId: 'BlenderFoundation.Blender', hintTh: 'แนะนำ Blender 5.3', hintEn: 'Recommended Blender 5.3' },
      },
      {
        id: 'vgmstream', name: 'vgmstream-cli', status: settings.audioDecoder ? 'found' : 'missing', required: false,
        foundPath: settings.audioDecoder || null, source: settings.audioDecoder ? 'Settings (audio_decoder)' : null,
        version: null, recommendedVersion: null,
        unlocksTh: 'เปิดฟังเสียงพูด เพลง และเสียงประกอบ', unlocksEn: 'Audio playback for voice, music, and SFX',
        detail: settings.audioDecoder ? `vgmstream-cli ready (${settings.audioDecoder}).` : 'vgmstream-cli.exe not found.',
        fix: { kind: 'download', url: 'https://vgmstream.org/downloads/', hintTh: 'ดาวน์โหลดไฟล์ zip แล้วนำเข้า', hintEn: 'Download zip and import' },
      },
      {
        id: 'unreal54', name: 'Unreal Engine 5.4', status: 'missing', required: false,
        foundPath: null, source: null, version: null, recommendedVersion: '5.4',
        unlocksTh: 'สำหรับผู้ใช้ขั้นสูง: เปิดฉากใน UE 5.4', unlocksEn: 'Advanced: open scenes in UE 5.4',
        detail: 'Unreal Engine 5.4 not installed.',
        fix: { kind: 'guide', url: 'https://www.unrealengine.com/en-US/download', hintTh: 'ติดตั้งผ่าน Epic Games Launcher', hintEn: 'Install via Epic Games Launcher' },
      },
      {
        id: 'renderScripts', name: 'DEDUCER Render Scripts', status: 'found', required: false,
        foundPath: 'D:/Mock/scripts', source: 'AppDirectory', version: null, recommendedVersion: null,
        unlocksTh: 'สคริปต์ Python ที่ Blender ต้องใช้', unlocksEn: 'Python scripts used by Blender',
        detail: 'Renderer scripts found.',
        fix: { kind: 'builtin' },
      },
    ],
  }),
  'environment/open-download': (_, body) => ({ opened: true, url: `https://example.invalid/${(body as { id?: string } | undefined)?.id ?? 'tool'}` }),
  'environment/install-winget': () => {
    settings.blenderPath = 'C:/Program Files/Blender Foundation/Blender 5.3/blender.exe'
    return { ok: true, exitCode: 0, output: 'Successfully installed BlenderFoundation.Blender', report: null }
  },
  'environment/import-vgmstream-zip': () => {
    settings.audioDecoder = 'D:/Mock/tools/vgmstream/vgmstream-cli.exe'
    return { ok: true, audioDecoder: settings.audioDecoder, report: null }
  },
  'cache/clear': () => {
    const freedBytes = settings.cacheBytes
    settings.cacheBytes = 0
    return { freedBytes }
  },
  'system/memory': () => ({ managedBytes: 256 * 1024 * 1024, workingSetBytes: 512 * 1024 * 1024, privateBytes: 600 * 1024 * 1024, gcCounts: [10, 3, 1] }),
  'system/trim-memory': () => ({ beforeWorkingSetBytes: 512 * 1024 * 1024, afterWorkingSetBytes: 256 * 1024 * 1024, beforeManagedBytes: 256 * 1024 * 1024, afterManagedBytes: 180 * 1024 * 1024, freedWorkingSetBytes: 256 * 1024 * 1024 }),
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
