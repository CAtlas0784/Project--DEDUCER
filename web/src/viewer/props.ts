import { get, getBinary, type AnimItem, type ModelItem, type Page } from '@/lib/api'
import { baseName, stem } from '@/lib/util'
import { Character } from './character'
import { parseClip, type Clip } from './clip'
import type { TextureStore } from './textures'

/** A weapon or other item held by the character, with its own skeleton and clips. */
export type Prop = {
  path: string; name: string; socket: string; visible: boolean
  /** The user picked show or hide, so clips no longer decide it. */
  chosen: boolean
  character: Character | null; error: string
  /** Clips made for this prop, by name. */
  clips: AnimItem[]
  clip: Clip | null
}

/** Where the game keeps the items of a character set: `<set>/Role/...` has `<set>/Weapon/...` beside it. */
export function propFolder(body: string) {
  const i = body.search(/\/Role\//i)
  if (i >= 0) return body.slice(0, i) + '/Weapon/'
  return body.slice(0, body.lastIndexOf('/') + 1)
}

/** Socket bones: the game names them Wp_* or soc_wp_*; a hand comes first. */
export function sockets(character: Character) {
  const names = character.bones.map((b) => b.name).filter((n) => /^(wp_|soc_wp)/i.test(n) && !/root|chest/i.test(n))
  const rank = (n: string) => (/hand_r$/i.test(n) ? 0 : /hand_l$/i.test(n) ? 1 : /hanger/i.test(n) ? 2 : 3)
  return names.sort((a, b) => rank(a) - rank(b) || a.localeCompare(b))
}

/** Items in the set's folder that are not already part of the body. */
export async function findProps(body: string, parts: string[], signal: AbortSignal) {
  const folder = propFolder(body)
  const page = await get<Page<ModelItem>>('models', { q: folder, kind: 'skeletal', limit: 60 }, signal)
  const taken = new Set(parts.map((p) => p.toLowerCase()))
  return page.items.filter((m) => m.path.toLowerCase().startsWith(folder.toLowerCase()) && !taken.has(m.path.toLowerCase())
    // Physics and skeleton helpers share the folder.
    && !/_(physics|skeleton)/i.test(m.path) && !/\/(face|hair|hat)\d*|_(face|hair|hat|body)\d*\./i.test(baseName(m.path)))
}

export async function loadProp(path: string, socket: string, textures: TextureStore, signal: AbortSignal): Promise<Prop> {
  const prop: Prop = { path, name: stem(path), socket, visible: true, chosen: false, character: null, error: '', clips: [], clip: null }
  try {
    const character = new Character(textures)
    await character.load([{ path, role: 'other' }], signal)
    character.evaluate(null)
    prop.character = character
    prop.clips = (await get<Page<AnimItem>>('anims', { model: path, limit: 200 }, signal)).items
  } catch (error) {
    if (signal.aborted) throw error
    prop.error = error instanceof Error ? error.message : String(error)
  }
  return prop
}

/** A prop clip that belongs to a body clip: `AN_X` pairs with `AN_X_Rifle01`. */
export function pairedClip(prop: Prop, bodyClip: string) {
  const name = stem(bodyClip).toLowerCase()
  return prop.clips.find((c) => c.name.toLowerCase().startsWith(name + '_')) ?? null
}

export async function readClip(path: string, signal?: AbortSignal) {
  return parseClip(await getBinary('anim', { path }, signal))
}

/**
 * Put a prop on a socket bone of the character, or hide it. A prop playing its own clip goes to the character's
 * origin instead, because those clips are made relative to the whole character, not to the hand.
 */
export function attach(prop: Prop, owner: Character) {
  const group = prop.character?.group
  if (!group) return
  const bone = prop.clip ? -1 : owner.boneIndex(prop.socket)
  const parent = bone >= 0 ? owner.bones[bone].node : owner.group
  if (group.parent !== parent) parent.add(group)
  group.position.set(0, 0, 0)
  group.quaternion.identity()
  group.visible = prop.visible
}

export const disposeProp = (prop: Prop) => {
  prop.character?.dispose()
  prop.character?.group.removeFromParent()
}
export const propTime = (clip: Clip, time: number) => (clip.duration > 0 ? ((time % clip.duration) + clip.duration) % clip.duration : 0)
