export const seriesLight = ['#257de0', '#f47230', '#00b894', '#f2a600', '#ee7fac', '#008a17', '#6a4ce2', '#ec4647']
export const seriesDark = ['#338ced', '#e76624', '#00a888', '#d28e05', '#e24d8b', '#0aac23', '#9887ef', '#eb6263']
export const otherColor = { light: '#9c9c9c', dark: '#6b6b6b' }

export const status = {
  info: '#257de0',
  minor: '#fbb315',
  major: '#f18a59',
  critical: '#dc3c3d',
} as const

export function seriesColor(index: number, dark: boolean): string {
  const palette = dark ? seriesDark : seriesLight
  return index < palette.length ? palette[index] : dark ? otherColor.dark : otherColor.light
}
