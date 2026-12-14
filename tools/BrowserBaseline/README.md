# Chromium reference (optional)

Times Chromium's own HTML parser on the real-page corpus, through [Playwright](https://playwright.dev/dotnet/),
next to NkkinParser on the same decoded text, and compares the number of elements 17 CSS selectors find on
every page. It is not part of `NkkinParser.sln` and the normal benchmarks never need it.

```bash
tools/fetch-corpus.sh ~/nkkin-corpus
dotnet build -c Release tools/BrowserBaseline
pwsh tools/BrowserBaseline/bin/Release/net10.0/playwright.ps1 install chromium   # once
dotnet run -c Release --project tools/BrowserBaseline -- ~/nkkin-corpus
```

Read the timings as a reference from a different category, not a library race: Chromium is a C++ engine
with its own allocator, it is timed inside the page with `performance.now()` (Playwright's process hop is
left out), `DOMParser` never runs scripts, and nothing here measures memory. The selector check is the
more useful half: a browser is what a parser should agree with.
