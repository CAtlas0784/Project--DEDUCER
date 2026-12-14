export type ArrayType = 'f32' | 'u32' | 'u16' | 'u8'
/** `count` is the number of scalars (a vec3 array of n vertices has count 3n). */
export type ArrayRef = { offset: number; count: number; type: ArrayType }

const constructors = { f32: Float32Array, u32: Uint32Array, u16: Uint16Array, u8: Uint8Array }
type Arrays = { f32: Float32Array<ArrayBuffer>; u32: Uint32Array<ArrayBuffer>; u16: Uint16Array<ArrayBuffer>; u8: Uint8Array<ArrayBuffer> }
export type AnyArray = Arrays[ArrayType]

export class Container<T> {
  readonly json: T
  private readonly buffer: ArrayBuffer
  private readonly blob: number

  constructor(buffer: ArrayBuffer, magic: string) {
    if (buffer.byteLength < 12) throw new Error(`${magic}: file is too short`)
    const view = new DataView(buffer)
    const found = new TextDecoder('latin1').decode(new Uint8Array(buffer, 0, 4))
    if (found !== magic) throw new Error(`expected ${magic}, got ${found}`)
    const version = view.getUint32(4, true)
    if (version !== 1) throw new Error(`${magic}: version ${version} is not supported`)
    const length = view.getUint32(8, true)
    this.json = JSON.parse(new TextDecoder().decode(new Uint8Array(buffer, 12, length)))
    this.buffer = buffer
    this.blob = 12 + Math.ceil(length / 4) * 4
  }

  array(ref: ArrayRef, expected?: number): AnyArray {
    if (expected !== undefined && ref.count !== expected) throw new Error(`array has ${ref.count} values, expected ${expected}`)
    return new constructors[ref.type](this.buffer, this.blob + ref.offset, ref.count)
  }

  floats(ref: ArrayRef | number[]): Float32Array {
    if (Array.isArray(ref)) return Float32Array.from(ref)
    const data = this.array(ref)
    return data instanceof Float32Array ? data : Float32Array.from(data)
  }

  bytes(offset: number, length: number) {
    return new Uint8Array(this.buffer, this.blob + offset, length)
  }
}

export type FxBaseNewParams = {
  baseColorCtrl?: number[] | null; baseOffset?: number[] | null; baseRadialUv?: boolean; baseDistortion?: number; baseDesaturation?: number
  addColorTexture?: string | null; addColorCtrl?: number[] | null; addOffset?: number[] | null; addChannelSelect?: number[] | null
  addRadialUv?: boolean; addDistortion?: number; addAlphaAddOrMulti?: number; addColorAddOrMulti?: number
  distortionTexture?: string | null; distortionCtrl?: number[] | null; distortionRadialUv?: boolean
  distortionIntensity?: number[] | null; distortionChannelMask?: number[] | null
  maskTexture?: string | null; maskCtrl?: number[] | null; maskOffset?: number[] | null; maskChannelSelect?: number[] | null
  dissolveTexture?: string | null; dissolveCtrl?: number[] | null; dissolveRadialUv?: boolean; dissolveDistortion?: number
  dissolveChannelSelect?: number[] | null; dissolveControl?: number; dissolveEdgeSharpness?: number; dissolveEdgeColor?: number[] | null
  fresnelFade?: boolean; fresnelPower?: number
  /** Base material DynamicParameter channel names (X,Y,Z,W), e.g. AddColorOffsetU. */
  dynamicParameterNames?: string[] | null
}

export type CharacterShaderParams = {
  lightingBlendMask?: string | null; dividingLineOffset?: number | null; dividingLineColor?: number[] | null
  fresnelLightStrength?: number | null; fresnelLightColor?: number[] | null
  fresnelShadeStrength?: number | null; fresnelShadeColor?: number[] | null
  rimFraction?: number | null; rimExponent?: number | null
}

export type MaterialInfo = {
  name: string; baseColor: string | null; normal: string | null; orm: string | null; ormLayout: string | null
  emissive: string | null; opacity: string | null; color: [number, number, number, number] | null
  metallic: number | null; roughness: number | null; blend: string | null; alphaCutoff: number | null; doubleSided: boolean
  shadingModel?: string | null; shaderProfile?: string | null; parentPath?: string | null
  emissiveMask?: string | null; emissiveColor?: number[] | null; frontHairOpacity?: number | null
  /** Fake cloud / light cards: fully faded out when the camera is this close (m). */
  cameraFadeDistance?: number | null
  /** Pearl skin and crystal gloss: an additive matcap and a coloured rim; see `SheenParams`. */
  sheen?: { matcap: string | null; matcapLight: number; matcapShade: number; rimColor: number[] | null; rimStrength: number; rimWidth: number; rimSmooth: number; metal?: boolean } | null
  ash?: { colorDark: number[]; colorBright: number[]; dynamicParameterNames?: string[] | null } | null
  /** Foliage "Lut" materials (shaderProfile 'foliageLut'): DA.r picks the column of a colour table, a species row the line; see `FoliageLutParams`. */
  foliageLut?: { lut: string; lutNum: number; rowStart: number; rowsPerSlot: number; placeholderSpecies: boolean } | null
  uvTransform?: number[] | null; flipbook?: number[] | null; fresnel?: number[] | null; warnings?: string[] | null
  fxBaseNew?: FxBaseNewParams | null; characterShader?: CharacterShaderParams | null
}
export type Lod = {
  vertexCount: number; position: ArrayRef; normal?: ArrayRef | null; tangent?: ArrayRef | null; uvs?: ArrayRef[]; color?: ArrayRef | null
  skinIndex?: ArrayRef | null; skinWeight?: ArrayRef | null; index: ArrayRef; sections: { material: number; first: number; count: number }[]
  /** The LOD's number in the asset (stripped LODs are skipped, so it can exceed the position). */
  source?: number
}
export type BoneInfo = { name: string; parent: number; t: number[]; r: number[]; s: number[] }
export type MorphGroup = 'eye' | 'brow' | 'mouth' | 'other'
export type MorphInfo = { name: string; group: MorphGroup; index: ArrayRef; delta: ArrayRef }
export type ModelJson = {
  name: string; kind: 'static' | 'skeletal'; bounds: { min: number[]; max: number[] }
  materials: MaterialInfo[]; lods: Lod[]; bones?: BoneInfo[] | null; morphs?: MorphInfo[] | null
  /** Unreal RenderData.ScreenSize, one per LOD number (8). */
  screenSize?: number[] | null
  /** UStaticMesh.MinLOD: the lowest LOD number the game draws. */
  minLod?: number
}
export type TextureJson = {
  format: 'bc1' | 'bc3' | 'bc4' | 'bc5' | 'bc6h' | 'bc7' | 'rgba8'; srgb: boolean; normal: boolean; width: number; height: number
  /** Slices of a Texture2DArray; each mip holds them back to back. */
  layers?: number
  /** Size of the full texture when the host sent a smaller one. */
  fullWidth?: number; fullHeight?: number
  mips: { offset: number; length: number; width: number; height: number }[]
}
export type AnimJson = {
  name: string; duration: number; fps: number; frames: number; additive: 'none' | 'local' | 'mesh'
  bones: { name: string; t?: ArrayRef | null; r?: ArrayRef | null; s?: ArrayRef | null }[]
  curves?: { name: string; times: ArrayRef | number[]; values: ArrayRef | number[] }[] | null
}
