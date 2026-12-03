module NemReader.Tests.TestData

open System
open System.IO
open NemReader

/// The example files from the original nem-reader repository.
let examples =
  let fromSource = Path.Combine(__SOURCE_DIRECTORY__, "examples")

  if Directory.Exists fromSource then
    fromSource
  else
    let rec walk (directory: DirectoryInfo) =
      if isNull directory then
        failwith "Could not find the examples directory"

      let candidate = Path.Combine(directory.FullName, "examples")

      if Directory.Exists candidate then candidate else walk directory.Parent

    walk (DirectoryInfo AppContext.BaseDirectory)

let path (relative: string) =
  Path.Combine(examples, relative)

let readStrict (relative: string) : NemData =
  match NemFile.readWith { Strict = true } (path relative) with
  | Ok data -> data
  | Error error -> failwithf "Failed to read %s: %s" relative (NemError.describe error)

let readLoose (relative: string) : NemData =
  match NemFile.read (path relative) with
  | Ok data -> data
  | Error error -> failwithf "Failed to read %s: %s" relative (NemError.describe error)

let tryRead (relative: string) =
  NemFile.read (path relative)

let withTempDir (action: string -> 'a) =
  let directory =
    Path.Combine(Path.GetTempPath(), "nemreader-tests", Guid.NewGuid().ToString("N"))

  Directory.CreateDirectory directory |> ignore

  try
    action directory
  finally
    try
      Directory.Delete(directory, true)
    with _ ->
      ()

let cell name (row: Map<string, Cell>) =
  row |> Map.tryFind name |> Option.defaultValue Cell.Null

let floatCell name row =
  cell name row |> Cell.tryNumber

let dateCell name row =
  cell name row |> Cell.tryDateTime

let textCell name row =
  cell name row |> Cell.tryText
