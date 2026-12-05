# Changelog

## Unreleased

- Package metadata: broader tags (NEM12, NEM13, AEMO, MDFF, smart meters,
  interval data, CSV, .NET) and a description that says what the library parses
  and that it works from C# or F#, with no dependencies beyond `FSharp.Core`.
- The command line front end now lives in its own project, `src/NemReader.Cli`
  (the code was `src/NemReader/CommandLine.fs`), so the library package no
  longer carries the console entry points.
