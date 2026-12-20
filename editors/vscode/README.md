# Seamline for VS Code

Shows Seamline's architecture findings for a .NET solution in the Problems panel, at the lines that prove them, and opens the Seamline dashboard beside your code.

- Dependency cycles between projects, namespaces and types
- Database queries inside loops (N+1)
- Architecture policy violations from `seamline check --policy`
- Runtime behaviour the code does not show, from OpenTelemetry traces
- Extraction risks for a module you plan to split out

## Requirements

The `seamline` command, from the .NET 10 SDK:

```bash
dotnet tool install --global Seamline
```

## Use

| Command | Does |
|---|---|
| **Seamline: Analyze the solution** | Runs `seamline analyze` on the workspace and loads the findings |
| **Seamline: Open the dashboard** | Serves the latest snapshot on localhost and shows it in a panel |
| **Seamline: Reload findings from the latest snapshot** | Reads `.seamline` again |

Findings also reload by themselves whenever a `.seamline/latest.json` in the workspace changes, so a run from the terminal or a task updates the Problems panel too. Each problem links to its rule, and the other places that make up the same finding are listed under it.

Severity maps to critical → error, major → warning, minor → information, info → hint.

## Settings

| Setting | Default | Meaning |
|---|---|---|
| `seamline.command` | `seamline` | The command, or a full path to it |
| `seamline.target` | empty | The `.sln`, `.slnx` or `.csproj` to analyze; empty picks the only one in the folder |
| `seamline.trust` | `false` | Pass `--trust`, which runs build logic from the repository |
| `seamline.extraArguments` | `[]` | More arguments, for example `["--extract", "Shop.Inventory"]` |
| `seamline.analyzeOnSave` | `false` | Analyze again when a C# file is saved |

The extension never runs repository code itself. `seamline analyze` reads code in safe mode unless you turn on `seamline.trust`.

`seamline.command`, `seamline.trust`, `seamline.extraArguments` and `seamline.analyzeOnSave` are read from your user settings only, so a repository's `.vscode/settings.json` cannot change what runs. In an untrusted workspace Seamline shows findings from saved snapshots but does not run `seamline analyze` or the dashboard.
