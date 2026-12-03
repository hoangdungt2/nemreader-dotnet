module NemReader.Tests.UnitCapitalisationTests

open System
open Xunit
open NemReader
open NemReader.Tests.TestData

[<Fact>]
let ``Unit capitalisation does not change aggregation`` () =
  // Capitalisation of the units should not affect how values are resampled.
  let data = readStrict "unzipped/Example_NEM12_upper_case_units.csv"

  let frame interval =
    Outputs.wideFrame { DataOptions.defaults with SplitDays = true; SetInterval = Some interval } data
    |> Option.get

  for KeyValue (_, channels) in data.Readings do
    for KeyValue (_, readings) in channels do
      let first = List.head readings
      Assert.Equal(TimeSpan.FromMinutes 30.0, first.TEnd - first.TStart)
      Assert.Contains("H", first.Uom)

  for nmi in NemData.nmis data do
    let sum interval =
      frame interval
      |> Frame.filter (fun row -> textCell "nmi" row = Some nmi)
      |> Frame.sumColumn "E1"

    let sum15 = sum 15
    let sum30 = sum 30
    let sum60 = sum 60

    // Units are in KWH, so the values are summed rather than averaged.
    Assert.True(abs (sum30 - sum60) < 1e-9)
    Assert.True(abs (sum30 - sum15) < 1e-9)
