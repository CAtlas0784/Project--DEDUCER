export type Patch = { patch: number; version: string; package: string }
export type Page<T> = { total: number; items: T[] }
export type FileItem = { path: string; size: number; ext: string; patches: Patch[] }
export type Status = {
  ready: boolean; gameDir: string; version: string; error?: string | null
  /** True when the game folder or key is missing or wrong: the first-run screen is shown. */
  setup?: boolean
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
  unencryptedPackageIds?: string[] | null
}

export type MissingGuidRecord = {
  guid: string
  formattedGuid: string
  status: KeyStatus
  validationState: string
  totalBytes: number
  totalKnownPaths: number
  containers: MissingGuidContainerRef[]
  blockerSummary?: string | null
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
  mountedExtractedTotal?: number
  derivedArtifactsTotal?: number
  pendingTotal?: number
  onDemandPreviewableTotal?: number
  genuineUnsupportedTotal?: number
  sidecarLinkedTotal?: number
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
  assetsSidecarLinked?: number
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
  assetsSidecarLinked?: number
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
  primaryClass?: string
  supportTier?: 'ON_DEMAND_VIEWABLE' | 'NO_PARSER' | string
  hasParentPackage?: boolean
  parentPackagePath?: string | null
  previewCapability?: string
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
  byTier?: { name: string; count: number }[]
  byClass?: { name: string; count: number }[]
  byCapability?: { name: string; count: number }[]
}

