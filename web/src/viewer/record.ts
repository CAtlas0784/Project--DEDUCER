import { AudioBufferSource, CanvasSource, Mp4OutputFormat, Output, QUALITY_HIGH, QUALITY_VERY_HIGH, StreamTarget, type StreamTargetChunk } from 'mediabunny'
import { url } from '@/lib/api'
import { textureMemory } from './textures'

export type RecordOptions = {
  canvas: HTMLCanvasElement
  name: string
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
 * Draws a timeline frame by frame and encodes it as H.264 and AAC in MP4, streaming chunks straight to disk so
 * long 4K exports do not accumulate gigabytes in RAM. Returns the saved file path.
 */
export async function record(o: RecordOptions): Promise<string> {
  let part = 0
  let savedPath = ''
  const writable = new WritableStream<StreamTargetChunk>({
    async write(chunk) {
      const response = await fetch(url('video', { name: o.name, part: part++, offset: chunk.position }), {
        method: 'POST',
        body: chunk.data,
        signal: o.signal,
      })
      const reply = await response.json().catch(() => ({}))
      if (!response.ok) throw new Error(reply.error ?? `HTTP ${response.status}`)
      savedPath = reply.path
    },
  })
  const target = new StreamTarget(writable, { chunked: true, chunkSize: 8 << 20 })
  const output = new Output({ format: new Mp4OutputFormat({ fastStart: false }), target })
  const video = new CanvasSource(o.canvas, { codec: 'avc', bitrate: QUALITY_VERY_HIGH, keyFrameInterval: 2 })
  output.addVideoTrack(video, { frameRate: o.fps })
  const audio = o.sound && new AudioBufferSource({ codec: 'aac', bitrate: QUALITY_HIGH })
  if (audio) output.addAudioTrack(audio)
  await output.start()
  // A recording must not show the small first picture of a texture: raise all to full size and stop evicting.
  const release = await textureMemory.hold()
  try {
    if (audio) await audio.add(o.sound!)
    const frames = Math.max(1, Math.round((o.to - o.from) * o.fps))
    let lastYield = performance.now()
    for (let i = 0; i < frames; i++) {
      o.signal.throwIfAborted()
      o.draw(o.from + i / o.fps)
      await video.add(i / o.fps, 1 / o.fps)
      // Let the page show progress and take a click on Cancel without stalling on timers every few frames.
      const now = performance.now()
      if (now - lastYield >= 50) {
        lastYield = now
        o.onProgress(i / frames)
        await new Promise((resolve) => setTimeout(resolve))
      }
    }
    await output.finalize()
  } catch (error) {
    await output.cancel()
    throw error
  } finally {
    release()
  }
  return savedPath
}
