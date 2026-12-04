export type Patch = { patch: number; version: string; package: string }
export type Page<T> = { total: number; items: T[] }
export type FileItem = { path: string; size: number; ext: string; patches: Patch[] }
export type Status = {
  ready: boolean; gameDir: string; version: string; error?: string | null
  pipelineState?: PipelineState; hasMainKey?: boolean; hasKnownIndex?: boolean
  counts: { paks: number; utocs: number; lockedPaks: number; lockedUtocs: number; files: number; rawCopiesBeforeDedupe?: number }
}

export type AssetAvailabilityStatus =
  | 'KNOWN_PATH_ONLY'
  | 'INDEX_READABLE'
  | 'KEY_MISSING'
  | 'INDEX_LOCKED'
  | 'PAYLOAD_READABLE'
  | 'EXTRACTED_UNVERIFIED'
  | 'EXTRACTED_VERIFIED'
  | 'FILE_MISSING'
  | 'UNSUPPORTED_FORMAT'
  | 'CORRUPTED'
  | 'UNRESOLVED_HASH'
  | 'ERROR'
  | 'UNKNOWN'

export type KeyStatus =
  | 'NOT_REQUIRED'
  | 'KEY_FOUND_UNVALIDATED'
  | 'KEY_VALIDATED'
  | 'KEY_MISSING'
  | 'KEY_INVALID'
  | 'KEY_SOURCE_UNAVAILABLE'
  | 'KEY_VALIDATION_UNKNOWN'

export type ContainerIndexStatus = 'READABLE' | 'LOCKED' | 'PARTIAL_METADATA' | 'FILE_MISSING' | 'UNSUPPORTED_FORMAT' | 'CORRUPTED' | 'UNKNOWN' | 'ERROR'
export type ContainerPayloadStatus = 'READABLE' | 'LOCKED' | 'FILE_MISSING' | 'UNSUPPORTED_FORMAT' | 'CORRUPTED' | 'UNKNOWN' | 'ERROR'
export type ContainerExtractionStatus = 'NOT_STARTED' | 'IN_PROGRESS' | 'EXTRACTED_VERIFIED' | 'EXTRACTED_UNVERIFIED' | 'PARTIAL' | 'SKIPPED_UNCHANGED' | 'BLOCKED' | 'FAILED'
export type ContainerFileType = 'Pak' | 'UtocUcas' | 'Unknown'

export type ContainerRecord = {
  containerName: string
  containerPath?: string | null
  packageFolder: string
  category: string
  fileType: ContainerFileType
  companionFiles: string[]
  fileSizeBytes?: number | null
  lastModifiedUtc?: string | null
  fingerprint: string
  keyGuid?: string | null
  isEncrypted: boolean
  keySource: string
  keyStatus: KeyStatus
  indexStatus: ContainerIndexStatus
  payloadStatus: ContainerPayloadStatus
  extractionStatus: ContainerExtractionStatus
  packageCount?: number | null
  fileCount?: number | null
  knownPathCount: number
  extractedCount: number
  verifiedCount: number
  sourceBuild?: string | null
  scannedAt: string
  evidence: string[]
  error?: string | null
  physicalFileCount?: number
  isDuplicateArchive?: boolean
  duplicateOf?: string | null
  skippedUnchangedCount?: number
  failedCount?: number
  validationEvidence?: string | null
}

export type KeyOriginKind =
  | 'NONE'
  | 'MANUALLY_PROVIDED'
  | 'CONFIG_IMPORTED'
  | 'AUTHORIZED_PROVIDER'
  | 'EXECUTABLE_STATIC_ANALYSIS'

export type KeyCoverageSummary = {
  expectedGuidCount: number
  validatedGuidCount: number
  candidateUnverifiedGuidCount: number
  invalidKeyGuidCount: number
  missingKeyGuidCount: number
  sourceUnavailableGuidCount: number
  coveragePercent: number
  providerSuccessCount: number
  providerFailureCount: number
  isAllKeysComplete: boolean
  completionGate: string
  automaticallyDiscoveredValidatedCount?: number
  manuallyProvidedValidatedCount?: number
  configImportedValidatedCount?: number
  executableStaticValidatedCount?: number
  authorizedProviderValidatedCount?: number
  totalCandidatesDiscovered?: number
  staticCandidatesRejectedCount?: number
}

