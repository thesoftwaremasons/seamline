import * as fs from 'fs';
import * as path from 'path';

export type Severity = 'critical' | 'major' | 'minor' | 'info';

export interface Span {
  file: string;
  startLine: number;
  startColumn: number;
  endLine: number;
  endColumn: number;
}

export interface Problem {
  findingId: string;
  ruleId: string;
  severity: Severity;
  title: string;
  message: string;
  remediation?: string;
  span: Span;
  related: Span[];
}

export interface LoadedSnapshot {
  id: string;
  root: string;
  findings: number;
  problems: Problem[];
}

interface Finding {
  id: string;
  ruleId: string;
  title: string;
  severity: Severity;
  message: string;
  evidence: string[];
  remediation?: string;
}

interface Evidence {
  id: string;
  location?: Span;
}

const maxLocationsPerFinding = 20;

export function findSnapshotFolders(workspace: string, depth = 3): string[] {
  const found: string[] = [];
  const visit = (dir: string, level: number) => {
    let entries: fs.Dirent[];
    try {
      entries = fs.readdirSync(dir, { withFileTypes: true });
    } catch {
      return;
    }

    for (const entry of entries) {
      if (!entry.isDirectory()) {
        continue;
      }

      const full = path.join(dir, entry.name);
      if (entry.name === '.seamline') {
        if (fs.existsSync(path.join(full, 'latest.json'))) {
          found.push(full);
        }
      } else if (level < depth && !entry.name.startsWith('.') && entry.name !== 'node_modules' && entry.name !== 'bin' && entry.name !== 'obj') {
        visit(full, level + 1);
      }
    }
  };
  visit(workspace, 0);
  return found.sort();
}

export function loadSnapshot(seamlineFolder: string): LoadedSnapshot {
  const latest = readJson<{ id: string; path?: string }>(path.join(seamlineFolder, 'latest.json'));
  const directory = path.join(seamlineFolder, latest.path ?? path.join('snapshots', latest.id));
  const findings = readJson<{ findings: Finding[] }>(path.join(directory, 'findings.json')).findings;
  const extractions = fs.readdirSync(directory)
    .filter(name => name.startsWith('extraction-') && name.endsWith('.json'))
    .sort()
    .flatMap(name => readJson<{ findings?: Finding[] }>(path.join(directory, name)).findings ?? []);
  const graph = readJson<{ evidence: Evidence[] }>(path.join(directory, 'graph.json'));
  const locations = new Map(graph.evidence.filter(e => e.location).map(e => [e.id, e.location!]));
  const root = path.dirname(seamlineFolder);

  const problems: Problem[] = [];
  for (const finding of [...findings, ...extractions]) {
    const spans = unique(finding.evidence.map(id => locations.get(id)).filter((s): s is Span => s !== undefined))
      .slice(0, maxLocationsPerFinding)
      .map(s => ({ ...s, file: path.resolve(root, s.file) }));
    if (spans.length === 0) {
      continue;
    }

    const [first, ...rest] = spans;
    problems.push({
      findingId: finding.id,
      ruleId: finding.ruleId,
      severity: finding.severity,
      title: finding.title,
      message: finding.message,
      remediation: finding.remediation,
      span: first,
      related: rest,
    });
  }

  return { id: latest.id, root, findings: findings.length, problems };
}

export function describe(problem: Problem): string {
  const text = `${problem.title}: ${problem.message}`;
  return problem.remediation ? `${text}\nSuggested fix: ${problem.remediation}` : text;
}

export function parseDashboardAddress(output: string): string | undefined {
  return /Dashboard: (http:\/\/\S+)/.exec(output)?.[1];
}

function unique(spans: Span[]): Span[] {
  const seen = new Set<string>();
  return spans.filter(s => {
    const key = `${s.file}:${s.startLine}:${s.startColumn}`;
    if (seen.has(key)) {
      return false;
    }

    seen.add(key);
    return true;
  });
}

function readJson<T>(file: string): T {
  return JSON.parse(fs.readFileSync(file, 'utf8')) as T;
}
