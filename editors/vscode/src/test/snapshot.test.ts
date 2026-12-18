import * as assert from 'node:assert/strict';
import * as fs from 'node:fs';
import * as os from 'node:os';
import * as path from 'node:path';
import { test } from 'node:test';
import { describe, findSnapshotFolders, loadSnapshot, parseDashboardAddress } from '../snapshot';

function writeSnapshot(root: string): string {
  const seamline = path.join(root, 'app', '.seamline');
  const directory = path.join(seamline, 'snapshots', 's_1');
  fs.mkdirSync(directory, { recursive: true });
  fs.writeFileSync(path.join(seamline, 'latest.json'), JSON.stringify({ id: 's_1', path: 'snapshots/s_1' }));
  const span = (file: string, line: number) => ({ file, startLine: line, startColumn: 5, endLine: line, endColumn: 20 });
  fs.writeFileSync(
    path.join(directory, 'graph.json'),
    JSON.stringify({
      evidence: [
        { id: 'e1', location: span('src/A.cs', 3) },
        { id: 'e2', location: span('src/B.cs', 7) },
        { id: 'e3', location: span('src/A.cs', 3) },
        { id: 'e4' },
      ],
    }),
  );
  fs.writeFileSync(
    path.join(directory, 'findings.json'),
    JSON.stringify({
      findings: [
        { id: 'f1', ruleId: 'SL-CYCLE-001', title: 'Namespace dependency cycle (2 members)', severity: 'major', message: 'A → B → A', evidence: ['e1', 'e2', 'e3'] },
        { id: 'f2', ruleId: 'SL-DATA-001', title: 'Database query inside a loop', severity: 'major', message: 'reads stock', evidence: ['e2'], remediation: 'Load once.' },
        { id: 'f3', ruleId: 'SL-COV-001', title: 'Project failed to load', severity: 'major', message: 'Broken', evidence: ['e4'] },
      ],
    }),
  );
  fs.writeFileSync(
    path.join(directory, 'extraction-shop.inventory.json'),
    JSON.stringify({ findings: [{ id: 'x1', ruleId: 'SL-EXT-001', title: 'Call in a loop would cross the network', severity: 'major', message: 'N+1 over HTTP', evidence: ['e1'] }] }),
  );
  return seamline;
}

test('findings become problems at their evidence locations', () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'seamline-'));
  const seamline = writeSnapshot(root);

  assert.deepEqual(findSnapshotFolders(root), [seamline]);
  const snapshot = loadSnapshot(seamline);

  assert.equal(snapshot.id, 's_1');
  assert.equal(snapshot.findings, 3);
  assert.deepEqual(snapshot.problems.map(p => p.findingId), ['f1', 'f2', 'x1']);
  const cycle = snapshot.problems[0];
  assert.equal(cycle.span.file, path.join(root, 'app', 'src', 'A.cs'));
  assert.equal(cycle.related.length, 1);
  assert.equal(describe(snapshot.problems[1]), 'Database query inside a loop: reads stock\nSuggested fix: Load once.');
});

test('the dashboard address is read from the command output', () => {
  assert.equal(parseDashboardAddress('Serving snapshot s_1 from x\nDashboard: http://localhost:5179/\n'), 'http://localhost:5179/');
  assert.equal(parseDashboardAddress('Serving snapshot'), undefined);
});
