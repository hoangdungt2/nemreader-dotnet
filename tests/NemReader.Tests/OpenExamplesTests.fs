module NemReader.Tests.OpenExamplesTests

open System.IO
open Xunit
open NemReader
open NemReader.Tests.TestData

let private powercorSkips =
  [ "Example_NEM12_powercor.csv"; "Example_NEM12_powercor_missing_fields.csv" ]

[<Fact>]
let ``Parses all unzipped examples`` () =
  for file in Directory.GetFiles(path "unzipped") do
    let name = Path.GetFileName file

    if not (List.contains name powercorSkips) then
      let data = readStrict (Path.Combine("unzipped", name))
      Assert.Contains(data.Header.VersionHeader, [ "NEM12"; "NEM13" ])

[<Fact>]
let ``Loads files from a stream`` () =
  for file in Directory.GetFiles(path "nem12") do
    let name = Path.GetFileName file

    if not (List.contains name powercorSkips) then
      use stream = File.OpenRead file

      match NemFile.readStream { Strict = true } file stream with
      | Ok data -> Assert.Contains(data.Header.VersionHeader, [ "NEM12"; "NEM13" ])
      | Error error -> failwithf "Failed to read %s: %s" name (NemError.describe error)

[<Fact>]
let ``Parses all NEM12 examples`` () =
  let skips =
    [ "NEM12#Scenario10#ETSAMDP#NEMMCO.zip"; "Example_NEM12_powercor.csv.zip" ]

  for file in Directory.GetFiles(path "nem12") do
    let name = Path.GetFileName file

    if not (List.contains name skips) then
      let data = readStrict (Path.Combine("nem12", name))
      Assert.Equal("NEM12", data.Header.VersionHeader)

[<Fact>]
let ``Parses all NEM13 examples`` () =
  for file in Directory.GetFiles(path "nem13") do
    let name = Path.GetFileName file
    let data = readStrict (Path.Combine("nem13", name))
    Assert.Equal("NEM13", data.Header.VersionHeader)
