import type { ExtractionReport, Snapshot } from './types'

export async function loadFromFiles(files: Iterable<File>): Promise<Snapshot> {
  const byName = new Map<string, File>()
  for (const file of files) byName.set(file.name, file)
  const read = async <T>(name: string): Promise<T | undefined> => {
    const file = byName.get(name)
    return file ? (JSON.parse(await file.text()) as T) : undefined
  }
  const extractions: ExtractionReport[] = []
  for (const [name, file] of byName) {
    if (name.startsWith('extraction-') && name.endsWith('.json')) extractions.push(JSON.parse(await file.text()))
  }
  return assemble(await read('graph.json'), await read('findings.json'), await read('coverage.json'), await read('metrics.json'), extractions)
}

export async function loadFromUrl(base: string): Promise<Snapshot> {
  const get = async <T>(name: string): Promise<T | undefined> => {
    const response = await fetch(`${base}/${name}`)
    return response.ok ? ((await response.json()) as T) : undefined
  }
  const index = (await get<{ extractions: string[] }>('index.json')) ?? { extractions: [] }
  const extractions = (await Promise.all(index.extractions.map((name) => get<ExtractionReport>(name)))).filter(
    (e): e is ExtractionReport => e !== undefined,
  )
  return assemble(await get('graph.json'), await get('findings.json'), await get('coverage.json'), await get('metrics.json'), extractions)
}

function assemble(
  graph: Snapshot['graph'] | undefined,
  findings: Snapshot['findings'] | undefined,
  coverage: Snapshot['coverage'] | undefined,
  metrics: Snapshot['metrics'],
  extractions: ExtractionReport[],
): Snapshot {
  if (!graph || !findings || !coverage) {
    throw new Error('A snapshot needs graph.json, findings.json and coverage.json.')
  }
  return { graph, findings, coverage, metrics, extractions: extractions.sort((a, b) => a.module.localeCompare(b.module)) }
}
