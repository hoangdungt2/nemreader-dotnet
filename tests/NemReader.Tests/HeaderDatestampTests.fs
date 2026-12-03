module NemReader.Tests.HeaderDatestampTests

open System
open Xunit
open NemReader
open NemReader.Tests.TestData

[<Fact>]
let ``Parses Date12 header timestamps`` () =
  // 200402070911 is 2004-02-07 09:11
  let data = readStrict "unzipped/Example_NEM12_multiple_meters.csv"
  Assert.Equal(DateTime(2004, 2, 7, 9, 11, 0), data.Header.CreationDate |> Option.get)
