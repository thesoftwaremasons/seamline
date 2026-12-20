import { ChildProcess, spawn } from 'child_process';
import * as path from 'path';
import * as vscode from 'vscode';
import { userValue } from './settings';
import { describe, findSnapshotFolders, loadSnapshot, parseDashboardAddress, Problem, Severity, Span } from './snapshot';

const rulesHelp = vscode.Uri.parse('https://github.com/thesoftwaremasons/seamline#rules');

let diagnostics: vscode.DiagnosticCollection;
let output: vscode.OutputChannel;
let status: vscode.StatusBarItem;
let dashboard: { process: ChildProcess; panel: vscode.WebviewPanel } | undefined;
let running: Promise<void> | undefined;

export function activate(context: vscode.ExtensionContext): void {
  diagnostics = vscode.languages.createDiagnosticCollection('seamline');
  output = vscode.window.createOutputChannel('Seamline');
  status = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Left, 10);
  status.command = 'seamline.openDashboard';
  status.tooltip = 'Open the Seamline dashboard';

  const watcher = vscode.workspace.createFileSystemWatcher('**/.seamline/latest.json');
  watcher.onDidChange(reload);
  watcher.onDidCreate(reload);

  context.subscriptions.push(
    diagnostics,
    output,
    status,
    watcher,
    vscode.commands.registerCommand('seamline.analyze', analyze),
    vscode.commands.registerCommand('seamline.refresh', reload),
    vscode.commands.registerCommand('seamline.openDashboard', openDashboard),
    vscode.workspace.onDidSaveTextDocument(document => {
      if (document.languageId === 'csharp' && userSetting('analyzeOnSave', false)) {
        void analyze();
      }
    }),
  );

  reload();
}

export function deactivate(): void {
  dashboard?.process.kill();
}

function settings(): vscode.WorkspaceConfiguration {
  return vscode.workspace.getConfiguration('seamline');
}

function userSetting<T>(name: string, fallback: T): T {
  return userValue(settings().inspect<T>(name), fallback);
}

function command(): string {
  return userSetting('command', 'seamline') || 'seamline';
}

function requireTrust(): boolean {
  if (!vscode.workspace.isTrusted) {
    void vscode.window.showWarningMessage('Seamline runs only in trusted workspaces. Trust this folder to analyze it or open the dashboard.');
  }

  return vscode.workspace.isTrusted;
}

function workspaceFolder(): string | undefined {
  return vscode.workspace.workspaceFolders?.[0]?.uri.fsPath;
}

function reload(): void {
  const folder = workspaceFolder();
  diagnostics.clear();
  if (!folder) {
    return;
  }

  const byFile = new Map<string, vscode.Diagnostic[]>();
  let summary = '';
  for (const seamline of findSnapshotFolders(folder)) {
    try {
      const snapshot = loadSnapshot(seamline);
      for (const problem of snapshot.problems) {
        const list = byFile.get(problem.span.file) ?? [];
        list.push(toDiagnostic(problem));
        byFile.set(problem.span.file, list);
      }

      summary = `$(type-hierarchy) Seamline: ${snapshot.findings} finding${snapshot.findings === 1 ? '' : 's'}`;
    } catch (error) {
      output.appendLine(`Could not read ${seamline}: ${(error as Error).message}`);
    }
  }

  for (const [file, list] of byFile) {
    diagnostics.set(vscode.Uri.file(file), list);
  }

  if (summary) {
    status.text = summary;
    status.show();
  } else {
    status.hide();
  }
}

function toDiagnostic(problem: Problem): vscode.Diagnostic {
  const diagnostic = new vscode.Diagnostic(range(problem.span), describe(problem), severity(problem.severity));
  diagnostic.source = 'seamline';
  diagnostic.code = { value: problem.ruleId, target: rulesHelp };
  diagnostic.relatedInformation = problem.related.map(
    span => new vscode.DiagnosticRelatedInformation(new vscode.Location(vscode.Uri.file(span.file), range(span)), 'Also part of this finding'),
  );
  return diagnostic;
}

function range(span: Span): vscode.Range {
  return new vscode.Range(
    Math.max(0, span.startLine - 1),
    Math.max(0, span.startColumn - 1),
    Math.max(0, span.endLine - 1),
    Math.max(0, span.endColumn - 1),
  );
}

