import { getBinary, type AudioCue } from '@/lib/api'

export type CueKind = AudioCue['kind']

/** The voice language the user picked last. */
export const voiceKey = 'deducer.voice'

/**
 * Plays the cues of a timeline or video in step with its own clock. The clock stays the master: each frame says
 * where it is, and a source starts at the right offset or stops when the time jumps.
 */
export class CuePlayer {
  cues: AudioCue[] = []
  muted = new Set<CueKind>()
  /** Errors by path, for files that could not be decoded. */
  errors = new Map<string, string>()
  private ctx: AudioContext | null = null
  private gain: GainNode | null = null
  private buffers = new Map<string, AudioBuffer | null>()
  private loading = new Map<string, Promise<void>>()
  private sources = new Map<AudioCue, AudioBufferSourceNode>()
  private last = { time: 0, at: 0, rate: 1, running: false }
  private abort = new AbortController()
  private level = 1

  get volume() { return this.level }
  set volume(value: number) {
    this.level = Math.max(0, Math.min(1, value))
    if (this.gain) this.gain.gain.value = this.level
  }

  /** Browsers keep a new AudioContext silent until a click or key press; call this from one. */
  resume() {
    if (!this.ctx) {
      this.ctx = new AudioContext()
      this.gain = this.ctx.createGain()
      this.gain.gain.value = this.level
      this.gain.connect(this.ctx.destination)
      for (const cue of this.cues) this.load(cue)
    }
    void this.ctx.resume()
  }

  get state() { return this.ctx?.state ?? 'none' }

  setCues(cues: AudioCue[]) {
    this.stopAll()
    this.cues = cues
    if (this.ctx) for (const cue of cues) this.load(cue)
  }

  /** Seconds the cue lasts: the file's length once known, the table's until then. */
  length(cue: AudioCue) {
    const buffer = cue.path ? this.buffers.get(cue.path) : null
    return buffer ? buffer.duration : Math.max(cue.duration, 0.3)
  }

  /** Call every frame with the clock's time; `rate` is its speed. */
  update(time: number, running: boolean, rate = 1) {
    const ctx = this.ctx, now = performance.now() / 1000
    const expected = this.last.time + (now - this.last.at) * this.last.rate
    // A seek, a speed change or a pause restarts every source from the new place.
    if (!running || !this.last.running || rate !== this.last.rate || Math.abs(time - expected) > 0.25) this.stopAll()
    this.last = { time, at: now, rate, running }
    if (!running || !ctx || ctx.state !== 'running') return
    for (const cue of this.cues) {
      const offset = time - cue.time
      const inside = offset >= 0 && offset < this.length(cue) && !this.muted.has(cue.kind) && cue.readable && !!cue.path
      const source = this.sources.get(cue)
      if (!inside) {
        if (source) this.stop(cue)
        continue
      }
      const buffer = this.buffers.get(cue.path!)
      if (source || !buffer) continue
      const node = ctx.createBufferSource()
      node.buffer = buffer
      node.playbackRate.value = rate
      node.connect(this.gain!)
      node.onended = () => { if (this.sources.get(cue) === node) this.sources.delete(cue) }
      node.start(0, offset)
      this.sources.set(cue, node)
    }
  }

  /** Cues sounding now, for subtitles and the lanes. */
  active(time: number) {
    return this.cues.filter((c) => time >= c.time && time < c.time + this.length(c))
  }

  stopAll() {
    for (const cue of [...this.sources.keys()]) this.stop(cue)
  }

  dispose() {
    this.abort.abort()
    this.stopAll()
    void this.ctx?.close()
    this.ctx = null
  }

  private stop(cue: AudioCue) {
    const node = this.sources.get(cue)
    this.sources.delete(cue)
    try { node?.stop() } catch { /* never started */ }
    node?.disconnect()
  }

  private load(cue: AudioCue) {
    const path = cue.path
    if (!path || !cue.readable || this.buffers.has(path) || this.loading.has(path)) return
    const job = getBinary('audio/wav', { path }, this.abort.signal)
      .then((data) => this.ctx!.decodeAudioData(data))
      .then((buffer) => { this.buffers.set(path, buffer) })
      .catch((error: unknown) => {
        if (this.abort.signal.aborted) return
        this.buffers.set(path, null)
        this.errors.set(path, error instanceof Error ? error.message : String(error))
      })
      .finally(() => this.loading.delete(path))
    this.loading.set(path, job)
  }
}
