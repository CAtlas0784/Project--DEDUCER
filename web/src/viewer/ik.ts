import { Quaternion, Vector3 } from 'three'

/** The bones a person poses by hand; the rest are twist, corrective, cloth, hair and socket helpers. */
export const MAIN_BONE = /^(pelvis|spine_\d+|neck_\d+|head|jaw(_01)?|(clavicle|upperarm|lowerarm|hand|thigh|calf|foot|ball)_[lr]|(thumb|index|middle|ring|pinky)_?0[1-3]_[lr]|tail_\d+)$/i

/** World transforms of a two-bone limb when a drag starts. */
export type LimbStart = {
  a: Vector3; b: Vector3; c: Vector3
  parent: Quaternion; upper: Quaternion; lower: Quaternion
}

const perpendicular = (v: Vector3, axis: Vector3) => v.addScaledVector(axis, -v.dot(axis))

/**
 * Bend a two-bone limb (a-b-c) so that c reaches `target`. The joint b points towards `pole`, turned about
 * the limb by as much as it is turned now. Returns local rotations, and the end joint's new world rotation.
 */
export function solveLimb(start: LimbStart, target: Vector3, pole: Vector3) {
  const { a, b, c } = start
  const first = a.distanceTo(b), second = b.distanceTo(c)
  const reach = target.clone().sub(a)
  const length = Math.min(Math.max(reach.length(), Math.abs(first - second) + first * 0.01), (first + second) * 0.9999)
  const to = reach.lengthSq() > 1e-12 ? reach.normalize() : c.clone().sub(a).normalize()

  const now = c.clone().sub(a).normalize()
  // How far the joint is turned about the limb away from the pole; a straight limb has no turn of its own.
  const bend = perpendicular(b.clone().sub(a), now), natural = perpendicular(pole.clone(), now)
  const twist = bend.length() < first * 0.03 ? 0 : Math.atan2(natural.clone().cross(bend).dot(now), natural.dot(bend))
  const side = perpendicular(pole.clone(), to)
  if (side.lengthSq() < 1e-8) perpendicular(side.set(0, 1, 0), to)
  side.normalize().applyAxisAngle(to, twist)

  const cos = Math.min(1, Math.max(-1, (first * first + length * length - second * second) / (2 * first * length)))
  const joint = a.clone().addScaledVector(to, first * cos).addScaledVector(side, first * Math.sqrt(1 - cos * cos))
  const end = a.clone().addScaledVector(to, length)

  const turnUpper = new Quaternion().setFromUnitVectors(b.clone().sub(a).normalize(), joint.clone().sub(a).normalize())
  const upper = turnUpper.clone().multiply(start.upper)
  const turnLower = new Quaternion().setFromUnitVectors(
    c.clone().sub(b).applyQuaternion(turnUpper).normalize(), end.clone().sub(joint).normalize())
  const lower = turnLower.multiply(turnUpper).multiply(start.lower)
  return {
    upper: start.parent.clone().invert().multiply(upper).normalize(),
    lower: upper.clone().invert().multiply(lower).normalize(),
    lowerWorld: lower,
  }
}

/** Point one bone (a-b) at `target`, as when an elbow or a knee is dragged. Returns its local rotation. */
export function aimBone(start: LimbStart, target: Vector3) {
  const turn = new Quaternion().setFromUnitVectors(start.b.clone().sub(start.a).normalize(), target.clone().sub(start.a).normalize())
  return start.parent.clone().invert().multiply(turn.multiply(start.upper)).normalize()
}
