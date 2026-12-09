import { describe, expect, it } from 'vitest'
import { NO_SNAPSHOT, loadFromFiles, type PickedFile } from './snapshot'

const file = (path: string, content: unknown): PickedFile => ({ path, text: async () => JSON.stringify(content) })

const snapshotFiles = (folder: string, id: string, createdAt: string): PickedFile[] => [
  file(`${folder}/graph.json`, { snapshotId: id, nodes: [], edges: [], evidence: [] }),
  file(`${folder}/findings.json`, { findings: [] }),
  file(`${folder}/coverage.json`, { mode: 'safe' }),
  file(`${folder}/manifest.json`, { snapshotId: id, input: 'App.sln', mode: 'safe', createdAt, status: 'complete', files: [] }),
]

describe('loadFromFiles', () => {
  it('loads a snapshot folder', async () => {
    const snapshot = await loadFromFiles(snapshotFiles('s_a', 's_a', '2026-12-01T10:00:00+00:00'))
    expect(snapshot.manifest?.snapshotId).toBe('s_a')
  })

  it('picks the newest snapshot when the .seamline folder holds several', async () => {
    const snapshot = await loadFromFiles([
      ...snapshotFiles('.seamline/snapshots/s_new', 's_new', '2026-12-09T10:00:00+00:00'),
      ...snapshotFiles('.seamline/snapshots/s_old', 's_old', '2026-12-01T10:00:00+00:00'),
      file('.seamline/latest.json', { id: 's_new' }),
    ])
    expect(snapshot.manifest?.snapshotId).toBe('s_new')
    expect((snapshot.graph as unknown as { snapshotId: string }).snapshotId).toBe('s_new')
  })

  it('accepts Windows separators', async () => {
    const files = snapshotFiles('.seamline/snapshots/s_w', 's_w', '2026-12-09T10:00:00+00:00').map((f) => ({ ...f, path: f.path.replace(/\//g, '\\') }))
    expect((await loadFromFiles(files)).manifest?.snapshotId).toBe('s_w')
  })

  it('explains what to pick when the folder has no snapshot', async () => {
    await expect(loadFromFiles([file('src/app.json', {})])).rejects.toThrow(NO_SNAPSHOT)
  })
})
