import * as THREE from 'three'
import type { OrbitControls } from 'three/examples/jsm/controls/OrbitControls.js'

/** Camera shortcuts shared by every 3D page. Key positions are used, so they also work with a Thai keyboard. */
export function cameraKey(e: KeyboardEvent, nav: Navigator, focus: () => void, toggleLock: () => void) {
  if (e.altKey && e.code === 'KeyZ') nav.back()
  else if (e.ctrlKey || e.altKey || nav.flying) return false
  else if (e.code === 'KeyF') focus()
  else if (e.code === 'KeyL') toggleLock()
  else if (e.code === 'Home') nav.home()
  else if (viewKeys[e.code]) nav.view(viewKeys[e.code])
  else return false
  e.preventDefault()
  return true
}
/** True while the key belongs to a text field. Number boxes give Ctrl shortcuts back to the page. */
export function typing(e: KeyboardEvent) {
  const target = e.target as HTMLElement, number = target.matches('input[inputmode=decimal]')
  if (number && e.ctrlKey && /^Key[ZY]$/.test(e.code)) { target.blur(); return false }
  return target.matches('select, textarea, input:not([type=range]):not([type=checkbox])')
}

export type View = 'front' | 'back' | 'left' | 'right' | 'top' | 'bottom'
const directions: Record<View, [number, number, number]> = {
  front: [0, 0, 1], back: [0, 0, -1], left: [1, 0, 0], right: [-1, 0, 0], top: [0, 1, 1e-4], bottom: [0, -1, 1e-4],
}
const viewKeys: Record<string, View> = { Numpad1: 'front', Numpad3: 'right', Numpad7: 'top', Numpad9: 'back' }
const moves: Record<string, [number, number, number]> = {
  KeyW: [0, 0, -1], KeyS: [0, 0, 1], KeyA: [-1, 0, 0], KeyD: [1, 0, 0], KeyQ: [0, -1, 0], KeyE: [0, 1, 0],
  ArrowUp: [0, 0, -1], ArrowDown: [0, 0, 1], ArrowLeft: [-1, 0, 0], ArrowRight: [1, 0, 0], PageUp: [0, 1, 0], PageDown: [0, -1, 0],
}
export const speeds = [0.05, 0.1, 0.25, 0.5, 1, 2, 5, 10, 25]
type Spot = { arm: THREE.Vector3; target: THREE.Vector3 }

/**
 * Free camera. Left drag orbits, middle drag pans, the wheel zooms. Holding the right button looks around and lets
 * WASD, Q and E fly, with Shift for speed; the arrow keys and Page Up / Down move at any time.
 */
export class Navigator {
  /** A point to stay with, or null. */
  follow: () => THREE.Vector3 | null = () => null
  onSpeed: () => void = () => {}
  flying = false
  private camera: THREE.PerspectiveCamera
  private orbit: OrbitControls
  private keys = new Set<string>()
  private anchor = new THREE.Vector3()
  private following = false
  private past: Spot[] = []
  private start: Spot | null = null
  private stop = new AbortController()
  private rate = 1

  constructor(camera: THREE.PerspectiveCamera, orbit: OrbitControls, canvas: HTMLElement) {
    this.camera = camera
    this.orbit = orbit
    orbit.mouseButtons = { LEFT: THREE.MOUSE.ROTATE, MIDDLE: THREE.MOUSE.PAN, RIGHT: null }
    this.speed = Number(localStorage.getItem('cameraSpeed')) || 1
    let wheel = 0
    orbit.addEventListener('start', () => {
      // One wheel turn fires many starts; keep one view for it.
      if (performance.now() - wheel > 600) this.remember()
      wheel = performance.now()
    })
    const { signal } = this.stop
    // The wheel sets the speed while flying, and zooms otherwise.
    canvas.addEventListener('wheel', (e) => {
      if (!this.flying) return
      e.preventDefault()
      e.stopImmediatePropagation()
      const n = speeds.findIndex((s) => s >= this.speed - 1e-6)
      this.speed = speeds[Math.min(speeds.length - 1, Math.max(0, n + (e.deltaY < 0 ? 1 : -1)))]
      this.onSpeed()
    }, { signal, capture: true, passive: false })
    canvas.addEventListener('contextmenu', (e) => e.preventDefault(), { signal })
    canvas.addEventListener('pointerdown', (e) => {
      if (document.activeElement instanceof HTMLElement) document.activeElement.blur()
      if (e.button !== 2) return
      this.remember()
      this.flying = true
      canvas.setPointerCapture(e.pointerId)
    }, { signal })
    canvas.addEventListener('pointermove', (e) => { if (this.flying && e.buttons & 2) this.look(e.movementX, e.movementY) }, { signal })
    const land = () => { this.flying = false }
    canvas.addEventListener('pointerup', (e) => { if (e.button === 2) land() }, { signal })
    canvas.addEventListener('pointercancel', land, { signal })
    const release = () => { land(); this.keys.clear() }
    addEventListener('blur', release, { signal })
    addEventListener('keyup', (e) => this.keys.delete(e.code), { signal })
    addEventListener('keydown', (e) => {
      if (!moves[e.code] || e.ctrlKey || e.altKey) return
      const arrow = !e.code.startsWith('Key')
      if (arrow ? (e.target as HTMLElement).closest('input, select, textarea, [role=slider], [role=grid]') : !this.flying) return
      e.preventDefault()
      if (arrow && !e.repeat && !this.flying) this.remember()
      this.keys.add(e.code)
    }, { signal })
    addEventListener('keydown', (e) => { if (e.key === 'Shift') this.keys.add('Shift') }, { signal })
    addEventListener('keyup', (e) => { if (e.key === 'Shift') this.keys.delete('Shift') }, { signal })
  }

