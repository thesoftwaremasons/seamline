import type { BoundaryReport } from './types'

export const UNCLUSTERED = 'Unclustered'

export function candidateOf(report: BoundaryReport): Map<string, string> {
  const result = new Map<string, string>()
  for (const candidate of report.candidates) {
    for (const member of candidate.members) result.set(member.id, candidate.name)
  }
  for (const member of report.unclustered) result.set(member.id, UNCLUSTERED)
  return result
}

export function candidateOrder(report: BoundaryReport): Map<string, number> {
  return new Map([...report.candidates.map((c, i) => [c.name, i] as const), [UNCLUSTERED, report.candidates.length]])
}
