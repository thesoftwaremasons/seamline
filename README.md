# Seamline

Seamline analyzes a .NET solution and produces an evidence-backed architecture graph: projects, namespaces, types and methods, the dependencies between them, the cycles that tie them together, and an honest account of what it could not see.

Every edge points at the file and span that proves it. Every finding says how confident it is and why. The output is deterministic JSON, so it can be diffed in CI or handed to an AI agent as ground truth.

**[Live demo](https://thesoftwaremasons.github.io/seamline/)**: the dashboard with Seamline's analysis of [Microsoft eShop](https://github.com/dotnet/eShop) (28 projects, safe mode), rebuilt on every push to `main`.

![The dashboard on the sample application: graph, an N+1 query, a table only seen at runtime, candidate boundaries, extraction impact and the migration plan](docs/images/demo.gif)

> Status: early development. The CLI, graph format and rules will change before 1.0.

## What it answers

| Question | Where |
|---|---|
| What depends on what, and where are the cycles? | [Quick start](#quick-start), [Rules](#rules) |
| Where would we cut this monolith? | [Candidate boundaries](#candidate-boundaries) |
| What breaks if this module becomes a service? | [Extraction impact](#extraction-impact), [Distributed impact](#distributed-impact) |
| How ready is it, and in what order should we move? | [Readiness and migration plan](#readiness-and-migration-plan) |
| What does production do that the code does not show? | [Runtime evidence](#runtime-evidence) |
| Are the architecture rules still holding? | [Architecture policies](#architecture-policies) |
| How did the architecture change since last month? | [Architectural drift](#architectural-drift) |
| Can I see the rules in my editor? | [In the editor](#in-the-editor) |
| Can my coding agent ask these questions? | [Use it from an AI agent (MCP)](#use-it-from-an-ai-agent-mcp) |

Seamline reads code and never runs it unless you pass `--trust`. See [Safe mode and `--trust`](#safe-mode-and---trust).

## Quick start

Requires the .NET 10 SDK. Install the `seamline` tool from NuGet and run it on a solution:

```bash
dotnet tool install --global Seamline
seamline analyze path/to/MyApp.sln
seamline dashboard path/to/solution-folder
```

Or build it from source and try it on the sample application:

```bash
git clone https://github.com/thesoftwaremasons/seamline.git
cd seamline
dotnet run --project src/Seamline.Cli -- analyze fixtures/SampleApplication
```

To install your own build as a tool, build the dashboard first so it is bundled, then pack: `cd dashboard && npm ci && npm run build && cd .. && dotnet pack src/Seamline.Cli -o packages && dotnet tool install --global Seamline --add-source packages`.

```text
Seamline · SampleApplication.slnx · safe mode
╭─────────────────────────────────────────────────────────────╮
│ Projects     8 loaded · 0 failed                            │
│ References   ━━━━━━━━━━━━━━━━━━── 92.1% resolved (58 of 63) │
│ Graph        134 nodes · 118 edges                          │
│ Findings     3 major · 3 minor · 2 info                     │
╰─────────────────────────────────────────────────────────────╯

 ▲ MAJOR  SL-CYCLE-001 Namespace dependency cycle ×2
   • Shop.Orders.Application → Shop.Orders.Domain → Shop.Orders.Application (high)
 ▲ MAJOR  SL-DATA-001 Database query inside a loop ×1
   • InventoryService.Available reads stock_items inside a foreach loop (src/Shop.Inventory/InventoryService.cs:30:25)
 ● MINOR  SL-CYCLE-002 Type dependency cycle ×2
   • Order → OrderLine → Order (high)
```

In a terminal it looks like this, with an extraction report from `--extract Shop.Inventory`:

![seamline analyze output in a terminal](docs/images/cli.png)

The output is coloured and shows a spinner while it works. Output is plain when redirected, with `--no-color`, or when `NO_COLOR` is set. `--format json` prints only JSON.

## Candidate boundaries

Before you decide what to extract, ask Seamline where the seams are. Every `analyze` run clusters the solution's types into candidate modules with the Louvain community detection algorithm, using three kinds of evidence:

- **Code**: references, calls, inheritance and interface implementations between types, weighted by the number of call sites.
- **Data**: which types read and write which EF Core tables. Tables are clustered too, so each table lands with the code that uses it most.
- **History** (with `--history`): files that changed in the same commits. Seamline runs `git log` read-only on the solution folder, ignores commits that touch more than 40 files, and only counts pairs that changed together at least twice.

```bash
seamline analyze MySolution.sln --history
```

For each candidate it reports its cohesion (the share of its links that stay inside it), its core types, the namespaces and projects it spans, the tables it owns, the tables it shares with other candidates, and which candidates it depends on. It also lists namespaces that are split across candidates, which are often the first refactoring a migration needs, and a coarser and a finer alternative partition. `--resolution` sets the granularity: lower values give fewer, larger candidates.

![Candidate boundaries for the sample application in the dashboard](docs/images/boundaries.png)

The result is the same for the same input. Candidates are technical boundaries to start a conversation with domain experts, not validated bounded contexts; Louvain can also join loosely related types when nothing else pulls them apart.

## Extraction impact

Before you carve a module out of a monolith, ask Seamline what will break:

```bash
seamline analyze MySolution.sln --trust --extract Shop.Inventory
```

`--extract` takes a project name or a namespace prefix, and can be repeated. Seamline treats the module as a future service and reports:

| Rule | What it finds |
|---|---|
| `SL-EXT-001` | A call that crosses the boundary from inside a loop. After extraction, each iteration is a network round trip (an N+1). |
| `SL-EXT-002` | A transaction whose calls and table writes would end up in two services. |
| `SL-EXT-003` | A table the module and the rest of the system both use. Critical when both sides write it. |
| `SL-EXT-004` | A two-way dependency, so the new service and the monolith would call each other. |
| `SL-EXT-005` | The target is a host (it holds `Main` or top-level statements) that nothing calls. Suggests modules that would make a real cut. |

The report also lists the inbound and outbound calls, the tables that move with the module, and the types that become API contracts. On the sample application:

```text
╭─Extraction impact: Shop.Inventory─────────────────────────────────────────────────────────────╮
│ Module         2 types, 4 methods                 Calls in / out       4 / 0                   │
│ N+1 risks      1                                  Split transactions   2                       │
│ Shared tables  1                                  Contract types       1                       │
│ If it is down  4 of 12 entry points fail (33%)    Worst added latency  20 ms budget 100 ms     │
│ Worst path     99.85% available target 99.9%                                                   │
│                                                                                                │
│ Findings 2 critical · 4 major                                                                  │
│ ├──  ✖ CRITICAL  SL-EXT-002 OrderService.Checkout opens a transaction covering                 │
│ │   IInventoryService.Reserve (moves to Shop.Inventory) and table Orders, PaymentLedger.Record │
│ │   └── → Use a saga with compensating actions or an outbox, or move the boundary so the       │
│ │       transaction stays inside one service.                                                  │
│ ├──  ▲ MAJOR  SL-EXT-001 OrderService.PlaceAsync calls IInventoryService.Reserve inside a      │
│ │   foreach loop (src/Shop.Orders/Application/OrderService.cs:26:23)                           │
│ │   └── → Add a batch operation to Shop.Inventory that takes the whole collection, or move     │
│ │       the loop behind the boundary.                                                          │
│ └──  ▲ MAJOR  SL-EXT-003 Shop.Inventory uses Products (writes from                             │
│     InventoryService.Discontinue), and so does the rest of the system (reads from Quote)       │
╰────────────────────────────────────────────────────────────────────────────────────────────────╯
```

Loops include `foreach`, `for`, `while`, `do`, LINQ-to-objects lambdas and `Parallel`. `IQueryable` lambdas are not loops, because they turn into SQL. Tables come from EF Core `DbSet` properties, using the `[Table]` name when one is set.

### Distributed impact

An in-process call costs nanoseconds and never fails on its own. Across a network, each call costs a round trip and can fail. For every entry point (an operation with no in-process callers, such as a controller action, a minimal API handler, a message handler or a hosted service), Seamline walks the call graph through the proposed cut and estimates:

- **Remote calls and sequential round trips per request.** Loops multiply them, including loops in callers further up the chain. A `Parallel` loop makes the calls but only waits once. A loop that polls until cancellation or a timer tick, as in a hosted service, is a schedule rather than a loop. Startup code in `Main` is not a request.
- **Added latency**, at p50 and as a p99 upper bound.
- **Availability of the request path**: the product of each service it depends on and each call it makes.
- **Blast radius**: how many entry points outside the new service fail when it is down.

| Rule | What it finds |
|---|---|
| `SL-DIST-001` | An entry point whose added latency would exceed the budget |
| `SL-DIST-002` | A request path whose availability would fall below the target |
| `SL-DIST-003` | Entry points elsewhere that would fail with the new service. Critical at half or more |

These are estimates from a model, not measurements, and every report states its assumptions. Change them with `--assume`:

```bash
seamline analyze MySolution.sln --extract Shop.Inventory --assume rtt=5ms --assume loop-iterations=50
```

| Key | Default | Meaning |
|---|---|---|
| `rtt` | 2 ms | Network round trip at p50 |
| `rtt-p99` | 25 ms | Network round trip at p99 |
| `loop-iterations` | 10 | How many times each loop runs |
| `availability` | 99.95% | Availability of each service |
| `call-failure-rate` | 0.01% | Chance that a single call fails |
| `latency-budget` | 100 ms | Added latency that raises `SL-DIST-001` |
| `availability-target` | 99.9% | Path availability below which `SL-DIST-002` is raised |

## Readiness and migration plan

Every extraction report ends with a readiness score and an incremental migration plan. `seamline plan` builds them from a saved snapshot, without analysing again:

```bash
seamline plan .                                  # rank every project into a proposed extraction order
seamline plan . --module Shop.Inventory          # the full plan for one module
seamline plan . --format markdown > plan.md      # ranking and every plan, ready for a design document
```

Readiness is a weighted score out of 100 from six factors, each with the evidence behind it:

| Factor | Measures | Weight |
|---|---|---|
| `coupling` | Share of the module's dependencies that stay inside it; halved when the module and the rest call each other | 3 |
| `data` | Tables that move with the module against tables shared with code that stays | 3 |
| `transactions` | Local transactions the boundary would split | 2 |
| `runtime` | Added latency, path availability and calls in loops from the distributed model | 2 |
| `tests` | Module types referenced from test projects (not scored when no test project was analysed) | 1 |
| `deployment` | Whether the module is a project of its own | 1 |

Change a weight with `--readiness-weight data=5` (repeatable). Critical findings, such as a split transaction, are listed as blockers and keep the band below `ready` whatever the score. Infrastructure, configuration and operational maturity are not visible in code and are not scored.

The plan turns the findings into ordered steps in four phases: prepare inside the monolith (move the module into its own project, break two-way dependencies, put an interface in front of it with branch by abstraction, add batch operations for calls in loops), separate data (expand and contract for each shared table, sagas with an outbox for split transactions), extract (Strangler Fig behind a feature flag, parallel runs on read paths, timeouts and circuit breakers), and cut over. Each step names its pattern, tasks, effort, rollback and what to observe, and links the findings it answers. Seamline never changes code; the plan is for people to review.

![Migration plan for Shop.Inventory in the dashboard](docs/images/migration-plan.png)

## Runtime evidence

Static analysis sees what the code says. OpenTelemetry traces show what it does: calls made through interfaces, DI or HTTP that no code reference reveals, raw SQL, and how long a network hop really takes. Export traces as OTLP JSON (the OpenTelemetry Collector `file` exporter, or any OTLP/HTTP JSON payload) and add them to a run:

```bash
seamline analyze MySolution.sln --traces traces.otlp.json
seamline runtime . --traces traces.otlp.json
```

`analyze --traces` writes `runtime.json` next to the graph, adds the runtime findings to `findings.json` so `seamline check` gates them, and records each span it relied on as runtime evidence. `seamline runtime` compares traces with the latest saved snapshot without writing anything.

Spans are matched to methods through `code.namespace` and `code.function`, and services to projects by `service.name` (`shop-web` matches `Shop.Web`). Use `--service-map pricing-api=Shop.Pricing` when the names differ.

| Rule | What it finds | Severity |
|---|---|---|
| `SL-RUN-001` | A method call seen at runtime that the static graph does not have | minor |
| `SL-RUN-002` | A call between services that no code reference explains | minor |
| `SL-RUN-003` | A table accessed at runtime that static analysis did not see | major |
| `SL-RUN-004` | A request that goes through three or more synchronous service hops | major |

The report also measures the network round trip (client span minus server span) and prints it as `--assume rtt=… --assume rtt-p99=…`, so the extraction model can use your numbers instead of its defaults. The sample traces in `fixtures/traces` exercise every rule against the fixture application.

## Dashboard

A small Vue 3 and Cytoscape.js app for exploring a snapshot: the dependency graph at project, namespace or type level, every finding with its evidence, coupling metrics with the main-sequence chart, candidate boundaries drawn over the type graph, and the extraction reports.

![Seamline dashboard showing the Shop.Inventory extraction report](docs/images/dashboard.png)

The installed tool bundles it. Open your latest snapshot with:

```bash
seamline dashboard path/to/your/solution-folder
```

From source, build the dashboard once (`cd dashboard && npm ci && npm run build`), then run `dotnet run --project src/Seamline.Cli -- dashboard path/to/your/solution-folder`.

The command finds the `.seamline` folder, serves the dashboard on `http://localhost:5178` (or the next free port) with the latest snapshot loaded, and opens your browser. Use `--snapshot <id>` for an older snapshot, `--port` to pick a port and `--no-open` to skip the browser. `--export <folder>` writes a static copy of the dashboard with the snapshot instead, ready to host anywhere; the live demo is built that way by `.github/workflows/pages.yml`. The server listens on localhost only and serves nothing but the dashboard and that snapshot's JSON files.

For working on the dashboard itself, `npm run dev` starts it with a sample snapshot of `fixtures/SampleApplication`. **Open snapshot folder** also loads your own: pick the `.seamline` folder (the newest snapshot in it is used) or one `snapshots/<id>` folder. The header shows which snapshot is loaded. Everything runs in the browser, and no code or results leave your machine.

If the repository sits in a folder whose path contains `#` (for example `C:\Users\me\c#workspace`), Vite cannot load the app, and `npm run dev` stops with an explanation. Move the repository, or map the folder to a drive letter first: `subst A: "C:\Users\me\c#workspace"`, then run from `A:\seamline\dashboard`.

### In VS Code

The [VS Code extension](editors/vscode) runs `seamline analyze`, puts every finding that has a source location in the Problems panel at the line that proves it (cycles, N+1 queries, policy violations and extraction risks), reloads when `.seamline/latest.json` changes, and opens this dashboard in a panel beside the code. Build it with `cd editors/vscode && npm ci && npm run package`, then install `seamline.vsix` with **Extensions: Install from VSIX**.

### In Visual Studio

The [Visual Studio extension](editors/visualstudio) adds **Analyze with Seamline**, **Reload Seamline findings** and **Open the Seamline dashboard** to the Tools menu. Findings with a source location go to the Error List at the line that proves them, with their rule id, and reload when `.seamline/latest.json` changes. It targets Visual Studio 2022 17.14 or later; build it on Windows with `dotnet build editors/visualstudio/Seamline.VisualStudio.slnx -c Release` and open the `.vsix` it writes.

## Use it in CI

`seamline check` turns the latest snapshot into a pass or fail. It exits with code 1 when there are findings at or above `--fail-on` (`info`, `minor`, `major` or `critical`; default `major`) that are not in the baseline.

```bash
seamline analyze MyApp.sln
seamline check . --fail-on major --baseline architecture/findings.json
```

A baseline is a `findings.json` from an earlier snapshot, committed to your repository, so existing debt is accepted and only new findings fail the build. Finding ids are stable across runs, so a finding keeps its id until the code behind it changes. `--format json` prints the result as JSON.

On GitHub Actions each failing finding is also written as an annotation, so it shows on the line that caused it in the pull request:

```yaml
- run: dotnet run --project path/to/Seamline/src/Seamline.Cli -- analyze MyApp.sln
- run: dotnet run --project path/to/Seamline/src/Seamline.Cli -- check . --baseline architecture/findings.json
```

### Architecture policies

Write the rules your architecture should keep in a YAML (or JSON) policy and check them on every pull request:

```yaml
version: 1
rules:
  - id: SHOP001
    name: Domain does not depend on application services
    severity: major
    source: { namespace: "*.Domain" }
    target: { namespace: "*.Application" }

  - id: SHOP003
    name: Only Inventory writes stock
    severity: critical
    relationship: writes
    source: { project: "*", exclude: { project: Shop.Inventory } }
    target: { table: stock_items }

  - id: SHOP004
    name: Payments depends only on shared code
    action: only
    source: { project: Shop.Payments }
    target: { project: Shop.Shared }

  - id: SHOP005
    name: No dependency cycles between namespaces
    type: no_cycles
    scope: namespace

exemptions:
  - rule: SHOP001
    source: { type: Order }
    reason: Order totals still read the pricing policy; moving it is planned
    expires: 2027-03-31
```

```bash
seamline check . --policy seamline.policy.yaml --sarif seamline.sarif
```

- **Selectors** match `project`, `namespace`, `type` (simple or full name), `table` or `package` (NuGet) with `*` and `?` wildcards, and can `exclude` another selector. Project references only count for rules whose selectors name projects or packages.
- **Relationships**: `depends_on` (default, any dependency), `calls`, `references`, `inherits`, `implements`, `reads`, `writes` or `uses_table`.
- **Actions**: `deny` (default) forbids the dependency; `only` allows the source to depend on nothing but the target and itself.
- **`no_cycles`** rules forbid cycles at `project`, `namespace` or `type` scope, optionally limited to cycles that touch `source`.
- **Exemptions** need a reason and can expire. An expired exemption stops applying and raises `SL-GOV-001`; one that no longer matches anything raises `SL-GOV-002`, so stale exemptions get cleaned up.

Violations are findings like any other: they have stable ids, count towards `--fail-on`, can be put in a baseline, and become annotations on GitHub. A policy that does not parse or validate exits with code 4, not 1, so a broken policy is never mistaken for a violation. [`fixtures/SampleApplication/seamline.policy.yaml`](fixtures/SampleApplication/seamline.policy.yaml) is a complete example.

`--sarif` writes every finding and violation as SARIF 2.1.0. Upload it to GitHub code scanning to see them in the Security tab and on pull requests:

```yaml
- run: seamline analyze MyApp.sln
- run: seamline check . --policy seamline.policy.yaml --sarif seamline.sarif
- uses: github/codeql-action/upload-sarif@v3
  if: always()
  with:
    sarif_file: seamline.sarif
```

### Architectural drift

Every analysis keeps its snapshot, so you can see how the architecture moved between two of them:

```bash
seamline diff .                                   # latest snapshot against the one before it
seamline diff . --base s_1234 --head s_5678       # two snapshots by id or folder
seamline diff . --format markdown > drift.md      # ready for a pull request comment
seamline history .                                # every snapshot with its size, cycles and findings
```

The diff lists project and namespace dependencies added or removed, tables a project started reading or writing, cycles and findings introduced or resolved, coupling that changed and elements added or removed. It says so when the two analyses are not comparable, for example safe mode against trusted mode. Add `--fail-on-drift` to exit with code 1 when the head adds a project or namespace dependency, table access, a cycle or a finding, so a pull request that quietly couples two modules fails until someone looks at it.

## Use it from an AI agent (MCP)

`seamline mcp` serves saved snapshots over the [Model Context Protocol](https://modelcontextprotocol.io/) on stdio, so a coding agent can ask architecture questions and get answers backed by source locations instead of guessing from the files it happened to open.

The server is read-only. It never analyzes, builds or changes code: it reads the snapshots that `seamline analyze` wrote. Run the analysis yourself, then point your agent at the folder:

```json
{
  "mcpServers": {
    "seamline": {
      "command": "seamline",
      "args": ["mcp", "/path/to/your/repo"]
    }
  }
}
```

From a clone of this repository, use `"command": "dotnet"` with `"args": ["run", "--project", "src/Seamline.Cli", "--", "mcp", "/path/to/your/repo"]`.

| Tool | Answers |
|---|---|
| `get_overview` | How much of the code was analysed and resolved, graph size, findings by rule, coupling per project |
| `list_findings`, `get_finding` | Cycles, N+1 queries, dynamic calls and coverage gaps, with evidence, assumptions and remediation |
| `find_nodes` | The exact id or name of a project, namespace, type, method or table |
| `get_dependencies` | What an element uses or is used by, rolled up to its own level |
| `explain_dependency` | The concrete call sites behind "A depends on B", with loop and transaction context |
| `get_metrics` | Ca, Ce, I, A and D per project or namespace; fan-in and fan-out per type |
| `get_candidate_boundaries` | Candidate modules from clustering code, data and change history, with cohesion, shared tables and split namespaces |
| `plan_migration` | Readiness score with its factors and an incremental migration plan for a module, or a proposed extraction order for all projects |
| `assess_extraction` | What breaks if a project or namespace becomes its own service, including latency, availability and blast radius under assumptions you can override |
| `check_policy` | Violations of the repository's architecture policy, after exemptions |
| `get_runtime_evidence` | What OpenTelemetry traces showed: service calls with p50 and p99, calls and tables the static graph missed, long synchronous chains and the measured round trip |
| `diff_snapshots` | Architectural drift between two snapshots |
| `list_snapshots` | Snapshots available, newest first |

Every tool takes an optional `snapshot` id and defaults to the latest one.

## Safe mode and `--trust`

Loading a project with MSBuild runs build logic from the repository. Seamline therefore defaults to **safe mode**: it reads project files, `Directory.Build.props` and `Directory.Packages.props` as XML, compiles sources against the framework reference assemblies, and never evaluates MSBuild or runs source generators. Every edge is capped at `high` confidence.

NuGet packages that are already in your local cache are referenced as metadata, with their dependencies taken from each `.nuspec`. Add `--fetch-packages` to download missing ones from nuget.org. Only `lib/` and `ref/` assemblies are extracted (to `~/.seamline/packages`) and read; no package scripts, targets or analyzers run. On Microsoft eShop this lifts resolved references from 31% to 84% without executing any of its build.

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
| `extraction-<module>.json` | The extraction impact report, readiness and migration plan for each `--extract` module |
| `boundaries.json` | Candidate boundaries, split namespaces, shared tables and alternative partitions |
| `runtime.json` | Services, service calls, unconfirmed method calls, tables, call chains and round-trip calibration from `--traces` |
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
| `SL-COV-002` | More than 10% of a project's references unresolved (test projects are skipped) | minor |
| `SL-DYN-001` | Call through reflection or `dynamic` | info |
| `SL-DATA-001` | EF Core query or write inside a loop (N+1 query) | major |
| `SL-RUN-001` … `SL-RUN-004` | Runtime behaviour the static graph does not show (see [Runtime evidence](#runtime-evidence)) | minor to major |
| `SL-GOV-001` | A policy exemption has expired | minor |
| `SL-GOV-002` | A policy exemption no longer matches any violation | info |

### In the editor

The rules that need only one project also ship as Roslyn analyzers, so they appear in Visual Studio, VS Code and Rider as you work, and in every `dotnet build`:

```bash
dotnet add package Seamline.Analyzers
```

| Diagnostic | Rule | Default |
|---|---|---|
| `SLCYCLE001` | `SL-CYCLE-001` namespace cycle | warning |
| `SLCYCLE002` | `SL-CYCLE-002` type cycle | info |
| `SLDATA001` | `SL-DATA-001` EF Core query or write inside a loop | warning |
| `SLDYN001` | `SL-DYN-001` call through reflection or `dynamic` | info |

Change a severity with `dotnet_diagnostic.SLCYCLE001.severity = error` in `.editorconfig`. Project cycles, extraction impact and everything else that needs the whole solution still come from `seamline analyze`.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | Success |
| 1 | `seamline check` found new findings at or above `--fail-on`, or `seamline diff --fail-on-drift` found drift |
| 3 | Analysis failed |
| 4 | Usage error, including a policy that does not parse or validate |
| 130 | Cancelled |

## How it is built

| Project | Role |
|---|---|
| `Seamline.Graph` | Language-neutral graph model, stable ids, deterministic JSON, Tarjan SCC, roll-ups and coupling metrics |
| `Seamline.Analysis.DotNet` | The Roslyn adapter: safe and trusted loading, declarations, calls, references, tables, and loop and transaction context |
| `Seamline.Analyzers` | The single-project rules as Roslyn analyzers for the editor and `dotnet build` (netstandard2.0, packed as `Seamline.Analyzers`) |
| `Seamline.Findings` | Rules that turn the graph into findings with severity, confidence and evidence |
| `Seamline.Distributed` | Latency, availability and blast-radius model for a set of components that talk over a network |
| `Seamline.Discovery` | Candidate boundaries: Louvain clustering over code, data and git change coupling |
| `Seamline.Migration` | Extraction impact analysis, readiness scoring and migration planning for a proposed service boundary |
| `Seamline.Governance` | Architecture policies (YAML or JSON), exemptions with expiry, and SARIF output |
| `Seamline.Drift` | Comparison of two snapshots: dependencies, table access, findings, cycles, coupling and elements |
| `Seamline.Runtime` | OTLP JSON trace reader and the comparison of observed behaviour with the static graph |
| `Seamline.Mcp` | Read-only MCP server over saved snapshots |
| `Seamline.Cli` | The `seamline` command: `analyze`, `check`, `plan`, `diff`, `history`, `runtime`, `dashboard` and `mcp` |
| `dashboard/` | Vue 3 + Cytoscape.js snapshot explorer |
| `editors/vscode/` | VS Code extension: findings in the Problems panel and the dashboard in a panel |

Engines only see the graph, so another language adapter can feed the same rules.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md).

## License

[Apache License 2.0](LICENSE)
