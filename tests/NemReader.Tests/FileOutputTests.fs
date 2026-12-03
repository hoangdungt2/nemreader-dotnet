module NemReader.Tests.FileOutputTests

open System
open Xunit
open NemReader
open NemReader.Tests.TestData

[<Fact>]
let ``Lists NMIs and channels in a file`` () =
  let items =
    Outputs.nmisInFile (path "unzipped/Example_NEM12_multiple_meters.csv")
    |> Result.defaultValue []

  let nmis = items |> List.map fst
  Assert.Contains("NCDE001111", nmis)
  Assert.Contains("NDDD001888", nmis)

  let suffixes = items |> List.map snd
  Assert.Contains("E1", suffixes.[0])
  Assert.DoesNotContain("E1", suffixes.[1])
  Assert.Contains("B1", suffixes.[1])

[<Fact>]
let ``Writes a transposed CSV per NMI`` () =
  withTempDir (fun directory ->
    match Outputs.outputAsCsv (path "unzipped/Example_NEM12_actual_interval.csv") directory None with
    | Ok paths -> Assert.Equal(1, List.length paths)
    | Error error -> failwith (NemError.describe error))

[<Fact>]
let ``Writes a daily totals CSV`` () =
  withTempDir (fun directory ->
    match Outputs.outputAsDailyCsv (path "unzipped/Example_NEM12_actual_interval.csv") directory with
    | Ok path -> Assert.Contains("Example_NEM12_actual_interval_daily_totals.csv", path)
    | Error error -> failwith (NemError.describe error))

[<Fact>]
let ``Outputs a frame per NMI`` () =
  match
    Outputs.outputAsDataFrames
      { SplitDays = true; SetInterval = None }
      (path "unzipped/Example_NEM12_actual_interval.csv")
  with
  | Ok frames ->
    for nmi, frame in frames do
      Assert.False(String.IsNullOrEmpty nmi)
      Assert.Equal("A", Frame.column "quality_method" frame |> List.head |> Cell.asString)
  | Error error -> failwith (NemError.describe error)

[<Fact>]
let ``Outputs channels with different interval lengths`` () =
  match
    Outputs.outputAsDataFrames
      { SplitDays = true; SetInterval = None }
      (path "unzipped/Example_NEM12_different_interval_length.csv")
  with
  | Ok frames ->
    let nmi, frame = List.head frames
    Assert.False(String.IsNullOrEmpty nmi)
    Assert.Equal(144, Frame.countColumn "V1" frame)
    Assert.Equal(48, Frame.countColumn "E1" frame)
  | Error error -> failwith (NemError.describe error)

[<Fact>]
let ``Outputs NEM13 frames`` () =
  match
    Outputs.outputAsDataFrames
      { SplitDays = true; SetInterval = None }
      (path "unzipped/Example_NEM13_forward_estimate.csv")
  with
  | Ok frames ->
    for nmi, frame in frames do
      Assert.False(String.IsNullOrEmpty nmi)
      Assert.Equal("E64", Frame.column "quality_method" frame |> List.head |> Cell.asString)
  | Error error -> failwith (NemError.describe error)
