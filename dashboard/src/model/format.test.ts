import { describe, expect, it } from 'vitest'
import { percent } from './format'

describe('percent', () => {
  it('drops trailing zeros', () => {
    expect(percent(0.9995)).toBe('99.95%')
    expect(percent(0.3, 0)).toBe('30%')
    expect(percent(0.0001)).toBe('0.01%')
  })
})
