import type { ExtractionReport, Snapshot, SnapshotManifest } from './types'

export interface PickedFile {
  path: string
  text(): Promise<string>
}

export const NO_SNAPSHOT =
  'No snapshot was found in that folder. Pick the .seamline folder next to your solution, or one of its snapshots/s_… folders. If there is none, run seamline analyze first.'

export function picked(file: File): PickedFile {
  return { path: file.webkitRelativePath || file.name, text: () => file.text() }
}

export async function loadFromFiles(files: Iterable<PickedFile>): Promise<Snapshot> {
  const folders = new Map<string, Map<string, PickedFile>>()
  for (const file of files) {
    const path = file.path.replace(/\\/g, '/')
    const cut = path.lastIndexOf('/')
    const folder = cut < 0 ? '' : path.slice(0, cut)
    const name = path.slice(cut + 1)
    if (!folders.has(folder)) folders.set(folder, new Map())
    folders.get(folder)!.set(name, file)
  }

  const candidates = [...folders.values()].filter((f) => f.has('graph.json'))
  if (candidates.length === 0) throw new Error(NO_SNAPSHOT)

  const json = async <T>(file: PickedFile | undefined): Promise<T | undefined> =>
    file ? (JSON.parse(await file.text()) as T) : undefined

  const withManifests = await Promise.all(
    candidates.map(async (folder) => ({ folder, manifest: await json<SnapshotManifest>(folder.get('manifest.json')) })),
  )
  const { folder, manifest } = latest(withManifests)

  const extractions: ExtractionReport[] = []
  for (const [name, file] of folder) {
    if (name.startsWith('extraction-') && name.endsWith('.json')) extractions.push(JSON.parse(await file.text()))
  }
  return assemble(
    await json(folder.get('graph.json')),
    await json(folder.get('findings.json')),
    await json(folder.get('coverage.json')),
    await json(folder.get('metrics.json')),
    extractions,
    manifest,
    await json(folder.get('boundaries.json')),
  )
}

function latest<T extends { manifest?: SnapshotManifest }>(snapshots: T[]): T {
  return snapshots.reduce((best, next) =>
    (next.manifest?.createdAt ?? '') > (best.manifest?.createdAt ?? '') ? next : best,
  )
}

export async function loadFromUrl(base: string): Promise<Snapshot> {
  const get = async <T>(name: string): Promise<T | undefined> => {
    const response = await fetch(`${base}/${name}`)
    if (!response.ok || !(response.headers.get('content-type') ?? '').includes('json')) return undefined
    return (await response.json()) as T
  }
  const index = (await get<{ extractions: string[] }>('index.json')) ?? { extractions: [] }
  const extractions = (await Promise.all(index.extractions.map((name) => get<ExtractionReport>(name)))).filter(
    (e): e is ExtractionReport => e !== undefined,
  )
  return assemble(
    await get('graph.json'),
    await get('findings.json'),
    await get('coverage.json'),
    await get('metrics.json'),
    extractions,
    await get('manifest.json'),
    await get('boundaries.json'),
  )
}

export async function servedSnapshot(base: string): Promise<boolean> {
  try {
    const response = await fetch(`${base}/index.json`)
    return response.ok && (response.headers.get('content-type') ?? '').includes('json')
  } catch {
    return false
  }
}

function assemble(
  graph: Snapshot['graph'] | undefined,
  findings: Snapshot['findings'] | undefined,
  coverage: Snapshot['coverage'] | undefined,
  metrics: Snapshot['metrics'],
  extractions: ExtractionReport[],
  manifest: SnapshotManifest | undefined,
  boundaries?: Snapshot['boundaries'],
): Snapshot {
  if (!graph || !findings || !coverage) {
    throw new Error('This snapshot is incomplete: it needs graph.json, findings.json and coverage.json.')
  }
  return { graph, findings, coverage, metrics, extractions: extractions.sort((a, b) => a.module.localeCompare(b.module)), boundaries, manifest }
}