export type AssetExportSummary = { index: number; name: string; type: string }
export type CurveKeyPoint = { time: number; value: number; interpMode: string }
export type CurveChannelData = { name: string; color: string; keys: CurveKeyPoint[] }
export type AssetMaterialTextureRef = { parameterName: string; objectPath: string; filePath?: string | null; previewable: boolean }
export type AssetMaterialScalarRef = { name: string; value: number }
export type AssetMaterialVectorRef = { name: string; r: number; g: number; b: number; a: number; hex: string }
export type AssetMaterialInfo = {
  parentObjectPath?: string | null
  parentFilePath?: string | null
  blendMode: string
  twoSided: boolean
  opacityMaskClipValue?: number | null
  scalars: AssetMaterialScalarRef[]
  vectors: AssetMaterialVectorRef[]
  textures: AssetMaterialTextureRef[]
}
export type AssetMontageSegment = {
  slotOrGroup: string
  sectionName?: string | null
  startTime: number
  length: number
  playRate: number
  animObjectPath?: string | null
  animFilePath?: string | null
  sampleX?: number | null
  sampleY?: number | null
}
export type AssetAnimationLink = {
  blendXName?: string | null
  blendXMin?: number | null
  blendXMax?: number | null
  blendYName?: string | null
  blendYMin?: number | null
  blendYMax?: number | null
  duration?: number | null
  frames?: number | null
  fps?: number | null
  additive?: string | null
  boneCount?: number | null
  curveCount?: number | null
  segments: AssetMontageSegment[]
}
export type AssetPhysicsInfo = {
  bodyCount: number
  constraintCount: number
  sphereCount: number
  boxCount: number
  capsuleCount: number
  convexCount: number
  bones: string[]
}
export type AssetSkeletonInfo = {
  boneCount: number
  socketCount: number
  bones: string[]
  sockets: string[]
}
export type AssetAudioMediaRef = {
  language: string
  mediaId: number
  relativePath: string
  filePath?: string | null
  readable: boolean
  soundBankPath?: string | null
}
export type AssetWorldClassCount = { className: string; count: number }
export type AssetWorldInfo = {
  totalExports: number
  classHistogram: AssetWorldClassCount[]
  actors: AssetExportSummary[]
  sublevels: string[]
}
export type WwiseBankChunk = { tag: string; offset: number; size: number }
export type WwiseEmbeddedWem = { wemId: number; offsetInData: number; sizeBytes: number; streamable: boolean }
export type WwiseHircTypeCount = { typeName: string; count: number }
export type WwiseHircObjectRef = { typeId: number; typeName: string; objectId: number; sizeBytes: number }
export type WwiseBankInfo = {
  totalBytes: number
  bankId?: number | null
  bankGeneratorVersion?: number | null
  hircObjectCount: number
  hasDataChunk: boolean
  dataOffset: number
  dataSize: number
  chunks: WwiseBankChunk[]
  embeddedWems: WwiseEmbeddedWem[]
  warning?: string | null
  hircTypeCounts?: WwiseHircTypeCount[] | null
  hircObjects?: WwiseHircObjectRef[] | null
}
export type LuaInstructionInfo = { pc: number; line?: number | null; rawWord: number; opName: string; operands: string; comment?: string | null }
export type LuaConstantInfo = { index: number; kind: string; value: string }
export type LuaUpvalueInfo = { index: number; name?: string | null; inStack: boolean; slotIndex: number; kind: number }
export type LuaLocalVarInfo = { index: number; name: string; startPc: number; endPc: number }
export type LuaPrototypeInfo = {
  id: number
  depth: number
  source?: string | null
  lineDefined: number
  lastLineDefined: number
  numParams: number
  isVarArg: boolean
  maxStackSize: number
  instructionCount: number
  constantCount: number
  upvalueCount: number
  childCount: number
  constants: LuaConstantInfo[]
  upvalues: LuaUpvalueInfo[]
  locals: LuaLocalVarInfo[]
  instructions: LuaInstructionInfo[]
  childIds: number[]
  instructionsTruncated: boolean
}
export type LuaBytecodeInfo = {
  isValidLuaBytecode: boolean
  isSupportedLua54: boolean
  versionByte: number
  versionLabel: string
  formatByte: number
  instructionSize: number
  luaIntSize: number
  luaNumSize: number
  testInt: number
  testNumber: number
  topUpvalues: number
  totalPrototypes: number
  totalInstructions: number
  totalConstants: number
  prototypes: LuaPrototypeInfo[]
  error?: string | null
}
export type IcuResourceInfo = {
  validMagic: boolean
  isBigEndian: boolean
  dataFormat: string
  formatVersion: string
  dataVersion: string
  headerSize: number
  payloadBytes: number
  copyrightNotice?: string | null
  warning?: string | null
}
export type LocMetaInfo = {
  validMagic: boolean
  version: number
  nativeCulture: string
  nativeLocRes: string
  compiledCultures: string[]
  warning?: string | null
}
export type BgidDataInfo = {
  validMagic: boolean
  version: number
  uncompressedBytes: number
  compressedBytes: number
  extractedStrings: string[]
  warning?: string | null
}
export type TextureArrayInfo = { width: number; height: number; sliceCount: number; pixelFormat: string; mipCount: number }
export type AssetNiagaraRendererInfo = {
  rendererType: string
  name: string
  emitterName?: string | null
  materialObjectPath?: string | null
  materialFilePath?: string | null
  meshObjectPath?: string | null
  meshFilePath?: string | null
}
export type AssetNiagaraInfo = {
  kind: string
  emitters: string[]
  renderers: AssetNiagaraRendererInfo[]
  exportCount: number
  scriptCount: number
  dataInterfaceCount: number
}
export type MaterialPbrJson = {
  name: string
  baseColor: string | null
  normal: string | null
  orm: string | null
  ormLayout: string | null
  emissive: string | null
  opacity: string | null
  color: [number, number, number, number]
  metallic: number
  roughness: number
  blend: string
  alphaCutoff: number
  doubleSided: boolean
  shadingModel?: string | null
  shaderProfile?: string | null
  parentPath?: string | null
  emissiveMask?: string | null
  emissiveColor?: number[] | null
  frontHairOpacity?: number | null
  uvTransform?: number[] | null
  flipbook?: number[] | null
  fresnel?: number[] | null
  warnings?: string[] | null
}
export type MaterialPropertyClassification = {
  property: string
  status: 'Supported' | 'Approximated' | 'MissingDependency' | 'Unsupported' | string
  note: string
}
export type NiagaraVfxModuleData = {
  name: string
  stage: string
  status: 'supported' | 'approximated' | 'unsupported' | string
  source: string
  inputs?: Record<string, unknown> | null
}
export type NiagaraVfxCurveData = {
  name: string
  kind: 'float' | 'vec2' | 'vec3' | 'color' | string
  channelCount: number
  minTime: number
  maxTime: number
  samples: number[]
  bindingHint?: string | null
}
export type NiagaraVfxSpawnInfo = {
  type: 'Burst' | 'Rate' | string
  spawnTime: number
  burstCountMin?: number | null
  burstCountMax?: number | null
  rateMin?: number | null
  rateMax?: number | null
  spawnProbability: number
}
export type NiagaraVfxShapeLocation = {
  shape: 'Sphere' | 'Box' | 'Cylinder' | 'Ring' | 'Torus' | 'Plane' | string
  boxSize?: [number, number, number] | null
  sphereRadius?: number | null
  cylinderRadius?: number | null
  cylinderHeight?: number | null
  ringRadius?: number | null
  discCoverage?: number | null
  torusLargeRadius?: number | null
  torusHandleRadius?: number | null
  planeSize?: [number, number] | null
  offset?: [number, number, number] | null
  rotationEulerDeg?: [number, number, number] | null
  scale?: [number, number, number] | null
  surfaceOnly: boolean
}
export type NiagaraVfxVelocitySpec = {
  mode: 'Linear' | 'InCone' | 'FromPoint' | string
  linearMin?: [number, number, number] | null
  linearMax?: [number, number, number] | null
  coneSpeedMin?: number | null
  coneSpeedMax?: number | null
  coneAngleDeg?: number | null
  pointSpeedMin?: number | null
  pointSpeedMax?: number | null
  pointOrigin?: [number, number, number] | null
}
export type NiagaraVfxSubUvSpec = {
  animationMode: string
  numFrames?: number | null
  playRate?: number | null
  startFrame?: number | null
  frameIndexCurve?: NiagaraVfxCurveData | null
  subImageBlend: boolean
}
export type NiagaraVfxRibbonSpec = {
  uvDistributionMode?: string | null
  tilingLengthMeters?: number | null
  widthSegmentationCount?: number | null
  ribbonWidthMeters?: number | null
}
export type NiagaraVfxMeshSpec = {
  meshScale?: [number, number, number] | null
  meshRotationEulerDeg?: [number, number, number] | null
  pivotOffsetMeters?: [number, number, number] | null
  rotationRateDegPerSec?: [number, number, number] | null
  meshFacingMode?: string | null
}
export type NiagaraVfxLightSpec = {
  radiusMeters?: number | null
  radiusCurveMeters?: NiagaraVfxCurveData | null
  falloffExponent?: number | null
}
export type NiagaraVfxFeatureSummary = {
  supported: string[]
  approximated: string[]
  unsupported: string[]
  unavailable: string[]
}
export type NiagaraVfxUserParameter = {
  name: string
  typeName: string
  defaultValue?: unknown
}
export type NiagaraVfxRendererData = {
  rendererKind: 'sprite' | 'mesh' | 'ribbon' | 'light' | 'other' | string
  rawType: string
  name: string
  emitterName: string
  materialObjectPath?: string | null
  materialFilePath?: string | null
  material?: MaterialPbrJson | null
  meshObjectPath?: string | null
  meshFilePath?: string | null
  subImageSize: [number, number]
  alignment: string
  facingMode: string
  spawnRate?: number | null
  burstCount?: number | null
  lifetimeMin?: number | null
  lifetimeMax?: number | null
  initialSize?: [number, number, number] | null
  velocity?: [number, number, number] | null
  color?: [number, number, number, number] | null
  isLooping?: boolean | null
  simulationStatus: 'moduleResolved' | 'partial' | 'approximated' | string
  warnings: string[]
  emitterMode?: 'Stateless' | 'Standard' | string | null
  simTarget?: 'Stateless' | 'CPUSim' | 'GPUComputeSim' | string | null
  localSpace?: boolean | null
  deterministic?: boolean | null
  randomSeed?: number | null
  loopBehavior?: 'Once' | 'Multiple' | 'Infinite' | string | null
  loopDuration?: number | null
  loopDelay?: number | null
  loopCount?: number | null
  spawnInfos?: NiagaraVfxSpawnInfo[] | null
  gravity?: [number, number, number] | null
  acceleration?: [number, number, number] | null
  drag?: number | null
  spriteRotationDeg?: number | null
  spriteRotationRateDegPerSec?: number | null
  cameraOffsetMeters?: number | null
  customFacingVector?: [number, number, number] | null
  customAlignmentVector?: [number, number, number] | null
  fixedBoundsMin?: [number, number, number] | null
  fixedBoundsMax?: [number, number, number] | null
  shapeLocation?: NiagaraVfxShapeLocation | null
  velocitySpec?: NiagaraVfxVelocitySpec | null
  subUv?: NiagaraVfxSubUvSpec | null
  ribbon?: NiagaraVfxRibbonSpec | null
  meshSettings?: NiagaraVfxMeshSpec | null
  lightSettings?: NiagaraVfxLightSpec | null
  modules?: NiagaraVfxModuleData[] | null
  curves?: NiagaraVfxCurveData[] | null
  activeBindings?: string[] | null
  dataInterfaceTypes?: string[] | null
  features?: NiagaraVfxFeatureSummary | null
}
export type NiagaraVfxSystemData = {
  assetPath: string
  name: string
  kind: string
  emitters: string[]
  renderers: NiagaraVfxRendererData[]
  missingDependencies: string[]
  warnings: string[]
  userParameters?: NiagaraVfxUserParameter[] | null
  systemLoopBehavior?: string | null
  systemLoopDuration?: number | null
}
export type NiagaraVfxCatalogItem = { path: string; name: string; category: string }
export type NiagaraVfxCoverageReport = {
  totalCatalogSystems: number
  sampledSystems: number
  failedSystems: number
  totalEmitters: number
  cpuEmitters: number
  gpuEmitters: number
  statelessEmitters: number
  totalRenderers: number
  moduleResolvedRenderers: number
  partialRenderers: number
  approximatedRenderers: number
  spritesWithRealTexture: number
  spritesNeedingRadialFallback: number
  meshesWithMaterial: number
  meshesMissingMaterial: number
  rendererKinds: { name: string; count: number }[]
  topModules: { name: string; count: number }[]
  dataInterfaces: { name: string; count: number }[]
}
export type MaterialPreviewData = {
  name: string
  className: string
  filePath: string
  parentObjectPath?: string | null
  parentFilePath?: string | null
  blendMode: string
  shadingModel: string
  twoSided: boolean
  opacityMaskClipValue?: number | null
  pbr: MaterialPbrJson
  scalars: { name: string; value: number; definedIn: string }[]
  vectors: { name: string; rgba: number[]; hex: string; definedIn: string }[]
  textures: { name: string; objectPath?: string | null; filePath?: string | null; mappedChannel?: string | null; definedIn: string }[]
  staticSwitches: { name: string; value: boolean; definedIn: string }[]
  mappedChannels: string[]
  unsupportedProperties: string[]
  classifications?: MaterialPropertyClassification[] | null
}
export type AnimCompatibleModel = { path: string; name: string; kind: string }
export type MontageSegmentInfo = {
  slotName: string
  animName?: string | null
  animObjectPath?: string | null
  animFilePath?: string | null
  startPos: number
  animStartTime: number
  animEndTime: number
  playRate: number
  loopingCount: number
  loadable: boolean
}
export type MontageSectionInfo = {
  name: string
  nextSection?: string | null
  segmentBeginTime: number
  segmentLength: number
  linkedAnimFilePath?: string | null
}
export type BlendSpaceAxisInfo = { displayName: string; min: number; max: number; gridNum: number }
export type BlendSpaceSampleInfo = {
  animName?: string | null
  animObjectPath?: string | null
  animFilePath?: string | null
  x: number
  y: number
  z: number
  rateScale: number
  duration?: number | null
  isAdditive?: boolean | null
  loadable: boolean
}
export type AnimResolveResult = {
  assetPath: string
  assetName: string
  exportType: string
  skeletonObjectPath?: string | null
  skeletonFilePath?: string | null
  duration: number
  compatibleModels: AnimCompatibleModel[]
  canUseSkeletonRigFallback: boolean
  skeletonBones?: { name: string; parent: number }[] | null
  montageSections?: MontageSectionInfo[] | null
  montageSegments?: MontageSegmentInfo[] | null
  axisX?: BlendSpaceAxisInfo | null
  axisY?: BlendSpaceAxisInfo | null
  blendSamples?: BlendSpaceSampleInfo[] | null
}
export type PhysicsShape3D = {
  kind: 'sphere' | 'box' | 'capsule' | 'convex' | string
  name?: string | null
  center: [number, number, number]
  rotation: [number, number, number, number]
  dimensions: number[]
  collisionEnabled?: string | null
}
export type PhysicsBody3D = {
  boneName: string
  boneIndex: number
  boneWorldPos: [number, number, number]
  boneWorldQuat: [number, number, number, number]
  physMaterial?: string | null
  collisionTraceFlag?: string | null
  shapes: PhysicsShape3D[]
}
export type PhysicsPreviewData = {
  assetPath: string
  assetName: string
  skeletonFilePath?: string | null
  compatibleModels: AnimCompatibleModel[]
  totalShapes: number
  bodies: PhysicsBody3D[]
  constraints: { jointName: string; bone1: string; bone2: string }[]
}
export type WorldMapItem = {
  path: string
  name: string
  category: string
  sizeBytes: number
  isGenerated: boolean
  parentMapPath?: string | null
  generatedCellCount: number
  containerName: string
}
export type WorldMapListResponse = {
  total: number
  totalAllMaps: number
  categories: { name: string; count: number }[]
  items: WorldMapItem[]
}
export type WorldSpatialGridInfo = {
  name: string
  cellSizeMeters: number
  loadingRangeMeters: number
}
export type WorldStreamingCellInfo = {
  id: string
  name: string
  gridName: string
  packagePath?: string | null
  state: 'readable' | 'locked' | 'notFound' | string
  isHlod: boolean
  priority: number
  center: [number, number, number]
  extent: [number, number, number]
  boundsMin: [number, number, number]
  boundsMax: [number, number, number]
  /** Grid streaming distance in metres (XZ); 0 when the grid is unknown. */
  loadingRange?: number
  /** World Partition data layers of the cell (short asset names). */
  dataLayers?: string[] | null
  /** False when every data layer of the cell that the map lists is off at the start; absent or true otherwise. */
  dataLayerActive?: boolean
}
export type WorldSublevelInfo = {
  name: string
  packagePath?: string | null
  state: 'readable' | 'locked' | 'notFound' | string
  sourceKind: string
  position: [number, number, number]
  rotation: [number, number, number, number]
  scale: [number, number, number]
  /** Data layers of a level instance actor, and whether it is on at the start (false: every listed layer is off). */
  dataLayers?: string[] | null
  dataLayerActive?: boolean
}
export type WorldDataLayerInfo = {
  name: string
  instanceName: string
  assetPath?: string | null
  /** Runtime | Editor */
  type: string
  /** Activated | Loaded | Unloaded */
  initialState: string
  /** False when the map stores no initial state for the layer (the engine default Unloaded is assumed). */
  stateFromData: boolean
  /** What the viewer loads: the initial state, or the game's default for its time-of-day / weather groups. */
  active: boolean
  reason: string
}
export type WorldOverview = {
  mapPath: string
  mapName: string
  category: string
  fileBytes: number
  containerName: string
  hasWorldPartition: boolean
  hasFastGeoContainer: boolean
  hasLandscape: boolean
  totalExports: number
  persistentActorCount: number
  persistentRenderableCount: number
  totalInstances: number
  boundsMin: [number, number, number]
  boundsMax: [number, number, number]
  grids: WorldSpatialGridInfo[]
  cells: WorldStreamingCellInfo[]
  streamingLevels: WorldSublevelInfo[]
  recommendedFocus?: [number, number, number] | null
  /** The map's data layers with their initial state; absent or empty for a map without data layers. */
  dataLayers?: WorldDataLayerInfo[] | null
}
export type WorldMeshRef = {
  meshId: string
  objectPath?: string | null
  filePath?: string | null
  embeddedExportIndex?: number | null
  state: 'readable' | 'locked' | 'notFound' | string
  containerName?: string | null
}
export type WorldComponentNode = {
  id: string
  actorId: string
  actorName: string
  actorClass: string
  componentName: string
  componentClass: string
  parentComponentId?: string | null
  position: [number, number, number]
  rotation: [number, number, number, number]
  scale: [number, number, number]
  localPosition: [number, number, number]
  localRotation: [number, number, number, number]
  localScale: [number, number, number]
  meshId?: string | null
  overrideMaterials?: (string | null)[] | null
  instanceCount: number
  truncatedInstances: number
  instanceTransforms?: number[] | null
  sourceTag?: string | null
  /** Custom primitive data of the component (float 5 = foliage species, see `foliageSpeciesVariant`). */
  customPrimitiveData?: number[] | null
}
export type WorldActorSummary = {
  id: string
  name: string
  className: string
  rootComponentId?: string | null
  position: [number, number, number]
  rotation: [number, number, number, number]
  scale: [number, number, number]
  componentCount: number
  renderableCount: number
}
export type WorldScenePage = {
  mapPath: string
  mapName: string
  fileBytes: number
  hasFastGeoContainer: boolean
  totalExports: number
  totalActors: number
  totalRenderables: number
  totalInstances: number
  offset: number
  limit: number
  hasMore: boolean
  missingMeshRefs: number
  actors: WorldActorSummary[]
  renderables: WorldComponentNode[]
  meshCatalog: WorldMeshRef[]
  containerName?: string | null
  warnings?: string[] | null
  /** Data layers (short asset names) of the actors on this page, by actor id; only actors that have some. */
  actorDataLayers?: Record<string, string[]> | null
}
export type AssetParentPackageRef = {
  path: string
  mounted: boolean
  provenance?: AssetProvenanceSnapshot | null
}
export type AssetInspectResponse = {
  path: string
  ext: string
  sizeBytes: number
  patchCount: number
  provenance?: AssetProvenanceSnapshot | null
  primaryClass: string
  previewKind: string
  exports?: AssetExportSummary[] | null
  curveChannels?: CurveChannelData[] | null
  material?: AssetMaterialInfo | null
  animation?: AssetAnimationLink | null
  physics?: AssetPhysicsInfo | null
  skeleton?: AssetSkeletonInfo | null
  audioRefs?: AssetAudioMediaRef[] | null
  world?: AssetWorldInfo | null
  bankInfo?: WwiseBankInfo | null
  parentPackage?: AssetParentPackageRef | null
  texturePreviewPath?: string | null
  modelPreviewPath?: string | null
  fontResourcePath?: string | null
  referencedSourceFilename?: string | null
  jsonText?: string | null
  textPreview?: string | null
  hexDump?: string | null
  syntaxError?: string | null
  totalChars: number
  truncated: boolean
  note?: string | null
  previewCapability?: string | null
  luaBytecode?: LuaBytecodeInfo | null
  icuInfo?: IcuResourceInfo | null
  locMeta?: LocMetaInfo | null
  bgidData?: BgidDataInfo | null
  textureArray?: TextureArrayInfo | null
  niagara?: AssetNiagaraInfo | null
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
export type CharacterMaterialSlotDiag = {
  slotIndex: number
  slotName: string
  materialPath?: string | null
  parentMaterial?: string | null
  blendMode: string
  shaderProfile: string
  alphaTexture?: string | null
  missingTextures: string[]
}
export type CharacterComponentDiag = {
  path: string
  name: string
  role: PartRole | string
  source: string
  defaultActive: boolean
  state: 'readable' | 'locked' | 'notFound' | 'failed' | string
  attachSocket?: string | null
  lodCount: number
  selectedLod: number
  boneCount: number
  matchedBoneCount: number
  materialSlots: CharacterMaterialSlotDiag[]
  warnings: string[]
}
export type CharacterVfxAttachment = {
  path: string
  name: string
  attachSocket?: string | null
  defaultActive: boolean
  source: string
}
export type CharacterDiagnosticsReport = {
  rootPath: string
  skeletonPath?: string | null
  expectedCount: number
  resolvedCount: number
  loadedCount: number
  missingCount: number
  renderedByDefaultCount: number
  helperMeshesExcluded: string[]
  blueprintsInspected: string[]
  components: CharacterComponentDiag[]
  attachedVfx: CharacterVfxAttachment[]
  warnings: string[]
}
/** `timeline`: the scene this clip plays in and where, when it is part of one. */
export type AnimItem = { path: string; name: string; duration: number; frames: number; additive: 'none' | 'local' | 'mesh' | boolean | null; timeline?: { scene: string; at: number } | null }
export type VideoItem = { path: string; name?: string; size?: number; encrypted?: boolean }
export type Settings = {
  language: 'th' | 'en'; outputDir: string; cacheDir: string; cacheBytes: number
  gameDir?: string; autoProcessOnLaunch?: boolean; autoExtractAllOnLaunch?: boolean; maxConcurrency?: number; audioDecoder?: string
  unrealEnginePath?: string; unrealProjectPath?: string; blenderPath?: string; preferredRenderer?: string
  defaultRenderWidth?: number; defaultRenderHeight?: number; defaultRenderSamples?: number; renderTimeoutSeconds?: number
}
export type EnvironmentToolFix = {
  kind: 'winget' | 'download' | 'browse' | 'guide' | 'builtin'
  url?: string | null; wingetId?: string | null; hintTh?: string | null; hintEn?: string | null
}
export type EnvironmentToolItem = {
  id: string; name: string; status: 'found' | 'missing' | 'outdated' | 'misconfigured'
  required: boolean; foundPath?: string | null; source?: string | null
  version?: string | null; recommendedVersion?: string | null
  unlocksTh: string; unlocksEn: string; detail: string; fix: EnvironmentToolFix
}
export type EnvironmentCheckReport = {
  wingetAvailable: boolean
  items: EnvironmentToolItem[]
}
export type Key = { t: number; v: number | boolean; interp?: string }
export type Section = {
  start: number; end: number; anim?: string | null; vfx?: string | null; model?: string | null; binding?: string | null; sequence?: string | null
  socket?: string | null; startOffset?: number | null; playRate?: number | null; channels?: Record<string, Key[]> | null
  /** Level visibility sections: the sublevels shown or hidden while the section runs. */
  levels?: string[] | null; shown?: boolean | null
  /** Material tracks: the slot the section acts on; swap tracks: asset files the `index` channel picks from (-1 = none). */
  slot?: number | null; paths?: string[] | null
}
/**
 * `type` `path`: sections hold the spline baked to `tx ty tz` (viewer metres) and `binding` names the path actor.
 * `customData`: channels `cpdN` (custom primitive data index N), read but not applied (no viewer material uses them).
 */
export type Track = { id: string; binding?: string | null; type: string; rawType: string; name: string; sections: Section[] }
export type Binding = { id: string; name: string; kind: 'actor' | 'camera' | 'spawnable' | 'vfx' | 'geocache'; hidden?: Record<string, number[]> | null; state?: number; parent?: string | null; model?: string | null; missing?: boolean | string | null; assemble?: boolean
  /** Package of the level the actor is placed in, and its object name there (possessed level actors only). */
  level?: string | null; actor?: string | null
  /** The mesh component's OverrideMaterials per slot (file paths; null keeps the mesh's own). */
  materials?: (string | null)[] | null }
export type SequenceMissing = { path: string; reason: string; status?: string | null; container?: string | null; detail?: string | null }
export type Sequence = {
  path: string; name: string; fps: number; start: number; end: number
  bindings: Binding[]; tracks: Track[]; missing: SequenceMissing[]
}
export type SequenceEnvironmentCandidate = {
  mapPath: string
  name: string
  kind: string
  source: string
  /** Where the game places this level instance in the world (viewer space); the map is drawn there. */
  placement?: { position: [number, number, number]; quaternion: [number, number, number, number]; radius: number } | null
}
export type SequenceStageBounds = {
  min: number[]
  max: number[]
  center: number[]
  radius: number
  sampleCount: number
}
export type SequenceEnvironmentInfo = {
  sequencePath: string
  resolutionStatus: 'auto' | 'partial' | 'none'
  primaryMapPath?: string | null
  primaryMapName?: string | null
  method: string
  confidence: string
  provenance: string[]
  candidateMaps: SequenceEnvironmentCandidate[]
  stageBounds?: SequenceStageBounds | null
  selectedCells: string[]
  cameraFocus?: number[] | null
}
export type AudioCue = {
  time: number; duration: number; kind: 'voice' | 'sound' | 'music'; label: string; text?: string | null
  path?: string | null; readable: boolean; approximate: boolean; how: string
  /** Repeats until the end; `after` is the path of the intro it follows. */
  loop?: boolean; after?: string | null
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
