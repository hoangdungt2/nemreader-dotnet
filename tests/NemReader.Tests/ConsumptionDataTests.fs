module NemReader.Tests.ConsumptionDataTests

open Xunit
open NemReader
open NemReader.Tests.TestData

[<Fact>]
let ``Reads NEM13 consumption data`` () =
  let data = readStrict "unzipped/Example_NEM13_consumption_data.csv"
  let readings = data.Readings.["VABC005890"].["11"]
  Assert.NotEmpty readings

  let runningTotals =
    readings
    |> List.map (fun reading -> defaultArg reading.ReadValue 0.0)
    |> List.scan (+) 0.0
    |> List.tail

  for total in runningTotals do
    Assert.Equal(1312.1, total, 1)
