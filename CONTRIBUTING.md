# Contributing to NkkinParser

Thanks for helping. Bug reports with a small HTML sample, failing tests, conformance fixes and performance work are all welcome.

## Reporting a bug

Open an issue with the smallest HTML input that shows the problem, the code you ran, what you got and what you expected. For tree-construction bugs, the tree that Chrome or Firefox builds for the same input (from DevTools, or from the html5lib test format) is the reference: NkkinParser aims to build that tree.

## Building and testing

You need the .NET 10 and .NET 11 SDKs: the library and the tests target both.

```bash
dotnet build -c Release
dotnet test  -c Release              # both target frameworks
dotnet test  -c Release -f net10.0   # one target framework
dotnet test  -c Release --filter "FullyQualifiedName~SelectorTests"
```

Always build, test and benchmark in `Release`: the vectorized and allocation-sensitive paths behave differently in `Debug`.

Three heavier checks are described in the [README](README.md#how-it-is-verified): the html5lib conformance run (`scripts/fetch-html5lib.sh`, then `HTML5LIB_DIR`), the real-page comparison with AngleSharp (`tools/CorpusCheck`) and seeded fuzzing (`FUZZ_SEED`, `FUZZ_ITER`). CI enforces the html5lib floors, so a change must not lower the score.

## Making a change

- Add a regression test for every bug you fix, next to the existing tests for that area (`AuditRegressionTests.cs` collects tokenizer and parser invariants).
- Keep the hot paths allocation-free: no LINQ or new managed allocations in per-character or per-node loops in the tokenizer, parser, interner or selector matcher.
- Never recurse over the tree. Every walk is iterative so that 100,000-level-deep input cannot overflow the stack.
- Tree-construction changes (the open-element stack, the adoption agency algorithm, tables, templates) are easy to get subtly wrong. Run the adoption agency and malformed-HTML tests and the html5lib run before opening a pull request.
- Performance changes need numbers: run the relevant BenchmarkDotNet class before and after (`dotnet run -c Release --project NkkinParser.Benchmarks/NkkinParser.Benchmarks.csproj -- --filter "*ParsingBenchmark*"`), and keep every competitor doing the same work inside each timed method.
- Public API changes must stay compatible within a major version: `dotnet pack` runs package validation against the published version named in `PackageValidationBaselineVersion` and fails on a breaking change. Add XML documentation to new public members.
- Add a line to the top section of [CHANGELOG.md](CHANGELOG.md) for anything a user would notice.

[CLAUDE.md](CLAUDE.md) describes the architecture and the invariants in more detail.

## Pull requests

Open pull requests against `main`. CI builds and tests on .NET 10 and 11, packs the library and runs the html5lib conformance floors; all of it must pass.

## Releases

Maintainers release by setting `<Version>` in `NkkinParser/NkkinParser.csproj`, moving the CHANGELOG entries under that version, and pushing a matching tag (`git tag v3.2.0 && git push origin v3.2.0`). The release workflow tests, packs, publishes to nuget.org and creates the GitHub release.

By contributing you agree that your contributions are licensed under the [MIT License](LICENSE).