function severity(value: Severity): vscode.DiagnosticSeverity {
  switch (value) {
    case 'critical':
      return vscode.DiagnosticSeverity.Error;
    case 'major':
      return vscode.DiagnosticSeverity.Warning;
    case 'minor':
      return vscode.DiagnosticSeverity.Information;
    default:
      return vscode.DiagnosticSeverity.Hint;
  }
}

async function analyze(): Promise<void> {
  if (running) {
    return running;
  }

  if (!requireTrust()) {
    return;
  }

  const folder = workspaceFolder();
  if (!folder) {
    void vscode.window.showWarningMessage('Open a folder with a .NET solution first.');
    return;
  }

  const target = settings().get<string>('target') || '.';
  const args = ['analyze', path.resolve(folder, target), '--no-color', ...(userSetting('trust', false) ? ['--trust'] : []), ...userSetting<string[]>('extraArguments', [])];
  running = Promise.resolve(vscode.window.withProgress({ location: vscode.ProgressLocation.Window, title: 'Seamline: analyzing' }, () => run(args, folder)))
    .then(
      code => {
        if (code !== 0) {
          void vscode.window.showErrorMessage(`seamline analyze exited with code ${code}. See the Seamline output for details.`, 'Show output').then(choice => {
            if (choice) {
              output.show();
            }
          });
        }

        reload();
      },
      (error: Error) => {
        void vscode.window.showErrorMessage(`Could not run '${command()}': ${error.message}. Install it with 'dotnet tool install --global Seamline' or set seamline.command.`);
      },
    )
    .finally(() => {
      running = undefined;
    });
  return running;
}

function run(args: string[], cwd: string): Promise<number> {
  return new Promise((resolve, reject) => {
    output.appendLine(`> ${command()} ${args.join(' ')}`);
    const child = spawn(command(), args, { cwd, env: { ...process.env, NO_COLOR: '1' } });
    child.stdout.on('data', chunk => output.append(chunk.toString()));
    child.stderr.on('data', chunk => output.append(chunk.toString()));
    child.on('error', reject);
    child.on('close', code => resolve(code ?? 1));
  });
}

async function openDashboard(): Promise<void> {
  if (dashboard) {
    dashboard.panel.reveal();
    return;
  }

  if (!requireTrust()) {
    return;
  }

  const folder = workspaceFolder();
  const seamline = folder ? findSnapshotFolders(folder)[0] : undefined;
  if (!seamline) {
    const choice = await vscode.window.showInformationMessage('No Seamline snapshot in this workspace yet.', 'Analyze now');
    if (choice) {
      await analyze();
      if (workspaceFolder() && findSnapshotFolders(workspaceFolder()!)[0]) {
        await openDashboard();
      }
    }
    return;
  }

  const child = spawn(command(), ['dashboard', seamline, '--no-open'], { cwd: folder });
  let buffered = '';
  const address = await new Promise<string | undefined>(resolve => {
    const timer = setTimeout(() => resolve(undefined), 15000);
    child.stdout.on('data', chunk => {
      buffered += chunk.toString();
      output.append(chunk.toString());
      const found = parseDashboardAddress(buffered);
      if (found) {
        clearTimeout(timer);
        resolve(found);
      }
    });
    child.stderr.on('data', chunk => output.append(chunk.toString()));
    child.on('error', () => resolve(undefined));
    child.on('close', () => resolve(undefined));
  });

  if (!address) {
    child.kill();
    void vscode.window.showErrorMessage('The Seamline dashboard did not start. See the Seamline output for details.');
    return;
  }

  const external = await vscode.env.asExternalUri(vscode.Uri.parse(address));
  const panel = vscode.window.createWebviewPanel('seamline.dashboard', 'Seamline', vscode.ViewColumn.Beside, { enableScripts: true, retainContextWhenHidden: true });
  panel.webview.html = page(external.toString(true), panel.webview.cspSource);
  panel.onDidDispose(() => {
    child.kill();
    dashboard = undefined;
  });
  dashboard = { process: child, panel };
}

function page(address: string, cspSource: string): string {
  const origin = new URL(address).origin;
  return `<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; frame-src ${origin}; style-src ${cspSource} 'unsafe-inline';">
<style>html, body, iframe { margin: 0; padding: 0; width: 100%; height: 100vh; border: 0; overflow: hidden; }</style>
</head>
<body><iframe src="${address}" title="Seamline dashboard"></iframe></body>
</html>`;
}
