import type { ArrayRef, ArrayType } from '../src/viewer/binary.ts'

const constructors = { f32: Float32Array, u32: Uint32Array, u16: Uint16Array, u8: Uint8Array }

export class BlobBuilder {
  private parts: Buffer[] = []
  private size = 0

  bytes(data: Uint8Array) {
    const offset = this.size, pad = (4 - (data.byteLength % 4)) % 4
    this.parts.push(Buffer.from(data.buffer, data.byteOffset, data.byteLength), Buffer.alloc(pad))
    this.size += data.byteLength + pad
    return offset
  }

  add(type: ArrayType, values: ArrayLike<number>): ArrayRef {
    const data = constructors[type].from(values)
    return { offset: this.bytes(new Uint8Array(data.buffer)), count: data.length, type }
  }

  pack(magic: string, json: unknown) {
    const text = Buffer.from(JSON.stringify(json)), padded = Math.ceil(text.length / 4) * 4
    const head = Buffer.alloc(12 + padded, ' ')
    head.write(magic, 0, 'latin1')
    head.writeUInt32LE(1, 4)
    head.writeUInt32LE(padded, 8)
    text.copy(head, 12)
    return Buffer.concat([head, ...this.parts])
  }
}
