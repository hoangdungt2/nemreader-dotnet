module NemReader.Tests.LegacyTests

open Xunit
open NemReader
open NemReader.Tests.TestData

[<Fact>]
let ``Reads a file with the simple API`` () =
  let data = readLoose "unzipped/Example_NEM12_actual_interval.csv"
  Assert.Equal(1, Map.count data.Readings)
  Assert.True(data.Readings.ContainsKey "VABD000163")
