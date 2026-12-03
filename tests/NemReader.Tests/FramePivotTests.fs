module NemReader.Tests.FramePivotTests

open Xunit
open NemReader
open NemReader.Tests.TestData

[<Fact>]
let ``Pivots channels into columns`` () =
  let data = readStrict "Example_different_intervals.zip"

  let frame =
    Outputs.wideFrame DataOptions.defaults data |> Option.get

  // The intervals differ, so there are 48 half hour and 144 ten minute rows.
  for column in [ "t_start"; "E1"; "E2"; "V1"; "quality"; "evt_code"; "evt_desc" ] do
    Assert.Contains(column, frame.Columns)

  Assert.Equal(192, Frame.count frame)

  let frame10 =
    Outputs.wideFrame { DataOptions.defaults with SetInterval = Some 10 } data
    |> Option.get

  for column in [ "t_start"; "E1"; "E2"; "V1"; "quality"; "evt_code"; "evt_desc" ] do
    Assert.Contains(column, frame10.Columns)

  Assert.Equal(144, Frame.count frame10)

  let frame30 =
    Outputs.wideFrame { DataOptions.defaults with SetInterval = Some 30 } data
    |> Option.get

  for column in [ "t_start"; "E1"; "E2"; "V1"; "quality"; "evt_code"; "evt_desc" ] do
    Assert.Contains(column, frame30.Columns)

  Assert.Equal(48, Frame.count frame30)

[<Fact>]
let ``Keeps rows when a channel starts later`` () =
  let data = readStrict "unzipped/Example_NEM12_partialchannel.csv"

  let frame =
    Outputs.wideFrame { DataOptions.defaults with SetInterval = Some 30 } data
    |> Option.get

  for column in [ "t_start"; "B1"; "E1"; "quality"; "evt_code"; "evt_desc" ] do
    Assert.Contains(column, frame.Columns)

  Assert.Equal(1488, Frame.count frame)

  // Only B1 is missing days, so the other columns have no gaps.
  for column in [ "t_start"; "E1"; "quality"; "evt_code"; "evt_desc" ] do
    Assert.Equal(0, Frame.count frame - Frame.countColumn column frame)
