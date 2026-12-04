module NemReader.Tests.SummaryTests

open System
open System.Globalization
open Xunit
open NemReader
open NemReader.Tests.TestData

let private nem12 (values: string list) =
  String.concat
    "\n"
    [ "100,NEM12,200506081149,UNITEDDP,NEMMCO"
      "200,NEM1201009,E1E2,1,E1,N1,METSER123,kWh,30,"
      "300,20050301," + String.concat "," values + ",,,,"
      "900" ]

let private parse (text: string) : NemData =
  match NemFile.readText ReadOptions.defaults "test.csv" text with
  | Ok data -> data
  | Error error -> failwith (NemError.describe error)

[<Fact>]
let ``Summarises a file`` () =
  let data = readStrict "unzipped/Example_NEM12_actual_interval.csv"
  let summary = Summary.ofFile data

  Assert.Equal("NEM12", summary.VersionHeader)
  Assert.False summary.HeaderAssumed
  Assert.Equal<string list>([ "VABD000163" ], summary.Nmis)
  Assert.Equal(1, summary.NmiCount)
  Assert.Equal(2, summary.ChannelCount)
  Assert.Equal(96, summary.ReadingCount)
  Assert.Equal(0, summary.MissingCount)
  Assert.Equal<int list>([ 30 ], summary.IntervalLengths)
  Assert.Equal<DateTime option>(Some(DateTime(2004, 2, 1)), summary.FirstStart)
  Assert.Equal<DateTime option>(Some(DateTime(2004, 2, 2)), summary.LastEnd)
  Assert.Empty summary.Warnings

[<Fact>]
let ``Summarises every NMI and channel`` () =
  let data = readStrict "unzipped/Example_NEM12_multiple_meters.csv"
  let summary = Summary.ofFile data

  Assert.Equal<string list>([ "NCDE001111"; "NDDD001888" ], summary.Nmis)
  Assert.Equal(2, summary.NmiCount)
  Assert.Equal(6, summary.ChannelCount)
  Assert.Equal(1152, summary.ReadingCount)

  let channels =
    summary.Channels
    |> List.map (fun channel -> channel.Nmi, channel.Channel)
    |> set

  Assert.Contains(("NCDE001111", "E1"), channels)
  Assert.Contains(("NCDE001111", "E2"), channels)
  Assert.Contains(("NDDD001888", "K2"), channels)

  for channel in summary.Channels do
    Assert.Equal(192, channel.ReadingCount)
    Assert.Equal(15, channel.IntervalLength)

[<Fact>]
let ``Counts missing readings`` () =
  let text = nem12 ([ "1"; ""; "3" ] @ List.replicate 45 "1")
  let summary = Summary.ofFile (parse text)

  Assert.Equal(1, summary.NmiCount)
  Assert.Equal(1, summary.ChannelCount)
  Assert.Equal(48, summary.ReadingCount)
  Assert.Equal(1, summary.MissingCount)

[<Fact>]
let ``Counts valid and missing readings per day`` () =
  let text = nem12 ([ "1"; ""; "3" ] @ List.replicate 45 "1")
  let totals = Summary.dailyTotals (parse text)

  Assert.Single totals |> ignore
  let total = totals.Head
  Assert.Equal(48, total.ReadingCount)
  Assert.Equal(47, total.ValidReadings)
  Assert.Equal(1, total.MissingReadings)
  Assert.Equal(49.0, total.Total, 6)

[<Fact>]
let ``Totals readings per day`` () =
  let data = readStrict "unzipped/Example_NEM12_multiple_meters.csv"
  let totals = Summary.dailyTotals data

  Assert.Equal(12, totals.Length)
  Assert.Equal(46080.0, totals |> List.sumBy (fun total -> total.Total), 6)

  for total in totals do
    Assert.Equal(96, total.ReadingCount)

  let e2 =
    totals |> List.find (fun total -> total.Nmi = "NCDE001111" && total.Channel = "E2")

  Assert.Equal(9600.0, e2.Total, 6)
  Assert.Equal("Wh", e2.Uom)
  Assert.Equal(DateTime(2003, 12, 4), e2.Day)

[<Fact>]
let ``Totals one channel per day`` () =
  let data = readStrict "unzipped/Example_NEM12_multiple_meters.csv"
  let totals = Summary.dailyTotalsForChannel "NDDD001888" "K2" data

  Assert.Equal(2, totals.Length)

  for total in totals do
    Assert.Equal(4800.0, total.Total, 6)

  Assert.Equal<string list>(
    [ "20031204"; "20031205" ],
    totals |> List.map (fun total -> total.Day.ToString("yyyyMMdd", CultureInfo.InvariantCulture))
  )

[<Fact>]
let ``Marks days with mixed quality methods`` () =
  let data = readStrict "unzipped/Example_NEM12_multiple_quality.csv"
  let totals = Summary.dailyTotals data

  Assert.NotEmpty totals

  for total in totals do
    Assert.Equal("V", total.Quality)

[<Fact>]
let ``Returns a series with NaN for missing values`` () =
  let text = nem12 ([ "1"; ""; "3" ] @ List.replicate 45 "2.5")
  let series = Summary.series "NEM1201009" "E1" (parse text)

  match series with
  | None -> failwith "Expected a series"
  | Some series ->
    Assert.Equal(48, series.Starts.Length)
    Assert.Equal(48, series.Values.Length)
    Assert.Equal(30, series.IntervalLength)
    Assert.Equal("kWh", series.Uom)
    Assert.Equal(DateTime(2005, 3, 1), series.Starts[0])
    Assert.Equal(DateTime(2005, 3, 1, 0, 30, 0), series.Starts[1])
    Assert.Equal(1.0, series.Values[0])
    Assert.True(Double.IsNaN series.Values[1])
    Assert.Equal(3.0, series.Values[2])
    Assert.Equal(2.5, series.Values[47])

[<Fact>]
let ``Returns no series for an unknown channel`` () =
  let data = readStrict "unzipped/Example_NEM12_actual_interval.csv"
  Assert.True((Summary.series "VABD000163" "N2" data).IsNone)
  Assert.True((Summary.series "VABD999999" "E1" data).IsNone)
