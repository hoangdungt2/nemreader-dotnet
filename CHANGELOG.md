# Changelog

## 0.1.2 - 2026-12-07

### Breaking

- The command line code has moved out of the NemReader library and into the
  CLI project, `src/NemReader.Cli`. The `NemReader.CommandLine` module (the
  file was `src/NemReader/CommandLine.fs`) is no longer in the NemReader
  package; it is now `NemReader.Cli.CommandLine` in the CLI. If you called
  `NemReader.CommandLine` from the library, run the `nemreader` CLI instead,
  or call `NemFile`, `Summary` and `Outputs` directly.

### Added

- A `Summary` module: per-channel summaries, daily totals that count missing
  readings, and per-channel series for a parsed file.
- Zip archives with more than one entry are read by taking the first CSV
  entry, and an expanded entry is capped at 200 MB.
- Files that are not valid UTF-8 are read as Latin-1 instead of producing
  replacement characters and a page of warnings.

### Changed

- Package metadata: broader tags (NEM12, NEM13, AEMO, MDFF, smart meters,
  interval data, CSV, .NET) and a description that says what the library parses
  and that it works from C# or F#, with no dependencies beyond `FSharp.Core`.
