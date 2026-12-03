namespace NemReader

open System
open System.Globalization
open System.IO

/// Options for the long, wide and per NMI table layouts.
type DataOptions =
  { /// Split readings that span more than one day.
    SplitDays: bool
    /// Resample readings to this many minutes, when set.
    SetInterval: int option }

module DataOptions =
  let defaults =
    { SplitDays = false
      SetInterval = None }

/// Tabular output in the long and wide layouts, plus CSV files.
module Outputs =

  type private Channel =
    { Nmi: string
      Suffix: string
      Readings: Reading list }

  type private LongRow =
    { Nmi: string
      Suffix: string
      SerialNumber: string
      TStart: DateTime
      TEnd: DateTime
      Value: float option
      Quality: string
      EventCode: string
      EventDesc: string }

  type private DaySummary =
    { Total: float
      Qualities: string list
      Uom: string
      SerialNumber: string }

  let private toLongRow (nmi: string) (suffix: string) (reading: Reading) =
    { Nmi = nmi
      Suffix = suffix
      SerialNumber = reading.MeterSerialNumber
      TStart = reading.TStart
      TEnd = reading.TEnd
      Value = reading.ReadValue
      Quality = reading.QualityMethod
      EventCode = reading.EventCode
      EventDesc = reading.EventDesc }

  /// Readings for every channel, in NMI and channel order.
  let private channelReadings (options: DataOptions) (data: NemData) : Channel list =
    [ for nmi, channels in Map.toList data.Readings do
        for suffix, readings in Map.toList channels do
          let split =
            if options.SplitDays || Option.isSome options.SetInterval then
              SplitDays.splitMultidayReads readings
            else
              readings

          let resampled =
            match options.SetInterval with
            | Some minutes when minutes > 0 -> SplitDays.makeSetInterval minutes split
            | _ -> split

          { Nmi = nmi
            Suffix = suffix
            Readings = resampled } ]

  /// One row per reading, with the NMI and channel as columns.
  let longFrame (options: DataOptions) (data: NemData) : Frame option =
    match channelReadings options data with
    | [] -> None
    | channels ->
      let cells (row: LongRow) =
        Map.ofList
          [ "nmi", Cell.Text row.Nmi
            "suffix", Cell.Text row.Suffix
            "serno", Cell.Text row.SerialNumber
            "t_start", Cell.Timestamp row.TStart
            "t_end", Cell.Timestamp row.TEnd
            "value",
            (match row.Value with
             | Some value -> Cell.Number value
             | None -> Cell.Null)
            "quality", Cell.Text row.Quality
            "evt_code", Cell.Text row.EventCode
            "evt_desc", Cell.Text row.EventDesc ]

      Some
        { Columns = [ "nmi"; "suffix"; "serno"; "t_start"; "t_end"; "value"; "quality"; "evt_code"; "evt_desc" ]
          Rows =
            [ for channel in channels do
                for reading in channel.Readings -> toLongRow channel.Nmi channel.Suffix reading ]
            |> List.map cells }

  /// One row per interval with a column per channel.
  let wideFrame (options: DataOptions) (data: NemData) : Frame option =
    match channelReadings options data with
    | [] -> None
    | channels ->
      let rows =
        [ for channel in channels do
            for reading in channel.Readings -> channel.Nmi, toLongRow channel.Nmi channel.Suffix reading ]

      let grouped =
        rows
        |> List.fold
          (fun (accumulated: Map<string * DateTime * DateTime, Map<string, LongRow>>) (nmi, row) ->
            let key = nmi, row.TStart, row.TEnd

            let inner =
              accumulated
              |> Map.tryFind key
              |> Option.defaultValue Map.empty
              |> Map.add row.Suffix row

            Map.add key inner accumulated)
          Map.empty

      let suffixes = channels |> List.map (fun channel -> channel.Suffix) |> List.distinct
      let rowCount = Map.count grouped

      let promoted column =
        if rowCount = 0 then
          None
        else
          let nullFraction suffix =
            let missing =
              grouped
              |> Map.toList
              |> List.filter (fun (_, inner) -> not (Map.containsKey suffix inner))
              |> List.length

            float missing / float rowCount

          suffixes
          |> List.tryFind (fun suffix -> nullFraction suffix < 0.5)
          |> Option.map (fun suffix -> column, suffix)

      let promotedColumns =
        [ promoted "quality"; promoted "evt_code"; promoted "evt_desc" ] |> List.choose id

      let cells (nmi: string, tStart: DateTime, tEnd: DateTime) (inner: Map<string, LongRow>) =
        let values =
          suffixes
          |> List.map (fun suffix ->
            suffix,
            match Map.tryFind suffix inner with
            | Some row ->
              match row.Value with
              | Some value -> Cell.Number value
              | None -> Cell.Null
            | None -> Cell.Null)

        let promotedCells =
          promotedColumns
          |> List.map (fun (column, suffix) ->
            column,
            match Map.tryFind suffix inner with
            | Some row ->
              match column with
              | "quality" -> Cell.Text row.Quality
              | "evt_code" -> Cell.Text row.EventCode
              | _ -> Cell.Text row.EventDesc
            | None -> Cell.Null)

        Map.ofList (
          [ "nmi", Cell.Text nmi; "t_start", Cell.Timestamp tStart; "t_end", Cell.Timestamp tEnd ]
          @ values
          @ promotedCells
        )

      Some
        { Columns = [ "nmi"; "t_start"; "t_end" ] @ suffixes @ (promotedColumns |> List.map fst)
          Rows = grouped |> Map.toList |> List.map (fun (key, inner) -> cells key inner) }

  /// The wide layout, one frame per NMI.
  let perNmiFrames (options: DataOptions) (data: NemData) : (string * Frame) list =
    match wideFrame options data with
    | None -> []
    | Some frame ->
      frame.Rows
      |> List.choose (fun row -> Frame.cellText "nmi" row)
      |> List.distinct
      |> List.map (fun nmi ->
        let nmiFrame =
          frame
          |> Frame.filter (fun row -> Frame.cellText "nmi" row = Some nmi)
          |> Frame.dropColumn "nmi"

        nmi, nmiFrame)

  let private saveCsv (headings: string list) (rows: string list list) (path: string) =
    let lines = Csv.formatRow headings :: List.map Csv.formatRow rows
    File.WriteAllText(path, String.concat "\n" lines + "\n")
    path

  let private dailyRows
    (nmi: string)
    (transactions: ChannelTransactions)
    (readings: ChannelReadings)
    : string list list =
    transactions
    |> Map.toList
    |> List.map fst
    |> List.collect (fun channel ->
      let channelReadings = readings |> Map.tryFind channel |> Option.defaultValue []

      let reads =
        if channel.Length > 0 && Char.IsDigit channel[0] then
          SplitDays.splitMultidayReads channelReadings
        else
          channelReadings

      let summary =
        reads
        |> List.fold
          (fun (accumulated: Map<string, DaySummary>) (reading: Reading) ->
            let day = reading.TStart.ToString("yyyyMMdd", CultureInfo.InvariantCulture)

            let previous =
              accumulated
              |> Map.tryFind day
              |> Option.defaultValue
                { Total = 0.0
                  Qualities = []
                  Uom = ""
                  SerialNumber = "" }

            let qualities =
              if List.contains reading.QualityMethod previous.Qualities then
                previous.Qualities
              else
                previous.Qualities @ [ reading.QualityMethod ]

            let updated =
              { Total = previous.Total + defaultArg reading.ReadValue 0.0
                Qualities = qualities
                Uom = reading.Uom
                SerialNumber = reading.MeterSerialNumber }

            Map.add day updated accumulated)
          Map.empty

      summary
      |> Map.toList
      |> List.map (fun (day, summary) ->
        let quality =
          match summary.Qualities with
          | [] -> ""
          | [ quality ] -> quality
          | _ -> "V"

        [ nmi
          summary.SerialNumber
          day
          channel
          summary.Total.ToString(CultureInfo.InvariantCulture)
          summary.Uom
          quality ]))

  /// Write a transposed CSV for every NMI, returning the paths written.
  let saveTransposedCsv (outputDir: string) (setInterval: int option) (data: NemData) : string list =
    Directory.CreateDirectory outputDir |> ignore

    match wideFrame { SplitDays = false; SetInterval = setInterval } data with
    | None -> []
    | Some frame ->
      NemData.nmis data
      |> List.map (fun nmi ->
        let nmiFrame =
          frame
          |> Frame.filter (fun row -> Frame.cellText "nmi" row = Some nmi)
          |> Frame.dropColumn "nmi"

        let lastDate =
          Frame.last nmiFrame
          |> Option.bind (Frame.cell "t_start")
          |> Option.bind Cell.tryDateTime
          |> Option.map (fun date -> date.ToString("yyyyMMdd", CultureInfo.InvariantCulture))
          |> Option.defaultValue ""

        let path = Path.Combine(outputDir, $"{nmi}_{lastDate}_transposed.csv")
        Frame.writeCsv path nmiFrame
        path)

  /// Write daily totals for every NMI, returning the path written.
  let saveDailyCsv (outputDir: string) (fileName: string) (data: NemData) : string =
    Directory.CreateDirectory outputDir |> ignore

    let stem = Path.GetFileNameWithoutExtension fileName
    let path = Path.Combine(outputDir, $"{stem}_daily_totals.csv")

    let headings =
      [ "nmi"; "meter_sn"; "day"; "channel"; "day_total"; "uom"; "quality_method" ]

    let rows =
      NemData.nmis data
      |> List.collect (fun nmi ->
        let transactions =
          data.Transactions |> Map.tryFind nmi |> Option.defaultValue Map.empty

        let readings =
          data.Readings |> Map.tryFind nmi |> Option.defaultValue Map.empty

        dailyRows nmi transactions readings)

    saveCsv headings rows path

  /// Read a file and write a transposed CSV for every NMI.
  let outputAsCsv (fileName: string) (outputDir: string) (setInterval: int option) : Result<string list, NemError> =
    NemFile.read fileName
    |> Result.map (saveTransposedCsv outputDir setInterval)

  /// Read a file and write daily totals for every NMI.
  let outputAsDailyCsv (fileName: string) (outputDir: string) : Result<string, NemError> =
    NemFile.read fileName |> Result.map (saveDailyCsv outputDir fileName)

  /// The wide layout for every NMI, with quality renamed to quality_method.
  let outputAsDataFrames (options: DataOptions) (fileName: string) : Result<(string * Frame) list, NemError> =
    NemFile.read fileName
    |> Result.map (fun data ->
      perNmiFrames options data
      |> List.map (fun (nmi, frame) -> nmi, Frame.renameColumn "quality" "quality_method" frame))

  /// NMIs in a file, with the channels recorded for each one.
  let nmisInFile (fileName: string) : Result<(string * string list) list, NemError> =
    NemFile.read fileName |> Result.map NemData.nmiChannels
