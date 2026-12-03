module Program

open System
open NemReader

[<EntryPoint>]
let main argv =
  CommandLine.run Console.Out (List.ofArray argv)
