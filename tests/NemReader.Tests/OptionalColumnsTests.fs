module NemReader.Tests.OptionalColumnsTests

open Xunit
open NemReader
open NemReader.Tests.TestData

[<Fact>]
let ``Reads a NEM12 file without a scheduled read date`` () =
  let data = readStrict "unzipped/Example_NEM12_no_scheduled_read.csv"
  Assert.Equal(96, data.Readings["NMI111"]["E1"] |> List.length)
