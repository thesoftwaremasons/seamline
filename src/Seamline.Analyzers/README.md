# Seamline.Analyzers

Seamline's architecture rules as Roslyn analyzers, so they show up in the editor while you type and on every build, without running the `seamline` tool.

```bash
dotnet add package Seamline.Analyzers
```

| Diagnostic | Seamline rule | Finds | Default |
|---|---|---|---|
| `SLCYCLE001` | `SL-CYCLE-001` | Namespaces in a dependency cycle | warning |
| `SLCYCLE002` | `SL-CYCLE-002` | Types in a dependency cycle (nested types count as part of the type that contains them) | info |
| `SLDATA001` | `SL-DATA-001` | An EF Core `DbSet` query or write inside a loop (N+1 query) | warning |
| `SLDYN001` | `SL-DYN-001` | A call through `dynamic` or reflection | info |

The analyzers see one project at a time. Cycles between projects, extraction impact, candidate boundaries and everything else that needs the whole solution come from `seamline analyze`.

Change a severity in `.editorconfig`:

```ini
[*.cs]
dotnet_diagnostic.SLCYCLE001.severity = error
dotnet_diagnostic.SLDYN001.severity = none
```

Cycle diagnostics are reported when the whole project has been analyzed, so they appear after a build rather than as you type.
