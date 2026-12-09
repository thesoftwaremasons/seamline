# Contributing to Seamline

Thanks for helping. Seamline is an architecture analyzer, so its own codebase tries to model the habits it checks for in others.

## Build and test

You need the .NET 10 SDK.

```bash
dotnet build
dotnet test
```

The CI matrix runs on Linux, Windows and macOS. Output must be byte-identical across all three, so anything that touches serialization needs a determinism test.

## Ground rules

- **Small pull requests.** One concern per PR. Refactors go in their own PR.
- **No comments unless they are truly necessary.** Names and tests carry the meaning. A comment is welcome when it records a non-obvious *why*, such as a workaround for a Roslyn quirk.
- **Evidence first.** Every edge and finding must point at the evidence that produced it. Never invent an edge to make a result look complete; mark it `unresolved` with a reason instead.
- **Deterministic output.** Sort collections by id before writing, avoid unordered dictionaries in output paths, and never write absolute paths or timestamps into `graph.json` or `findings.json`.
- **Engines don't see Roslyn.** Only `Seamline.Analysis.DotNet` may reference `Microsoft.CodeAnalysis`. Everything else works on the language-neutral graph in `Seamline.Graph`.

## Developer Certificate of Origin

Contributions are accepted under the [Developer Certificate of Origin](https://developercertificate.org/). Sign off every commit:

```bash
git commit -s -m "Detect namespace cycles"
```

This adds a `Signed-off-by` line certifying that you wrote the change or have the right to submit it under the Apache 2.0 license.

## License

By contributing you agree that your contributions are licensed under the [Apache License 2.0](LICENSE).
