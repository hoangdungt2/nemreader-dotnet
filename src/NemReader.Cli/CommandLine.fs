module NemReader.Cli.CommandLine

open System
open System.IO
open System.Reflection
open NemReader

/// Package version, taken from the assembly metadata.
let version =
  let assemblyVersion = Assembly.GetExecutingAssembly().GetName().Version
  let build = max assemblyVersion.Build 0
  $"{assemblyVersion.Major}.{assemblyVersion.Minor}.{build}"

let private usage: string =
  String.concat
    "\n"
    [ "nemreader"
      ""
      "Parse AEMO NEM12 and NEM13 meter data files."
      ""
      "Usage:"
      "  nemreader <command> [options]"
      ""
      "Commands:"
      "  list-nmis <file>          List the NMIs and channels in a file"
      "  output-csv <file>         Write a transposed CSV for every NMI"
      "  output-csv-daily <file>   Write a daily totals CSV"
      "  --version                 Show the version"
      ""
      "Options:"
      "  --verbose                 Show parser warnings"
      "  --set-interval <minutes>  Resample readings to a fixed interval"
      "  --outdir <directory>      Output directory (default: .)" ]

/// Split arguments into positionals and options.
let private parseArgs (args: string list) =
  let rec loop (positionals: string list) (options: Map<string, string option>) (remaining: string list) =
    match remaining with
    | [] -> List.rev positionals, options
    | argument :: rest when argument.StartsWith "--" ->
      let name = argument.Substring 2

      match rest with
      | value :: more when not (value.StartsWith "--") -> loop positionals (Map.add name (Some value) options) more
      | _ -> loop positionals (Map.add name None options) rest
    | argument :: rest -> loop (argument :: positionals) options rest

  loop [] Map.empty args

/// Run a command, writing output to the given writer and returning an exit code.
let run (output: TextWriter) (args: string list) : int =
  let positionals, options = parseArgs args

  let optionValue name =
    options |> Map.tryFind name |> Option.flatten

  let verbose = Map.containsKey "verbose" options
  let outDir = optionValue "outdir" |> Option.defaultValue "."

  let setInterval =
    optionValue "set-interval"
    |> Option.bind (fun text ->
      match Int32.TryParse text with
      | true, minutes -> Some minutes
      | _ -> None)

  let printWarnings (warnings: string list) =
    if verbose then
      warnings |> List.iter (fun warning -> output.WriteLine warning)

  match positionals with
  | [] when Map.containsKey "version" options ->
    output.WriteLine $"nemreader version: {version}"
    0
  | [] when Map.containsKey "help" options || Map.containsKey "h" options ->
    output.WriteLine usage
    0
  | [] ->
    output.WriteLine usage
    0
  | "list-nmis" :: fileName :: _ ->
    match NemFile.read fileName with
    | Error error ->
      output.WriteLine(NemError.describe error)
      1
    | Ok data ->
      printWarnings data.Warnings
      output.WriteLine "The following NMI[suffix] exist in this file:"

      for nmi, suffixes in NemData.nmiChannels data do
        let suffixList = String.concat "," suffixes
        output.WriteLine $"{nmi}[{suffixList}]"

      0
  | "output-csv" :: fileName :: _ ->
    match NemFile.read fileName with
    | Error error ->
      output.WriteLine(NemError.describe error)
      1
    | Ok data ->
      printWarnings data.Warnings

      let paths = Outputs.saveTransposedCsv outDir setInterval data

      if List.isEmpty paths then
        output.WriteLine "No readings found in this file"

      for path in paths do
        output.WriteLine $"Created {path}"

      0
  | "output-csv-daily" :: fileName :: _ ->
    match NemFile.read fileName with
    | Error error ->
      output.WriteLine(NemError.describe error)
      1
    | Ok data ->
      printWarnings data.Warnings
      let path = Outputs.saveDailyCsv outDir fileName data
      output.WriteLine $"Created {path}"
      0
  | command :: _ ->
    output.WriteLine $"Unknown command: {command}"
    output.WriteLine usage
    1