export type PeBinaryInspection = {
  fileName: string
  fileSizeBytes: number
  executableFingerprint: string
  timeStampUtc?: string | null
  sectionCount: number
  packedOrProtectedSections: string[]
  maxCodeEntropy: number
  patternMatches: number
  uniqueCandidatesCount: number
  isPackedOrProtected: boolean
  verdict: string
}

export type MissingGuidContainerRef = {
  containerName: string
  fileType: string
  packageFolder: string
  fileSizeBytes?: number | null
  keyStatus: KeyStatus
  indexStatus: string
  knownPathCount: number
  packageCount?: number | null
}

export type MissingGuidRecord = {
  guid: string
  formattedGuid: string
  status: KeyStatus
  validationState: string
  totalBytes: number
  totalKnownPaths: number
  containers: MissingGuidContainerRef[]
}

export type FileAccountingSummary = {
  discoveredUniqueFiles: number
  rawFileCopiesBeforeDedupe: number
  duplicatePatchOverrides: number
  indexedKnownPaths: number
  indexedKnownReadable: number
  indexedKnownLocked: number
  eligibleCoreFiles: number
  eligibleFullFiles: number
  queuedLastRun: number
  extractedTotal: number
  verifiedTotal: number
  extractedUnverifiedTotal: number
  failedTotal: number
  pendingFullNonCoreFiles: number
  lockedContainers: number
  lockedBytes: number
  rawBinaryOnlyFiles: number
  extensionCounts: Record<string, number>
  reconciliationNote: string
  unsupportedTotal?: number
}

export type AssetProvenanceSnapshot = {
  sourcePath: string
  containerName?: string | null
  containerType?: string | null
  packageFolder?: string | null
  keyGuid?: string | null
  keyStatus: KeyStatus
  keyOrigin: KeyOriginKind
  keySource: string
  validationState: string
  extractionStatus: AssetAvailabilityStatus
  extractedOutputPath?: string | null
  verificationReason?: string | null
  knownIndexStatus?: AssetAvailabilityStatus | null
}

export type KeyProviderReport = {
  providerId: string
  displayName: string
  kind: string
  authorizationScope: string
  status: 'AVAILABLE' | 'NOT_CONFIGURED' | 'UNAVAILABLE' | 'ERROR'
  sourceFingerprint: string
  candidatesDiscovered: number
  issuesCount: number
  message?: string | null
  checkedAt: string
  origin?: KeyOriginKind
}

export type ContainerScanSummary = {
  totalContainers: number
  readableContainers: number
  waitingForKeyContainers: number
  lockedPakContainers: number
  lockedUtocContainers: number
  missingFileContainers: number
  errorContainers: number
  totalBytes: number
  readableBytes: number
  lockedBytes: number
  knownIndexUniqueContainers: number
  knownIndexTotalPaths: number
  gameBuild?: string | null
  scannedAt: string
  uniqueContainerNames?: number
  duplicateContainers?: number
  physicalArchiveFiles?: number
  physicalPakFiles?: number
  physicalUtocFiles?: number
  physicalUcasFiles?: number
  physicalSigFiles?: number
  vfsPakReaders?: number
  vfsUtocReaders?: number
  mountedPakReaders?: number
  mountedUtocReaders?: number
  encryptedPakReaders?: number
  encryptedUtocReaders?: number
  uniqueBytes?: number
  lockedPakBytes?: number
  lockedUtocBytes?: number
  inventoryFingerprint?: string
}

export type KnownAssetRecord = {
  id: string
  containerName: string
  packagePath: string
  normalizedPath: string
  assetName: string
  folderPrefix: string
  category: string
  categoryInferred: boolean
  evidenceSource: string
  sourceBuild: string
  status: AssetAvailabilityStatus
  statusReason: string
}

export type KnownAssetMetadata = {
  sourceFilename: string
  sourcePath: string
  fileSha256: string
  sourceBuild: string
  reportDate: string
  importedAt: string
  totalRows: number
  validRows: number
  uniqueContainers: number
  uniquePackagePaths: number
  duplicateRows: number
  invalidRows: number
  invalidRowSamples: { lineNumber: number; reason: string }[]
  versionMismatch: boolean
  liveGameBuild?: string | null
  mismatchWarning?: string | null
}

