namespace NemReader

open System

/// Totals for one channel on one day.
type DailyTotal =
  { Nmi: string
    Channel: string
    MeterSerialNumber: string
    Day: DateTime
    Total: float
    Uom: string
    /// The quality method when every reading agrees, or "V" when they differ.
    Quality: string
    /// Number of readings added into the total, including missing ones.
    ReadingCount: int
    /// Readings that carried a value.
    ValidReadings: int
    /// Readings with no value, which add nothing to the total.
    MissingReadings: int }

/// Counts and date range for a single channel.
type ChannelSummary =
  { Nmi: string
    Channel: string
    MeterSerialNumber: string
    Uom: string
    /// Interval length in minutes, or 0 when it cannot be derived.
    IntervalLength: int
    ReadingCount: int
    MissingCount: int
    FirstStart: DateTime option
    LastEnd: DateTime option }

/// The contents of a file described for display.
type FileSummary =
  { VersionHeader: string
    /// True when the file had no header (100) row and NEM12 was assumed.
    HeaderAssumed: bool
    Nmis: string list
    Channels: ChannelSummary list
    NmiCount: int
    ChannelCount: int
    ReadingCount: int
    MissingCount: int
    FirstStart: DateTime option
    LastEnd: DateTime option
    /// Every interval length found in the file, in minutes.
    IntervalLengths: int list
    Warnings: string list }

/// Readings for one channel as parallel arrays, with NaN for missing values.
type ChannelSeries =
  { Nmi: string
    Channel: string
    Uom: string
    IntervalLength: int
    Starts: DateTime[]
    Values: float[] }

