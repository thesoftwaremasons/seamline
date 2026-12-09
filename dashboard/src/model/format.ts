export function percent(ratio: number, maxDigits = 3): string {
  return `${Number((ratio * 100).toFixed(maxDigits))}%`
}