  get speed() { return this.rate }
  set speed(value: number) {
    this.rate = value
    localStorage.setItem('cameraSpeed', String(value))
    this.orbit.rotateSpeed = 0.6 * Math.min(value, 2)
    this.orbit.zoomSpeed = 0.5 * Math.min(value, 3)
    this.orbit.panSpeed = 0.7 * Math.min(value, 3)
  }
  private get origin() { return this.following ? this.anchor : new THREE.Vector3() }
  private spot(): Spot { return { arm: this.camera.position.clone().sub(this.orbit.target), target: this.orbit.target.clone().sub(this.origin) } }
  private go(spot: Spot) {
    this.orbit.target.copy(spot.target).add(this.origin)
    this.camera.position.copy(this.orbit.target).add(spot.arm)
    this.orbit.update()
  }
  remember() {
    this.past.push(this.spot())
    if (this.past.length > 100) this.past.shift()
  }
  back() {
    const spot = this.past.pop()
    if (spot) this.go(spot)
  }
  setHome() {
    this.following = false
    this.past = []
    this.sync()
    this.start = this.spot()
  }
  home() {
    if (!this.start) return
    this.remember()
    this.go(this.start)
  }

  /** Put a point in the middle, from the same side. */
  lookAt(point: THREE.Vector3, distance?: number) {
    this.remember()
    const arm = this.camera.position.clone().sub(this.orbit.target)
    if (distance) arm.setLength(distance)
    this.sync()
    this.go({ arm, target: point.clone().sub(this.origin) })
  }
  view(name: View) {
    this.remember()
    const { arm, target } = this.spot()
    this.go({ arm: new THREE.Vector3(...directions[name]).setLength(arm.length()), target })
  }
  /** Continue from another camera. */
  take(other: THREE.PerspectiveCamera, reach = 3) {
    this.remember()
    other.updateWorldMatrix(true, false)
    const forward = new THREE.Vector3(0, 0, -1).transformDirection(other.matrixWorld)
    this.camera.position.setFromMatrixPosition(other.matrixWorld)
    this.orbit.target.copy(this.camera.position).addScaledVector(forward, reach)
    this.orbit.update()
  }

  private look(dx: number, dy: number) {
    const arm = this.orbit.target.clone().sub(this.camera.position), s = new THREE.Spherical().setFromVector3(arm)
    s.theta -= dx * 0.0025 * Math.min(this.speed, 2)
    s.phi = Math.min(Math.PI - 0.02, Math.max(0.02, s.phi + dy * 0.0025 * Math.min(this.speed, 2)))
    this.orbit.target.copy(this.camera.position).add(arm.setFromSpherical(s))
  }

  private sync() {
    const point = this.follow()
    if (point) this.anchor.copy(point)
    this.following = !!point
  }

  update(delta: number) {
    const point = this.follow()
    if (point && this.following) {
      const shift = point.clone().sub(this.anchor)
      this.camera.position.add(shift)
      this.orbit.target.add(shift)
    }
    this.sync()
    const step = new THREE.Vector3()
    for (const key of this.keys) if (moves[key]) step.add(new THREE.Vector3(...moves[key]))
    if (!step.lengthSq()) return
    const up = step.y
    step.setY(0).applyQuaternion(this.camera.quaternion).add(new THREE.Vector3(0, up, 0))
    // Metres per second; small models get small steps, and far targets do not make it race.
    const reach = THREE.MathUtils.clamp(this.camera.position.distanceTo(this.orbit.target), 0.2, 5)
    step.setLength(reach * 0.4 * this.speed * delta * (this.keys.has('Shift') ? 4 : 1))
    this.camera.position.add(step)
    this.orbit.target.add(step)
  }

  dispose() { this.stop.abort() }
}