export type KnownAssetFacets = {
  containers: { name: string; count: number }[]
  categories: { name: string; count: number }[]
  statuses: { status: AssetAvailabilityStatus; count: number }[]
}

export type KnownAssetPage = {
  loaded: boolean
  total: number
  items: KnownAssetRecord[]
  metadata?: KnownAssetMetadata | null
  facets?: KnownAssetFacets | null
}

export type KnownAssetImportPreview = {
  canImport: boolean
  fatalError?: string | null
  metadata: KnownAssetMetadata
  hasExistingIndex: boolean
  existingSourceBuild?: string | null
  existingRecordCount: number
  requiresConfirmation: boolean
}

export type KeyMappingSummary = {
  guid: string
  formattedGuid: string
  sourceName: string
  status: KeyStatus
  statusReason?: string | null
  containerNames: string[]
  addedAt?: string | null
  removable: boolean
  candidateSourceCount?: number
  sourceNames?: string[] | null
  validationEvidence?: string | null
  hasConflict?: boolean
  origin?: KeyOriginKind
  validationState?: string
  provenanceDetail?: string | null
}

export type KeyDiscoveryIssue = { sourceName: string; status: KeyStatus; message: string }
export type KeyImportResult = { importedCount: number; importedGuids: string[]; errors: string[] }
export type KeyImportPreviewItem = {
  guid: string
  formattedGuid: string
  sourceName: string
  matchesExpectedContainer: boolean
  currentlyMissing: boolean
  alreadyValidated: boolean
  hasConflict: boolean
  containerCount: number
}
export type KeyImportPreview = {
  canImport: boolean
  parsedCount: number
  uniqueGuidsCount: number
  duplicateInputCount: number
  conflictCount: number
  matchingExpectedGuidsCount: number
  matchingMissingGuidsCount: number
  alreadyValidatedGuidsCount: number
  unmatchedGuidsCount: number
  currentExpectedGuidsCount: number
  currentValidatedGuidsCount: number
  projectedValidatedGuidsCount: number
  projectedMissingGuidsCount: number
  projectedCoveragePercent: number
  items: KeyImportPreviewItem[]
  errors: string[]
}

export type PipelineState =
  | 'IDLE'
  | 'PREFLIGHT'
  | 'DETECTING_GAME'
  | 'SCANNING_CONTAINERS'
  | 'LOADING_INDEX'
  | 'DISCOVERING_KEYS'
  | 'VALIDATING_KEYS'
  | 'PLANNING'
  | 'DECRYPTING_INDEX'
  | 'EXTRACTING'
  | 'VERIFYING'
  | 'COMPLETED'
  | 'PARTIAL_COMPLETED'
  | 'WAITING_FOR_INPUT'
  | 'PAUSED'
  | 'CANCELLED'
  | 'FAILED'

export type ExtractScope = 'Core' | 'Full'

export type PipelineStatus = {
  state: PipelineState
  headlineTh: string
  headlineEn: string
  detailTh: string
  detailEn: string
  waitingReason?: string | null
  autoProcessOnLaunch: boolean
  autoExtractAllOnLaunch: boolean
  extractScope: ExtractScope
  done: number
  total: number
  currentItem: string
  bytesProcessed: number
  containersScanned: number
  containersTotal: number
  containersReadable: number
  containersWaitingForKey: number
  containersMissingFile: number
  containersError: number
  knownPathsTotal: number
  assetsDiscovered: number
  assetsExtracted: number
  assetsVerified: number
  assetsFailed: number
  outputBytes: number
  freeDiskBytes: number
  minimumDiskBytes: number
  gameDir: string
  gameDirSource: string
  gameBuild: string
  hasMainKey: boolean
  hasKnownIndex: boolean
  knownIndexVersionMismatch: boolean
  knownIndexWarning?: string | null
  outputFolder: string
  blockers: string[]
  recentLogs: string[]
  runId: string
  startedAt: string
  updatedAt: string
  assetsSkippedUnchanged?: number
  physicalArchiveFiles?: number
  lockedPakContainers?: number
  lockedUtocContainers?: number
  totalBytes?: number
  readableBytes?: number
  lockedBytes?: number
  itemsPerSecond?: number
  bytesPerSecond?: number
  keyCoverage?: KeyCoverageSummary | null
  extractedByCategory?: Record<string, number> | null
  providerReports?: KeyProviderReport[] | null
  keyDiscoveryRefreshed?: boolean
  keyDiscoveryReason?: string
  fileAccounting?: FileAccountingSummary | null
  assetsUnsupported?: number
}

