declare global {
  /** Live viewer objects, read by the app's self test. */
  interface Window {
    deducer?: Record<string, unknown>
    deducerCull?: {
      shown: number
      hidden: number
      frustumCulled?: number
      occlusionCulled?: number
      distanceCulled?: number
      instancesShown?: number
      instancesCulled?: number
      shadowCastersActive?: number
      shadowCastersCulled?: number
      occludersDrawn?: number
      occluderTris?: number
      cullMs?: number
    }
  }
}

export const cn = (...parts: (string | false | null | undefined)[]) => parts.filter(Boolean).join(' ')
export const baseName = (path: string) => path.slice(path.lastIndexOf('/') + 1)
export const stem = (path: string) => baseName(path).replace(/\.[^.]*$/, '')
export const num = (value: number) => value.toLocaleString('en-US')
export const errorText = (error: unknown) => (error instanceof Error ? error.message : String(error))
export const isAbort = (error: unknown) => error instanceof DOMException && error.name === 'AbortError'

export function bytes(value: number) {
  const units = ['B', 'KB', 'MB', 'GB']
  let unit = 0
  while (value >= 1024 && unit < units.length - 1) { value /= 1024; unit++ }
  return `${value.toFixed(unit && value < 100 ? 1 : 0)} ${units[unit]}`
}

export const clock = (seconds: number) =>
  `${Math.floor(seconds / 60)}:${(seconds % 60).toFixed(2).padStart(5, '0')}`

export function cellText(value: unknown): string {
  if (value === null || value === undefined) return ''
  // Table lists sit inside a message whose only field is "items".
  if (typeof value === 'object' && 'items' in value && Object.keys(value).length === 1) value = value.items
  return typeof value === 'object' ? JSON.stringify(value) : String(value)
}

/** Save a base64 data URL (or regular URL) as a file. Chromium drops a download from a data URL over about 2 MB, so data URLs go as a blob. */
export function download(data: string, name: string) {
  const link = document.createElement('a')
  let revoke = false
  if (data.startsWith('data:')) {
    const [head, body] = data.split(',')
    const bytes = Uint8Array.from(atob(body ?? ''), (c) => c.charCodeAt(0))
    link.href = URL.createObjectURL(new Blob([bytes], { type: head.slice(5).split(';')[0] }))
    revoke = true
  } else {
    link.href = data
  }
  link.download = name
  link.click()
  if (revoke) setTimeout(() => URL.revokeObjectURL(link.href), 60_000)
}
