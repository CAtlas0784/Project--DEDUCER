import { crc32, deflateSync } from 'node:zlib'
import { BlobBuilder } from './container.ts'

type Pixel = (u: number, v: number) => number[]
const size = 64

const checker = (a: number[], b: number[]): Pixel => (u, v) => ((Math.floor(u * 8) + Math.floor(v * 8)) % 2 ? a : b)

export const textures: Record<string, { format: 'rgba8' | 'bc1' | 'bc5'; pixel: Pixel }> = {
  T_Skin: { format: 'rgba8', pixel: checker([226, 180, 156, 255], [214, 166, 142, 255]) },
  T_Cloth: { format: 'bc1', pixel: checker([70, 96, 150, 255], [58, 78, 126, 255]) },
  T_Hair: { format: 'rgba8', pixel: (u) => [92, 62, 48, (u * 16) % 1 > 0.2 ? 255 : 0] },
  T_Glass: { format: 'rgba8', pixel: () => [140, 200, 255, 110] },
  T_Bump_N: { format: 'bc5', pixel: (u, v) => [127.5 + 90 * Math.sin(u * 50), 127.5 + 90 * Math.sin(v * 50), 255] },
  T_Metal_MRA: { format: 'rgba8', pixel: checker([255, 60, 255, 255], [0, 200, 255, 255]) },
}

const rgb565 = ([r, g, b]: number[]) => ((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3)

/** Two end points plus the nearest of eight steps per texel. */
function bc4(values: number[]) {
  const hi = Math.max(...values), lo = Math.min(...values)
  const steps = [hi, lo, ...[1, 2, 3, 4, 5, 6].map((i) => ((7 - i) * hi + i * lo) / 7)]
  let bits = 0n
  if (hi !== lo) values.forEach((v, i) => {
    const best = steps.reduce((b, s, k) => (Math.abs(s - v) < Math.abs(steps[b] - v) ? k : b), 0)
    bits |= BigInt(best) << BigInt(i * 3)
  })
  const block = Buffer.alloc(8)
  block[0] = hi
  block[1] = lo
  for (let i = 0; i < 6; i++) block[2 + i] = Number((bits >> BigInt(i * 8)) & 255n)
  return block
}

function encode(format: string, pixel: Pixel, n: number) {
  const at = (x: number, y: number) => pixel((x + 0.5) / n, (y + 0.5) / n).map((v) => Math.max(0, Math.min(255, Math.round(v))))
  if (format === 'rgba8') return Buffer.from(Array.from({ length: n * n }, (_, i) => [...at(i % n, Math.floor(i / n)), 255].slice(0, 4)).flat())
  const blocks: Buffer[] = []
  for (let y = 0; y < n; y += 4) for (let x = 0; x < n; x += 4) {
    const texels = Array.from({ length: 16 }, (_, i) => at(Math.min(n - 1, x + (i % 4)), Math.min(n - 1, y + (i >> 2))))
    if (format === 'bc5') { blocks.push(bc4(texels.map((t) => t[0])), bc4(texels.map((t) => t[1]))); continue }
    const block = Buffer.alloc(8)
    block.writeUInt16LE(rgb565(texels[0]), 0)
    block.writeUInt16LE(rgb565(texels[0]), 2)
    blocks.push(block)
  }
  return Buffer.concat(blocks)
}

const find = (path: string) => textures[path.slice(path.lastIndexOf('/') + 1).replace(/\..*/, '')]

export function dtex(path: string) {
  const t = find(path)
  if (!t) return null
  const blob = new BlobBuilder(), mips: object[] = []
  for (let n = size; n >= 1; n >>= 1) {
    const data = encode(t.format, t.pixel, n)
    mips.push({ offset: blob.bytes(data), length: data.length, width: n, height: n })
  }
  return blob.pack('DTEX', { format: t.format, srgb: t.format !== 'bc5', normal: t.format === 'bc5', width: size, height: size, mips })
}

export function png(path: string) {
  const t = find(path)
  if (!t) return null
  const pixels = encode('rgba8', t.pixel, size)
  const raw = Buffer.concat(Array.from({ length: size }, (_, y) => [Buffer.of(0), pixels.subarray(y * size * 4, (y + 1) * size * 4)]).flat())
  const chunk = (type: string, data: Buffer) => {
    const body = Buffer.concat([Buffer.from(type, 'latin1'), data]), out = Buffer.alloc(body.length + 8)
    out.writeUInt32BE(data.length, 0)
    body.copy(out, 4)
    out.writeUInt32BE(crc32(body), body.length + 4)
    return out
  }
  const head = Buffer.alloc(13)
  head.writeUInt32BE(size, 0)
  head.writeUInt32BE(size, 4)
  head.set([8, 6], 8)
  return Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', head), chunk('IDAT', deflateSync(raw)), chunk('IEND', Buffer.alloc(0))])
}
