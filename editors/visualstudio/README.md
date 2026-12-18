# Seamline for Visual Studio

Shows Seamline's architecture findings for the open solution in the Error List, at the lines that prove them, and opens the Seamline dashboard in your browser.

- Dependency cycles between projects, namespaces and types
- Database queries inside loops (N+1)
- Architecture policy violations from `seamline check --policy`
- Extraction risks for a module you plan to split out

It is an out-of-process extension built on VisualStudio.Extensibility, for Visual Studio 2022 17.14 or later.

## Requirements

The `seamline` command, from the .NET 10 SDK:

```bash
dotnet tool install --global Seamline
```

If it is not on `PATH`, set the `SEAMLINE_COMMAND` environment variable to its full path before starting Visual Studio.

## Use

The commands are on the **Tools** menu once a solution has loaded.

| Command | Does |
|---|---|
| **Analyze with Seamline** | Runs `seamline analyze` on the solution in safe mode and loads the findings |
| **Reload Seamline findings** | Reads the `.seamline` folders under the solution again |
| **Open the Seamline dashboard** | Serves the latest snapshot on localhost and opens it in your browser |

After the first command, findings also reload by themselves whenever a `.seamline/latest.json` under the solution changes, so a run from the terminal updates the Error List too. That is the way to analyze with `--trust`, `--extract`, `--traces` or `--history`: run `seamline analyze` with them yourself.

Each entry carries its rule id and links to the rule. A finding that spans several places is listed at the first one, and its message names the others.

Severity maps to critical → error, major → warning, minor → message, info → hint. Findings without a source location, such as runtime findings from traces, are in the dashboard but not in the Error List. The Seamline pane of the Output window shows the command and its output.

## Build

```bash
dotnet build editors/visualstudio/Seamline.VisualStudio.slnx -c Release
dotnet test --solution editors/visualstudio/Seamline.VisualStudio.slnx -c Release --no-build
```

On Windows the build writes `Seamline.VisualStudio.vsix` next to the assembly; double-click it to install. The project also builds on Linux and macOS, without the `.vsix`.
