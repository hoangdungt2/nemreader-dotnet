module NemReader.Tests.ManyNmisTests

open Xunit
open NemReader
open NemReader.Tests.TestData

[<Fact>]
let ``Reads a file with many NMIs`` () =
  let data = readStrict "Example_NEM12_ManyNMIs.zip"
  let frame = Outputs.longFrame DataOptions.defaults data |> Option.get
  Assert.Equal(57024, Frame.count frame)
