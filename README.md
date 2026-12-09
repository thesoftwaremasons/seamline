# Seamline

Seamline analyzes a .NET solution and produces an evidence-backed architecture graph: projects, namespaces, types and methods, the dependencies between them, the cycles that tie them together, and an honest account of what it could not see.

Every edge points at the file and span that proves it. Every finding says how confident it is and why. The output is deterministic JSON, so it can be diffed in CI or handed to an AI agent as ground truth.

> Status: early development. The CLI, graph format and rules will change before 1.0.

## Quick start

Requires the .NET 10 SDK.

```bash
git clone https://github.com/thesoftwaremasons/seamline.git
cd seamline
dotnet run --project src/Seamline.Cli -- analyze fixtures/SampleApplication
```

```text
Projects: 7 loaded, 0 failed
References resolved: 87.8% (36 of 41)
Graph: 94 nodes, 73 edges

│ major │ SL-CYCLE-001 │ Namespace dependency cycle (2 members): Shop.Orders.Application → Shop.Orders.Domain → Shop.Orders.Application │
│ minor │ SL-CYCLE-002 │ Type dependency cycle (3 members): Order → OrderLine → Order                                                  │
│ info  │ SL-DYN-001   │ PluginLoader.Load calls code through reflection                                                               │
```

## Safe mode and `--trust`

Loading a project with MSBuild runs build logic from the repository. Seamline therefore defaults to **safe mode**: it reads project files as XML, compiles sources against the framework reference assemblies, and never evaluates MSBuild or runs source generators. Package types stay unresolved and every edge is capped at `high` confidence.

Pass `--trust` on code you would build anyway, such as your own repositories or CI:

```bash
dotnet restore MySolution.sln
seamline analyze MySolution.sln --trust
```

## Output

Each run writes a snapshot to `.seamline/snapshots/<id>/`:

| File | Contents |
|---|---|
| `graph.json` | Nodes, edges with every call site, and the evidence for each |
| `findings.json` | Cycles, coverage problems and dynamic calls, each with severity, confidence and evidence |
| `coverage.json` | Projects loaded, references resolved, and why the rest were not |
| `metrics.json` | Afferent and efferent coupling, instability, abstractness and distance from the main sequence per project and namespace; fan-in and fan-out per type |
| `manifest.json` | Input, mode and time of the run |

Two runs on the same input produce byte-identical `graph.json` and `findings.json`.

## Rules

| Rule | Finding | Severity |
|---|---|---|
| `SL-CYCLE-001` | Namespace dependency cycle | major |
| `SL-CYCLE-002` | Type dependency cycle (nested types excluded) | minor |
| `SL-CYCLE-003` | Project dependency cycle | critical |
| `SL-COV-001` | Project failed to load | major |
| `SL-COV-002` | More than 10% of a project's references unresolved | minor |
| `SL-DYN-001` | Call through reflection or `dynamic` | info |

## Exit codes

| Code | Meaning |
|---|---|
| 0 | Success |
| 3 | Analysis failed |
| 4 | Usage error |
| 130 | Cancelled |

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md).

## License

[Apache License 2.0](LICENSE)
