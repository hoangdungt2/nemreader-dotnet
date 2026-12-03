module NemReader.Tests.InvalidIntervalMixingTests

open Xunit
open NemReader.Tests.TestData

let private expectFailure (relative: string) =
  match tryRead relative with
  | Error _ -> ()
  | Ok _ -> failwithf "Expected %s to fail to parse" relative

[<Fact>]
let ``Rejects 15 minute headers with 30 minute readings`` () =
  expectFailure "invalid/Example_NEM12_15min_200_30min_300.csv"

[<Fact>]
let ``Rejects 30 minute headers with 15 minute events`` () =
  expectFailure "invalid/Example_NEM12_30min_200_15min_400.csv"

[<Fact(Skip = "breaks other use cases")>]
let ``Rejects 30 minute headers with 15 minute readings`` () =
  expectFailure "invalid/Example_NEM12_30min_200_15min_300.csv"

[<Fact(Skip = "needs a parser that can detect this")>]
let ``Rejects 15 minute headers with 30 minute events`` () =
  expectFailure "invalid/Example_NEM12_15min_200_30min_400.csv"
