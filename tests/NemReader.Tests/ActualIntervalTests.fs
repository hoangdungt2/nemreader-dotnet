module NemReader.Tests.ActualIntervalTests

open Xunit
open NemReader
open NemReader.Tests.TestData

let private data =
  readStrict "unzipped/Example_NEM12_actual_interval.csv"

[<Fact>]
let ``Reads the NMI from a NEM12 file`` () =
  Assert.Equal(1, Map.count data.Readings)
  Assert.True(data.Readings.ContainsKey "VABD000163")

[<Fact>]
let ``Reads both channels`` () =
  let readings = data.Readings.["VABD000163"]
  Assert.Equal(2, Map.count readings)
  Assert.True(readings.ContainsKey "E1")
  Assert.True(readings.ContainsKey "Q1")

[<Fact>]
let ``Reads the interval values`` () =
  let readings = data.Readings.["VABD000163"]

  let e1 = readings.["E1"]
  Assert.Equal(48, List.length e1)
  Assert.Equal(1.11, e1.[10].ReadValue |> Option.get, 1)
  Assert.Equal(1.11, (List.last e1).ReadValue |> Option.get, 1)

  let q1 = readings.["Q1"]
  Assert.Equal(48, List.length q1)
  Assert.Equal(2.22, q1.[10].ReadValue |> Option.get, 1)
  Assert.Equal(2.22, (List.last q1).ReadValue |> Option.get, 1)
  Assert.Equal("A", (List.last q1).QualityMethod)
