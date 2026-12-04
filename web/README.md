# NemReader web

A Blazor WebAssembly front end for the NemReader library. Drop a NEM12 or
NEM13 file on the page, see a summary of what is in it, and plot a channel.

Everything runs in the browser: the file is read with `NemFile.readBytes` from
memory, and the page makes no network requests once it has loaded. Static
hosting is all it needs.

This is the spike from the design discussion, not the full MVP. See
"Not in this spike" below.

## Run it

The `web/global.json` pins the .NET 10 SDK, which is why the commands are run
from this folder. The library itself still builds with the .NET 8 SDK from the
repository root.

```
cd web/NemReader.Web
dotnet run
```

Then open the URL printed in the console and pick a file from
`tests/NemReader.Tests/examples/unzipped`.

## Publish it

```
cd web/NemReader.Web
dotnet publish -c Release -o ../../artifacts/web
```

The deployable output is `artifacts/web/wwwroot`. Serve that folder over HTTPS
with correct MIME types, and nothing else is required: no server, no API, no
runtime.

`InvariantGlobalization` is on, so no ICU data is downloaded and the browser
locale does not affect parsing. The library parses with
`CultureInfo.InvariantCulture` throughout, so this is safe.

## Size

Measured on the publish above, brotli sizes are what a host would send when it
compresses on the fly (Cloudflare, for example):

| | |
| --- | --- |
| Published files | 56 |
| Uncompressed | 10.17 MB |
| Brotli | 3.10 MB |
| Gzip | 3.85 MB |

The biggest contributors to the 3.10 MB:

| File | Brotli |
| --- | --- |
| `dotnet.native.wasm` (the runtime) | 954 KB |
| `FSharp.Core` | 749 KB |
| `System.Private.CoreLib` | 513 KB |
| `System.Text.Json` | 124 KB |
| `System.Linq.Expressions` | 112 KB |
| `NemReader` (trimmed) | 48 KB |
| uPlot | 20 KB |

`System.Text.Json` and the configuration assemblies come with
`WebAssemblyHostBuilder` and are not used by this page. `FSharp.Core` is worth
749 KB because the shipped package carries no trim annotations, so the linker
copies it whole; trimming the library itself does work (the CLI and CSV writers
are gone from `NemReader.wasm`).

Publishing with `-p:TrimMode=full` produced byte for byte the same output, so
there is nothing to gain there right now. AOT is deliberately off: it would add
tens of megabytes for a parser that spends its time on strings, not arithmetic.

## Tests

`web/tests/smoke.mjs` serves the published site, loads it in headless Chromium,
parses a sample file through the file picker and through drag and drop, and
checks the summary, the channel table, the chart canvas, and that the page made
no network requests while parsing.

```
cd web/tests
npm install
npx playwright install chromium
node smoke.mjs
```

Pass a publish directory and a sample file as arguments to check another build:

```
node smoke.mjs ../../artifacts/web/wwwroot ../../tests/NemReader.Tests/examples/unzipped/Example_NEM12_multiple_meters.csv
```

## Layout

```
web/
  global.json             .NET 10 SDK for this folder
  NemReader.Web/          Blazor WebAssembly app
    Home.razor            the page
    Home.razor.cs         file reading, parse, chart data, view models
    wwwroot/js/           uPlot 1.6.32, chart wrapper, file drop handling
  tests/                  headless browser smoke test
```

The C# in `Home.razor.cs` is deliberately thin. Parsing, summaries, daily
totals and the plotted arrays all come from the library
(`NemFile.readBytes`, `Summary.ofFile`, `Summary.series`).

## Notes

- NEM files are dated in market time (AEST, no daylight saving). Timestamps are
  passed to the chart as seconds since the epoch with the wall clock preserved,
  so the axis shows the time in the file rather than the time on the reader's
  machine.
- Files are capped at 50 MB. Parsing runs on the UI thread, so a large file
  blocks the page while it is read; the cap keeps that to a few seconds.
- Charts plot at most 4000 points, taking every nth reading above that. The
  real answer is min/max bucketing, which belongs with the rest of the MVP.
- uPlot is vendored in `wwwroot/js` (MIT, license file included) so the page
  never talks to a CDN.

## Not in this spike

Drag and drop of several files, channel overlays, daily totals view, CSV
export, a worker for big files, offline install, and the deploy pipeline.
