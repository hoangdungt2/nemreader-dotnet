module NemReader.Tests.CliTests

open System.IO
open Xunit
open NemReader
open NemReader.Cli
open NemReader.Tests.TestData

let private run args =
  use writer = new StringWriter()
  let exitCode = CommandLine.run writer args
  exitCode, writer.ToString()

[<Fact>]
let ``Prints the version`` () =
  let exitCode, output = run [ "--version" ]
  Assert.Contains("nemreader version:", output)
  Assert.Equal(0, exitCode)

[<Fact>]
let ``Lists NMIs`` () =
  let exitCode, output =
    run [ "list-nmis"; path "unzipped/Example_NEM12_actual_interval.csv"; "--verbose" ]

  Assert.Contains("The following NMI[suffix] exist in this file:", output)
  Assert.Equal(0, exitCode)

[<Fact>]
let ``Writes a transposed CSV`` () =
  withTempDir (fun directory ->
    let exitCode, output =
      run
        [ "output-csv"
          path "invalid/Example_NEM12_missing_header.csv"
          "--verbose"
          "--outdir"
          directory ]

    Assert.Contains("Created", output)
    Assert.Equal(0, exitCode))

[<Fact>]
let ``Writes a daily CSV`` () =
  withTempDir (fun directory ->
    let exitCode, output =
      run
        [ "output-csv-daily"
          path "unzipped/Example_NEM12_actual_interval.csv"
          "--verbose"
          "--outdir"
          directory ]

    Assert.Contains("Created", output)
    Assert.Equal(0, exitCode))