export type PipelineHistoryEntry = {
  runId: string
  build: string
  scope: ExtractScope
  startedAt: string
  finishedAt: string
  finalState: PipelineState
  containersScanned: number
  containersReadable: number
  containersWaitingForKey: number
  assetsDiscovered: number
  assetsExtracted: number
  assetsVerified: number
  assetsFailed: number
  outputBytes: number
  summaryMessage: string
  assetsUnsupported?: number
}

export type ExtractedAssetRecord = {
  sourcePath: string
  outputPath: string
  fullOutputPath: string
  category: string
  format: string
  sizeBytes: number
  sha256: string
  sourceFingerprint: string
  status: AssetAvailabilityStatus
  verificationReason: string
  extractedAt: string
  attempts: number
  sourceContainerPath?: string
}

export type FailedExtractionItem = {
  sourcePath: string
  format: string
  error: string
  attempts: number
  failedAt: string
  sourceContainerPath?: string
}

export type UnsupportedExtractionItem = {
  sourcePath: string
  category: string
  format: string
  sizeBytes: number
  sourceFingerprint: string
  reason: string
  recordedAt: string
  sourceContainerPath?: string
}

export type ExtractedLibraryResponse = {
  total: number
  items: ExtractedAssetRecord[]
  verifiedCount: number
  unverifiedCount: number
  unsupportedCount?: number
  failedCount: number
  categories?: { name: string; count: number }[]
  formats?: { name: string; count: number }[]
  outputFolder: string
}

export type UnsupportedLibraryResponse = {
  total: number
  items: UnsupportedExtractionItem[]
  byCategory: { name: string; count: number }[]
  byFormat: { name: string; count: number }[]
}

export type LockedPack = { name: string; package: string; category: string; bytes: number; packages: number }
export type Locked = {
  packs: LockedPack[]
  knownNames?: Page<{ pack: string; name: string }> | null
  containers?: ContainerRecord[]
  summary?: ContainerScanSummary | null
  metadata?: KnownAssetMetadata | null
}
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
export type AnimItem = { path: string; name: string; duration: number; frames: number; additive: 'none' | 'local' | 'mesh' | boolean | null }
export type VideoItem = { path: string; name?: string; size?: number; encrypted?: boolean }
export type Settings = {
  language: 'th' | 'en'; outputDir: string; cacheDir: string; cacheBytes: number
  gameDir?: string; autoProcessOnLaunch?: boolean; autoExtractAllOnLaunch?: boolean; maxConcurrency?: number
}
export type Key = { t: number; v: number | boolean; interp?: string }
export type Section = {
  start: number; end: number; anim?: string | null; model?: string | null; binding?: string | null; sequence?: string | null
  startOffset?: number | null; playRate?: number | null; channels?: Record<string, Key[]> | null
}
export type Track = { id: string; binding?: string | null; type: string; rawType: string; name: string; sections: Section[] }
export type Binding = { id: string; name: string; kind: 'actor' | 'camera' | 'spawnable'; model?: string | null; missing?: boolean | string | null; assemble?: boolean }
export type SequenceMissing = { path: string; reason: string; status?: string | null; container?: string | null; detail?: string | null }
export type Sequence = {
  path: string; name: string; fps: number; start: number; end: number
  bindings: Binding[]; tracks: Track[]; missing: SequenceMissing[]
}
export type AudioCue = {
  time: number; duration: number; kind: 'voice' | 'sound' | 'music'; label: string; text?: string | null
  path?: string | null; readable: boolean; approximate: boolean; how: string
  status?: string | null; container?: string | null; reason?: string | null
}
export type CueSheet = { scenario?: string | null; candidates: string[]; voice: string; voices: string[]; timing: Record<string, number>; cues: AudioCue[] }
export type AudioMedia = { path: string; name: string; readable: boolean; status?: string | null; container?: string | null; reason?: string | null }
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
