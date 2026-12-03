module NemReader.Tests.IncompleteFilesTests

open Xunit
open NemReader
open NemReader.Tests.TestData

[<Fact>]
let ``Reads Powercor files without a header`` () =
  let data = readLoose "invalid/Example_NEM12_powercor.csv"
  Assert.Equal(1, Map.count data.Readings)
  Assert.True(data.Readings.ContainsKey "VABD000163")

[<Fact>]
let ``Skips incomplete interval rows`` () =
  let data = readLoose "invalid/Example_NEM12_incomplete_interval.csv"
  Assert.Equal(1, Map.count data.Readings)
  Assert.True(data.Readings.ContainsKey "VABD000163")

[<Fact>]
let ``Reads both channels from a Powercor file`` () =
  let data = readLoose "invalid/Example_NEM12_powercor.csv"
  let readings = data.Readings.["VABD000163"]
  Assert.Equal(2, Map.count readings)
  Assert.True(readings.ContainsKey "E1")
  Assert.True(readings.ContainsKey "Q1")

[<Fact>]
let ``Reads the interval values from a Powercor file`` () =
  let data = readLoose "invalid/Example_NEM12_powercor.csv"
  let readings = data.Readings.["VABD000163"]

  let e1 = readings.["E1"]
  Assert.Equal(96, List.length e1)
  Assert.Equal(1.11, e1.[10].ReadValue |> Option.get, 1)
  Assert.Equal(3.33, (List.last e1).ReadValue |> Option.get, 1)

  let q1 = readings.["Q1"]
  Assert.Equal(96, List.length q1)
  Assert.Equal(2.22, q1.[10].ReadValue |> Option.get, 1)
  Assert.Equal(4.44, (List.last q1).ReadValue |> Option.get, 1)
  Assert.Equal("A", (List.last q1).QualityMethod)

[<Fact>]
let ``Reads zipped Powercor files`` () =
  let data = readLoose "invalid/Example_NEM12_powercor.csv.zip"
  Assert.Contains("VABD000163", NemData.nmis data)

[<Fact>]
let ``Lists NMIs from a Powercor file`` () =
  let data = readLoose "invalid/Example_NEM12_powercor.csv"
  Assert.Contains("VABD000163", NemData.nmis data)

[<Fact>]
let ``Reads a file with no readings`` () =
  let data = readLoose "invalid/Example_NEM12_empty.csv"
  Assert.Empty(NemData.nmis data)

[<Fact>]
let ``Reads an empty file`` () =
  let data = readLoose "invalid/Example_empty_file.csv"
  Assert.True((Outputs.longFrame DataOptions.defaults data).IsNone)
  Assert.True((Outputs.wideFrame DataOptions.defaults data).IsNone)