/// Summaries and aggregated views of parsed data, for display or export.
module Summary =

  type private ChannelReadings =
    { Nmi: string
      Channel: string
      Readings: Reading list }

  type private ChannelCounts =
    { Readings: int
      Missing: int
      First: DateTime option
      Last: DateTime option }

  type private DayTotals =
    { Total: float
      Qualities: string list
      Uom: string
      SerialNumber: string
      Readings: int
      Missing: int }

  let private channelReadings (data: NemData) : ChannelReadings list =
    let nmis =
      (data.Readings |> Map.toList |> List.map fst) @ (data.Transactions |> Map.toList |> List.map fst)
      |> List.distinct
      |> List.sort

    [ for nmi in nmis do
        let readings = data.Readings |> Map.tryFind nmi |> Option.defaultValue Map.empty

        let transactions =
          data.Transactions |> Map.tryFind nmi |> Option.defaultValue Map.empty

        let channels =
          (readings |> Map.toList |> List.map fst) @ (transactions |> Map.toList |> List.map fst)
          |> List.distinct
          |> List.sort

        for channel in channels ->
          { Nmi = nmi
            Channel = channel
            Readings = readings |> Map.tryFind channel |> Option.defaultValue [] } ]

  /// Days in a channel, with the readings totalled per day.
  let private dailyTotalsFor (channel: ChannelReadings) : DailyTotal list =
    let readings =
      if channel.Channel.Length > 0 && Char.IsDigit channel.Channel[0] then
        SplitDays.splitMultidayReads channel.Readings
      else
        channel.Readings

    readings
    |> List.fold
      (fun (accumulated: Map<DateTime, DayTotals>) (reading: Reading) ->
        let day = reading.TStart.Date

        let previous =
          accumulated
          |> Map.tryFind day
          |> Option.defaultValue
            { Total = 0.0
              Qualities = []
              Uom = ""
              SerialNumber = ""
              Readings = 0
              Missing = 0 }

        let qualities =
          if List.contains reading.QualityMethod previous.Qualities then
            previous.Qualities
          else
            previous.Qualities @ [ reading.QualityMethod ]

        let missing = if Option.isNone reading.ReadValue then previous.Missing + 1 else previous.Missing

        let updated =
          { Total = previous.Total + defaultArg reading.ReadValue 0.0
            Qualities = qualities
            Uom = reading.Uom
            SerialNumber = reading.MeterSerialNumber
            Readings = previous.Readings + 1
            Missing = missing }

        Map.add day updated accumulated)
      Map.empty
    |> Map.toList
    |> List.map (fun (day, totals) ->
      let quality =
        match totals.Qualities with
        | [] -> ""
        | [ quality ] -> quality
        | _ -> "V"

      { Nmi = channel.Nmi
        Channel = channel.Channel
        MeterSerialNumber = totals.SerialNumber
        Day = day
        Total = totals.Total
        Uom = totals.Uom
        Quality = quality
        ReadingCount = totals.Readings
        ValidReadings = totals.Readings - totals.Missing
        MissingReadings = totals.Missing })

  /// Daily totals for every channel in the file.
  let dailyTotals (data: NemData) : DailyTotal list =
    channelReadings data |> List.collect dailyTotalsFor

  /// Daily totals for one channel of one NMI.
  let dailyTotalsForChannel (nmi: string) (channel: string) (data: NemData) : DailyTotal list =
    channelReadings data
    |> List.filter (fun readings -> readings.Nmi = nmi && readings.Channel = channel)
    |> List.collect dailyTotalsFor

  let private summariseChannel (channel: ChannelReadings) : ChannelSummary =
    let counts =
      channel.Readings
      |> List.fold
        (fun (state: ChannelCounts) (reading: Reading) ->
          let missing = if Option.isNone reading.ReadValue then state.Missing + 1 else state.Missing

          let first =
            match state.First with
            | Some start when start <= reading.TStart -> state.First
            | _ -> Some reading.TStart

          let last =
            match state.Last with
            | Some finish when finish >= reading.TEnd -> state.Last
            | _ -> Some reading.TEnd

          { Readings = state.Readings + 1
            Missing = missing
            First = first
            Last = last })
        { Readings = 0
          Missing = 0
          First = None
          Last = None }

    let firstReading = List.tryHead channel.Readings

    let intervalLength =
      firstReading
      |> Option.map (fun reading ->
        let duration = reading.TEnd - reading.TStart
        int duration.TotalMinutes)
      |> Option.defaultValue 0

    { Nmi = channel.Nmi
      Channel = channel.Channel
      MeterSerialNumber =
        firstReading
        |> Option.map (fun reading -> reading.MeterSerialNumber)
        |> Option.defaultValue ""
      Uom =
        firstReading
        |> Option.map (fun reading -> reading.Uom)
        |> Option.defaultValue ""
      IntervalLength = intervalLength
      ReadingCount = counts.Readings
      MissingCount = counts.Missing
      FirstStart = counts.First
      LastEnd = counts.Last }

  /// A summary of every channel in the file.
  let channelSummaries (data: NemData) : ChannelSummary list =
    channelReadings data |> List.map summariseChannel

  /// Describe a parsed file: NMI and channel counts, date range and warnings.
  let ofFile (data: NemData) : FileSummary =
    let channels = channelSummaries data

    let earliest (dates: DateTime list) = dates |> List.sort |> List.tryHead
    let latest (dates: DateTime list) = dates |> List.sortDescending |> List.tryHead

    { VersionHeader = data.Header.VersionHeader
      HeaderAssumed = data.Header.Assumed
      Nmis = channels |> List.map (fun channel -> channel.Nmi) |> List.distinct
      Channels = channels
      NmiCount = channels |> List.map (fun channel -> channel.Nmi) |> List.distinct |> List.length
      ChannelCount = List.length channels
      ReadingCount = channels |> List.sumBy (fun channel -> channel.ReadingCount)
      MissingCount = channels |> List.sumBy (fun channel -> channel.MissingCount)
      FirstStart = channels |> List.choose (fun channel -> channel.FirstStart) |> earliest
      LastEnd = channels |> List.choose (fun channel -> channel.LastEnd) |> latest
      IntervalLengths =
        channels
        |> List.map (fun channel -> channel.IntervalLength)
        |> List.filter (fun minutes -> minutes > 0)
        |> List.distinct
        |> List.sort
      Warnings = data.Warnings }

  /// Readings for one channel as parallel arrays, for plotting.
  let series (nmi: string) (channel: string) (data: NemData) : ChannelSeries option =
    match data.Readings |> Map.tryFind nmi |> Option.bind (Map.tryFind channel) with
    | Some readings when not (List.isEmpty readings) ->
      let summary =
        summariseChannel
          { Nmi = nmi
            Channel = channel
            Readings = readings }

      Some
        { Nmi = nmi
          Channel = channel
          Uom = summary.Uom
          IntervalLength = summary.IntervalLength
          Starts = readings |> List.map (fun reading -> reading.TStart) |> Array.ofList
          Values =
            readings
            |> List.map (fun reading ->
              match reading.ReadValue with
              | Some value -> value
              | None -> nan)
            |> Array.ofList }
    | _ -> None
