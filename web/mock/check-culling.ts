import assert from 'node:assert/strict'
import * as THREE from 'three'
import { OcclusionCuller, type OccluderEntry } from '../src/viewer/occlusion'

function makeWall(w: number, h: number, pos: [number, number, number]): OccluderEntry {
  // PlaneGeometry faces +Z with CCW front-facing triangles.
  const geometry = new THREE.PlaneGeometry(w, h)
  const matrixWorld = new THREE.Matrix4().makeTranslation(pos[0], pos[1], pos[2])
  geometry.computeBoundingSphere()
  const sphere = geometry.boundingSphere!.clone().applyMatrix4(matrixWorld)
  return { geometry, matrixWorld, sphere }
}

const cam = new THREE.PerspectiveCamera(60, 16 / 9, 0.1, 1000)
cam.position.set(0, 2, 0)
cam.lookAt(0, 2, -20)
cam.updateMatrixWorld(true)

const frustum = new THREE.Frustum().setFromProjectionMatrix(
  new THREE.Matrix4().multiplyMatrices(cam.projectionMatrix, new THREE.Matrix4().copy(cam.matrixWorld).invert()),
)

// 1. Solid wall at z = -20 (width 20 m, height 10 m)
const culler = new OcclusionCuller()
const wall = makeWall(20, 10, [0, 2, -20])
culler.build(cam, cam.position, frustum, [wall])

assert.equal(culler.occludersDrawn, 1, 'wall should be drawn as occluder')
assert.ok(culler.coveredPixels > 100, `expected > 100 covered pixels, got ${culler.coveredPixels}`)

// Behind the solid wall -> occluded
assert.equal(culler.isSphereOccluded(new THREE.Vector3(0, 2, -35), 2, cam.position), true, 'sphere behind wall must be occluded')
// In front of the wall -> visible
assert.equal(culler.isSphereOccluded(new THREE.Vector3(0, 2, -14), 1, cam.position), false, 'sphere in front of wall must be visible')
// To the side of the wall -> visible
assert.equal(culler.isSphereOccluded(new THREE.Vector3(14, 2, -35), 2, cam.position), false, 'sphere to the side of wall must be visible')
// Above the wall -> visible
assert.equal(culler.isSphereOccluded(new THREE.Vector3(0, 12, -35), 2, cam.position), false, 'sphere above wall must be visible')
// Within 12 m safety bubble -> never occluded
assert.equal(culler.isSphereOccluded(new THREE.Vector3(0, 2, -10), 1, cam.position), false, 'near camera sphere must never be occluded')

// 2. Open doorway / arch (left pillar, right pillar, top lintel with 4 m wide gap in the center)
const archCuller = new OcclusionCuller()
const leftPillar = makeWall(8, 10, [-6, 2, -20])
const rightPillar = makeWall(8, 10, [6, 2, -20])
const lintel = makeWall(4, 3, [0, 5.5, -20])
archCuller.build(cam, cam.position, frustum, [leftPillar, rightPillar, lintel])

assert.equal(archCuller.occludersDrawn, 3, 'all 3 arch pieces should be drawn')
assert.equal(
  archCuller.isSphereOccluded(new THREE.Vector3(0, 1, -35), 1.5, cam.position),
  false,
  'sphere visible through open doorway must NOT be occluded',
)
assert.equal(
  archCuller.isSphereOccluded(new THREE.Vector3(-8, 2, -35), 1.0, cam.position),
  true,
  'sphere behind solid left pillar must be occluded',
)

console.log('check-culling: all assertions passed', {
  wallPixels: culler.coveredPixels,
  archPixels: archCuller.coveredPixels,
})
