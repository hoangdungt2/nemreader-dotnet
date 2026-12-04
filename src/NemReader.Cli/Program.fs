module Program

open System
open NemReader.Cli

[<EntryPoint>]
let main argv =
  CommandLine.run Console.Out (List.ofArray argv)
