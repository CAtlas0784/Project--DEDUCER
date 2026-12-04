declare global {
  /** Live viewer objects, read by the app's self test. */
  interface Window { deducer?: Record<string, unknown> }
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

export function download(href: string, name: string) {
  const link = document.createElement('a')
  link.href = href
  link.download = name
  link.click()
}
