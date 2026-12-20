# Contributing to Seamline

Thanks for helping. Seamline is an architecture analyzer, so its own codebase tries to model the habits it checks for in others.

## Build and test

You need the .NET 10 SDK.

```bash
dotnet build
dotnet restore fixtures/SampleApplication/src/Shop.Web/Shop.Web.csproj
dotnet test
```

The restore lets the trusted-mode tests load the sample application with MSBuild. `Shop.Broken` is left out on purpose, because it references a package that does not exist.

The CI matrix runs on Linux, Windows and macOS. Output must be byte-identical across all three, so anything that touches serialization needs a determinism test.

The dashboard has its own checks:

```bash
cd dashboard
npm ci
npm test
npm run build
```

## Where things go

| Change | Where |
|---|---|
| A new kind of node, edge or graph algorithm | `src/Seamline.Graph` |
| Something Roslyn can see that the graph does not yet record | `src/Seamline.Analysis.DotNet` |
| A rule the editor should show while you type | `src/Seamline.Analyzers`, with the same logic as its rule in `src/Seamline.Findings` |
| A rule that turns the graph into findings | `src/Seamline.Findings/Rules`, registered in `FindingsDocument.Evaluate` |
| How components behave once they talk over a network | `src/Seamline.Distributed` |
| Finding candidate module boundaries | `src/Seamline.Discovery` |
| Anything about splitting a module into a service | `src/Seamline.Migration` |
| Policy rules, exemptions or SARIF output | `src/Seamline.Governance` |
| Comparing snapshots over time | `src/Seamline.Drift` |
| Anything learned from OpenTelemetry traces | `src/Seamline.Runtime` |
| How findings appear in VS Code | `editors/vscode` (`npm test`, `npm run package`) |
| How findings appear in Visual Studio | `editors/visualstudio` (its own `Seamline.VisualStudio.slnx`; snapshot reading is tested on any OS) |
| A question an AI agent should be able to ask | `src/Seamline.Mcp/SeamlineTools.cs` |

## Adding a rule

1. Plant the smallest code that triggers it in `fixtures/SampleApplication`, and add a near miss that must not trigger it.
2. Assert both in `tests/Seamline.IntegrationTests/PlantedFactsTests.cs`.
3. Give the rule the next free id in its family (`SL-CYCLE-`, `SL-DATA-`, `SL-EXT-`, `SL-DIST-` and so on), a severity, and a confidence no higher than its weakest evidence.
4. Say what it cannot see in `Limitations`, and what it assumes in `Assumptions`.
5. Add it to the rules table in the README.

## MCP tools

Tools in `Seamline.Mcp` read snapshots and nothing else. They must not analyze, build, write files or reach the network, and must be marked read-only, idempotent and closed-world. Return ids alongside names, so that an agent can chain calls without guessing.

## Ground rules

- **Small pull requests.** One concern per PR. Refactors go in their own PR.
- **No comments unless they are truly necessary.** Names and tests carry the meaning. A comment is welcome when it records a non-obvious *why*, such as a workaround for a Roslyn quirk.
- **Evidence first.** Every edge and finding must point at the evidence that produced it. Never invent an edge to make a result look complete; mark it `unresolved` with a reason instead.
- **Deterministic output.** Sort collections by id before writing, avoid unordered dictionaries in output paths, and never write absolute paths or timestamps into `graph.json` or `findings.json`.
- **Engines don't see Roslyn.** Only `Seamline.Analysis.DotNet` may reference `Microsoft.CodeAnalysis`. Everything else works on the language-neutral graph in `Seamline.Graph`.

## Releasing

Push a tag such as `v0.1.0`. The release workflow builds the dashboard, runs the tests, packs the `seamline` tool with the dashboard bundled, smoke-tests the installed tool, attaches the packages to a GitHub release and publishes them to nuget.org with NuGet trusted publishing, so no API key is stored in the repository. The nuget.org trusted publishing policy must name this repository and `release.yml`.

## Developer Certificate of Origin

Contributions are accepted under the [Developer Certificate of Origin](https://developercertificate.org/). Sign off every commit:

```bash
git commit -s -m "Detect namespace cycles"
```

This adds a `Signed-off-by` line certifying that you wrote the change or have the right to submit it under the Apache 2.0 license.

## License

By contributing you agree that your contributions are licensed under the [Apache License 2.0](LICENSE).
