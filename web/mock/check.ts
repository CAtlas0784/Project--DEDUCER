import assert from 'node:assert/strict'
import { Quaternion, Vector3 } from 'three'
import { Container, type ModelJson, type TextureJson } from '../src/viewer/binary.ts'
import { parseClip } from '../src/viewer/clip.ts'
import { addClip, mirrorName, mirrorOffset, newOffset, Pose, PoseEdits, sampleClip } from '../src/viewer/pose.ts'
import { clips, danm, models, skeleton } from './rig.ts'
import { dtex, png, textures } from './textures.ts'

const buffer = (b: Buffer) => b.buffer.slice(b.byteOffset, b.byteOffset + b.byteLength) as ArrayBuffer

for (const [path, build] of Object.entries(models)) {
  const file = new Container<ModelJson>(buffer(build()), 'DMDL')
  for (const lod of file.json.lods) {
    const p = file.array(lod.position, lod.vertexCount * 3), n = file.array(lod.normal!), index = file.array(lod.index)
    assert.ok(index.every((i) => i < lod.vertexCount), path)
    assert.equal(lod.sections.reduce((sum, s) => sum + s.count, 0), lod.index.count)
    let outward = 0
    for (let i = 0; i < index.length; i += 3) {
      const [a, b, c] = [0, 1, 2].map((k) => new Vector3().fromArray(p, index[i + k] * 3))
      const normal = [0, 1, 2].reduce((sum, k) => sum.add(new Vector3().fromArray(n, index[i + k] * 3)), new Vector3())
      if (b.sub(a).cross(c.sub(a)).dot(normal) > 0) outward++
    }
    assert.ok(outward > (index.length / 3) * 0.99, `${path}: ${outward} of ${index.length / 3} faces point out`)
  }
  for (const m of file.json.morphs ?? []) file.array(m.delta, m.index.count * 3)
}

for (const name of Object.keys(textures)) {
  const file = new Container<TextureJson>(buffer(dtex(name)!), 'DTEX')
  for (const m of file.json.mips) assert.equal(file.bytes(m.offset, m.length).length, m.length)
  assert.equal(png(name)!.subarray(1, 4).toString(), 'PNG')
}

const bones = skeleton(() => true), parents = Int32Array.from(bones, (b) => b.parent)
for (const name of Object.keys(clips)) {
  const clip = parseClip(buffer(danm(name)!)), pose = new Pose(bones.length)
  const map = Int32Array.from(clip.bones, (b) => bones.findIndex((x) => x.name === b.name))
  assert.ok(map.every((i) => i >= 0))
  if (clip.additive === 'none') sampleClip(clip, map, clip.duration / 3, pose)
  else addClip(clip, map, clip.duration / 4, 1, pose, parents)
  assert.ok(map.some((i, k) => clip.bones[k].r && Math.abs(pose.r[i * 4 + 3]) < 0.9999), name)
  assert.ok(pose.r.every(Number.isFinite))
}

assert.equal(mirrorName('upperarm_l'), 'upperarm_r')
assert.equal(mirrorName('Eye_Close_R'), 'Eye_Close_L')
assert.equal(mirrorName('spine_01'), null)

const edits = new PoseEdits()
edits.offset('head').r.setFromAxisAngle(new Vector3(0, 1, 0), 0.5)
edits.morphs.set('Mouth_Open', 0.7)
edits.commit()
edits.undo()
assert.equal(Object.keys(edits.data().bones).length, 0)
edits.redo()
const copy = new PoseEdits()
copy.restore(JSON.parse(edits.text()))
assert.equal(copy.text(), edits.text())

// Mirroring there and back returns the same offset.
const frame = (world: Quaternion) => ({ world, parent: new Quaternion() })
const left = frame(new Quaternion(0.1, 0.2, 0.3, 0.9).normalize()), right = frame(new Quaternion(0, 0, 1, 0)), axis = new Vector3(1, 0, 0)
const start = { ...newOffset(), r: new Quaternion(0.2, -0.1, 0.4, 0.8).normalize() }
const back = mirrorOffset(mirrorOffset(start, left, right, axis), right, left, axis)
assert.ok(Math.abs(back.r.dot(start.r)) > 0.999999)

console.log(`ok: ${Object.keys(models).length} models, ${Object.keys(textures).length} textures, ${Object.keys(clips).length} clips, pose maths`)
