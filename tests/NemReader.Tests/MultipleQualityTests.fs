module NemReader.Tests.MultipleQualityTests

open Xunit
open NemReader
open NemReader.Tests.TestData

let private readings =
  let data = readStrict "unzipped/Example_NEM12_multiple_quality.csv"
  data.Readings.["CCCC123456"].["E1"]

[<Fact>]
let ``Reads readings with several quality methods`` () =
  Assert.Equal(48, List.length readings)
  Assert.Equal(18.023, readings.[0].ReadValue |> Option.get, 1)
  Assert.Equal(14.733, (List.last readings).ReadValue |> Option.get, 1)

[<Fact>]
let ``Applies quality methods from event rows`` () =
  Assert.Equal("F14", readings.[0].QualityMethod)
  Assert.Equal("F14", readings.[10].QualityMethod)
  Assert.Equal("F14", readings.[19].QualityMethod)
  Assert.Equal("A", readings.[20].QualityMethod)
  Assert.Equal("A", readings.[22].QualityMethod)
  Assert.Equal("A", readings.[23].QualityMethod)
  Assert.Equal("S14", readings.[25].QualityMethod)
  Assert.Equal("S14", readings.[30].QualityMethod)
  Assert.Equal("S14", readings.[47].QualityMethod)
