import type { Character } from './character'
import type { Clip } from './clip'

export type AdditiveLayer = { path: string; clip: Clip; weight: number; time: number }

/** Transport state for one character. */
export class Player {
  base: Clip | null = null
  time = 0
  playing = false
  loop = true
  speed = 1
  fadeSeconds = 0.25
  additive: AdditiveLayer[] = []
  private previous: { clip: Clip; time: number } | null = null
  private fade = 1

  play(clip: Clip | null) {
    const fading = clip && this.base && this.fadeSeconds > 0
    this.previous = fading ? { clip: this.base!, time: this.time } : null
    this.fade = fading ? 0 : 1
    this.base = clip
    this.time = 0
    this.playing = !!clip
  }

  toggle() {
    if (!this.base) return
    if (!this.playing && !this.loop && this.time >= this.base.duration) this.time = 0
    this.playing = !this.playing
  }

  update(character: Character, delta: number) {
    const step = this.playing ? delta * this.speed : 0
    this.time = this.advance(this.time, step, this.base)
    if (this.playing && this.base && !this.loop && this.time >= this.base.duration) this.playing = false
    if (this.previous) {
      this.previous.time = this.advance(this.previous.time, step, this.previous.clip)
      this.fade += delta / this.fadeSeconds
      if (this.fade >= 1) { this.previous = null; this.fade = 1 }
    }
    for (const layer of this.additive) layer.time = this.advance(layer.time, step, layer.clip, true)
    character.evaluate(
      this.base && { clip: this.base, time: this.time, weight: this.fade },
      this.previous && { ...this.previous, weight: 1 },
      this.base ? this.additive : [],
    )
  }

  private advance(time: number, step: number, clip: Clip | null, loop = this.loop) {
    if (!clip || clip.duration <= 0) return 0
    if (!step) return time
    time += step
    return loop ? time % clip.duration : Math.min(time, clip.duration)
  }

  seek(time: number) {
    this.time = Math.max(0, Math.min(time, this.base?.duration ?? 0))
    this.previous = null
    this.fade = 1
  }

  stepFrame(direction: number) {
    if (!this.base) return
    this.playing = false
    const last = Math.max(1, this.base.frames - 1), length = this.base.duration / last
    this.seek(Math.min(last, Math.max(0, Math.round(this.time / length) + direction)) * length)
  }
}
