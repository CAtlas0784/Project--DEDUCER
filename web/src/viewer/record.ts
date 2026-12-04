import { AudioBufferSource, BufferTarget, CanvasSource, Mp4OutputFormat, Output, QUALITY_HIGH, QUALITY_VERY_HIGH } from 'mediabunny'
import { url } from '@/lib/api'

export type RecordOptions = {
  canvas: HTMLCanvasElement
  /** Clock times, in seconds. */
  from: number
  to: number
  fps: number
  /** Puts the picture of one moment on the canvas. */
  draw: (time: number) => void
  sound: AudioBuffer | null
  /** 0 to 1. */
  onProgress: (done: number) => void
  signal: AbortSignal
}

/**
 * Draws a timeline frame by frame and encodes it as H.264 and AAC in MP4, inside the browser. Frames are stepped, not
 * captured as they play, so a heavy scene takes longer but loses no frames.
 */
export async function record(o: RecordOptions): Promise<ArrayBuffer> {
  const target = new BufferTarget()
  const output = new Output({ format: new Mp4OutputFormat({ fastStart: 'in-memory' }), target })
  const video = new CanvasSource(o.canvas, { codec: 'avc', bitrate: QUALITY_VERY_HIGH, keyFrameInterval: 2 })
  output.addVideoTrack(video, { frameRate: o.fps })
  const audio = o.sound && new AudioBufferSource({ codec: 'aac', bitrate: QUALITY_HIGH })
  if (audio) output.addAudioTrack(audio)
  await output.start()
  try {
    if (audio) await audio.add(o.sound!)
    const frames = Math.max(1, Math.round((o.to - o.from) * o.fps))
    for (let i = 0; i < frames; i++) {
      o.signal.throwIfAborted()
      o.draw(o.from + i / o.fps)
      await video.add(i / o.fps, 1 / o.fps)
      // Let the page show progress and take a click on Cancel.
      if (i % 8 === 0) {
        o.onProgress(i / frames)
        await new Promise((resolve) => setTimeout(resolve))
      }
    }
    await output.finalize()
  } catch (error) {
    await output.cancel()
    throw error
  }
  return target.buffer!
}

/** Saves the file under output/videos in pieces, since one request that big is slow to pass; returns its full path. */
export async function saveVideo(name: string, data: ArrayBuffer, signal: AbortSignal) {
  const piece = 8 << 20
  let path = ''
  for (let part = 0, at = 0; part === 0 || at < data.byteLength; part++, at += piece) {
    const response = await fetch(url('video', { name, part }), { method: 'POST', body: data.slice(at, at + piece), signal })
    const reply = await response.json().catch(() => ({}))
    if (!response.ok) throw new Error(reply.error ?? `HTTP ${response.status}`)
    path = reply.path
  }
  return path
}
