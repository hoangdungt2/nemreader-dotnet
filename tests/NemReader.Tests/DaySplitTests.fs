module NemReader.Tests.DaySplitTests

open Xunit
open NemReader
open NemReader.Tests.TestData

let private frames interval =
  match
    Outputs.outputAsDataFrames
      { SplitDays = true; SetInterval = Some interval }
      (path "unzipped/Example_NEM12_actual_interval.csv")
  with
  | Ok frames -> frames
  | Error error -> failwith (NemError.describe error)

[<Fact>]
let ``Splits intervals down to one minute`` () =
  for _, frame in frames 1 do
    let first = Frame.item 0 frame |> Option.get
    let tStart = dateCell "t_start" first |> Option.get
    let tEnd = dateCell "t_end" first |> Option.get

    Assert.Equal(60.0, (tEnd - tStart).TotalSeconds)
    Assert.Equal(1.111 / 30.0, floatCell "E1" first |> Option.get)

[<Fact>]
let ``Groups intervals up to one hour`` () =
  for _, frame in frames 60 do
    let first = Frame.item 0 frame |> Option.get
    let tStart = dateCell "t_start" first |> Option.get
    let tEnd = dateCell "t_end" first |> Option.get

    Assert.Equal(60.0 * 60.0, (tEnd - tStart).TotalSeconds)
    Assert.Equal(1.111 * 2.0, floatCell "E1" first |> Option.get)
