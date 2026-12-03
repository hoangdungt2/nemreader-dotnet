namespace NemReader

open System

/// Parsers for the record types defined by the NEM12 and NEM13 formats.
module Parsing =

  [<Literal>]
  let MinutesPerDay = 24 * 60

  /// Header record (100).
  let parseHeaderRow (fileName: string) (row: string list) : Result<HeaderRecord, string> =
    match row with
    | _ :: version :: date :: fromParticipant :: toParticipant :: _ ->
      Ok
        { VersionHeader = version
          CreationDate = Text.parseDate date
          FromParticipant = fromParticipant
          ToParticipant = toParticipant
          FileName = fileName
          Assumed = false }
    | _ -> Error "Header (100) row has fewer than 5 fields"

  /// NMI data details record (200).
  let parse200Row (row: string list) : Result<NmiDetails, string> =
    match Text.tryItem 8 row with
    | None -> Error "NMI data details (200) row has fewer than 9 fields"
    | Some intervalText ->
      match Text.parseInt intervalText with
      | None -> Error (sprintf "Invalid interval length '%s'" intervalText)
      | Some intervalLength when intervalLength <= 0 -> Error (sprintf "Invalid interval length %d" intervalLength)
      | Some intervalLength ->
        Ok
          { Nmi = row.[1]
            NmiConfiguration = row.[2]
            RegisterId = row.[3]
            NmiSuffix = row.[4]
            MdmDataStreamIdentifier = row.[5]
            MeterSerialNumber = row.[6]
            Uom = row.[7]
            IntervalLength = intervalLength
            NextScheduledReadDate = Text.tryItem 9 row |> Option.bind Text.parseDate }

  /// Basic meter data record (250).
  let parse250Row (row: string list) : Result<BasicMeterData, string> =
    if List.length row < 23 then
      Error "Basic meter data (250) row has fewer than 23 fields"
    else
      match Text.parseFloat row.[8], Text.parseFloat row.[13], Text.parseFloat row.[18] with
      | Some previousRegisterRead, Some currentRegisterRead, Some quantity ->
        Ok
          { Nmi = row.[1]
            NmiConfiguration = row.[2]
            RegisterId = row.[3]
            NmiSuffix = row.[4]
            MdmDataStreamIdentifier = row.[5]
            MeterSerialNumber = row.[6]
            DirectionIndicator = row.[7]
            PreviousRegisterRead = previousRegisterRead
            PreviousRegisterReadDateTime = Text.parseDate row.[9]
            PreviousQualityMethod = row.[10]
            PreviousReasonCode = row.[11]
            PreviousReasonDescription = row.[12]
            CurrentRegisterRead = currentRegisterRead
            CurrentRegisterReadDateTime = Text.parseDate row.[14]
            CurrentQualityMethod = row.[15]
            CurrentReasonCode = row.[16]
            CurrentReasonDescription = row.[17]
            Quantity = quantity
            Uom = row.[19]
            NextScheduledReadDate = Text.parseDate row.[20]
            UpdateDateTime = Text.parseDate row.[21]
            MsatsLoadDateTime = Text.parseDate row.[22] }
      | _ -> Error "Basic meter data (250) row has an invalid numeric field"

  /// Turn the interval values of a 300 row into readings.
  let private parseIntervalValues
    (values: string list)
    (intervalDate: DateTime)
    (intervalLength: int)
    (uom: string)
    (meterSerialNumber: string)
    (qualityMethod: string)
    (eventCode: string)
    (eventDesc: string)
    : Reading list =
    let delta = TimeSpan.FromMinutes(float intervalLength)

    values
    |> List.mapi (fun index raw ->
      let tStart = intervalDate.AddTicks(delta.Ticks * int64 index)

      { TStart = tStart
        TEnd = tStart + delta
        ReadValue = Text.parseFloat raw
        Uom = uom
        MeterSerialNumber = meterSerialNumber
        QualityMethod = qualityMethod
        EventCode = eventCode
        EventDesc = eventDesc
        ValStart = None
        ValEnd = None })

  /// Interval data record (300).
  let parse300Row
    (row: string list)
    (intervalLength: int)
    (uom: string)
    (meterSerialNumber: string)
    : Result<IntervalRecord, string> =
    let expected = MinutesPerDay / intervalLength

    if List.length row < expected + 6 then
      Error(
        sprintf
          "Unexpected number of values in 300 row: %d readings for %dmin intervals"
          (List.length row - 6)
          intervalLength
      )
    else
      let lastInterval = 2 + expected
      let qualityMethod = row.[lastInterval]
      let reasonCode = Text.tryItem (lastInterval + 1) row |> Option.defaultValue ""
      let reasonDescription = Text.tryItem (lastInterval + 2) row |> Option.defaultValue ""
      let updateDateTime = Text.tryItem (lastInterval + 3) row |> Option.bind Text.parseDate
      let msatsLoadDateTime = Text.tryItem (lastInterval + 4) row |> Option.bind Text.parseDate

      match Text.parseDate row.[1] with
      | None -> Error (sprintf "Invalid interval date '%s'" row.[1])
      | Some intervalDate ->
        let values =
          row |> List.skip 2 |> List.take expected

        Ok
          { IntervalDate = intervalDate
            IntervalValues =
              parseIntervalValues
                values
                intervalDate
                intervalLength
                uom
                meterSerialNumber
                qualityMethod
                reasonCode
                reasonDescription
            QualityMethod = qualityMethod
            MeterSerialNumber = meterSerialNumber
            ReasonCode = reasonCode
            ReasonDescription = reasonDescription
            UpdateDateTime = updateDateTime
            MsatsLoadDateTime = msatsLoadDateTime }

  /// Interval event record (400). Intervals are numbered from 1.
  let parse400Row (row: string list) (intervalLength: int) : Result<EventRecord, string> =
    if List.length row < 6 then
      Error "Interval event (400) row has fewer than 6 fields"
    else
      match Text.parseInt row.[1], Text.parseInt row.[2] with
      | Some startInterval, Some endInterval ->
        let expected = MinutesPerDay / intervalLength

        if endInterval < startInterval then
          Error(sprintf "End interval %d is earlier than start interval %d in 400 row." endInterval startInterval)
        elif startInterval <= 0 || startInterval > expected then
          Error(sprintf "Invalid start interval %d in 400 row. Expecting %d intervals." startInterval expected)
        elif endInterval <= 0 || endInterval > expected then
          Error(sprintf "Invalid end interval %d in 400 row. Expecting %d intervals." endInterval expected)
        else
          Ok
            { StartInterval = startInterval
              EndInterval = endInterval
              QualityMethod = row.[3]
              ReasonCode = row.[4]
              ReasonDescription = row.[5] }
      | _ -> Error "Invalid start or end interval in 400 row"

  /// Business to business details record (500).
  let parse500Row (row: string list) : Result<B2BDetails12, string> =
    if List.length row < 5 then
      Error "B2B details (500) row has fewer than 5 fields"
    else
      Ok
        { TransCode = row.[1]
          RetServiceOrder = row.[2]
          ReadDateTime = Text.parseDate row.[3]
          IndexRead = row.[4] }

  /// Business to business details record (550).
  let parse550Row (row: string list) : Result<B2BDetails13, string> =
    if List.length row < 5 then
      Error "B2B details (550) row has fewer than 5 fields"
    else
      Ok
        { PreviousTransCode = row.[1]
          PreviousRetServiceOrder = row.[2]
          CurrentTransCode = row.[3]
          CurrentRetServiceOrder = row.[4] }

  /// Convert a NEM13 register read into an interval reading.
  let calculateManualReading (basic: BasicMeterData) : Result<Reading, string> =
    match basic.PreviousRegisterReadDateTime, basic.CurrentRegisterReadDateTime with
    | Some tStart, Some tEnd ->
      Ok
        { TStart = tStart
          TEnd = tEnd
          ReadValue = Some basic.Quantity
          Uom = basic.Uom
          MeterSerialNumber = basic.MeterSerialNumber
          QualityMethod = basic.CurrentQualityMethod
          EventCode = ""
          EventDesc = ""
          ValStart = Some basic.PreviousRegisterRead
          ValEnd = Some basic.CurrentRegisterRead }
    | _ -> Error "Basic meter data (250) row is missing a register read date"

  /// The channel a 200 or 250 row applies to.
  type private ChannelContext =
    { Nmi: string
      Suffix: string
      Uom: string
      IntervalLength: int
      MeterSerialNumber: string }

  /// A block of readings that later 400 rows may still adjust.
  type private Pending =
    | PendingInterval of Reading list
    | PendingManual of Reading

  type private ParserState =
    { Readings: Map<string, Map<string, Pending list>>
      Transactions: Map<string, Map<string, Transaction list>>
      Current: ChannelContext option
      Warnings: string list
      EndRecordLines: int list }

  let private initialState =
    { Readings = Map.empty
      Transactions = Map.empty
      Current = None
      Warnings = []
      EndRecordLines = [] }

  let private ensureReadingsChannel (nmi: string) (suffix: string) (state: ParserState) =
    let channels =
      state.Readings
      |> Map.tryFind nmi
      |> Option.defaultValue Map.empty
      |> Map.change suffix (function
        | Some existing -> Some existing
        | None -> Some [])

    { state with
        Readings = state.Readings |> Map.add nmi channels }

  let private ensureTransactionsChannel (nmi: string) (suffix: string) (state: ParserState) =
    let channels =
      state.Transactions
      |> Map.tryFind nmi
      |> Option.defaultValue Map.empty
      |> Map.change suffix (function
        | Some existing -> Some existing
        | None -> Some [])

    { state with
        Transactions = state.Transactions |> Map.add nmi channels }

  let private addPending (nmi: string) (suffix: string) (pending: Pending) (state: ParserState) =
    let channels =
      state.Readings
      |> Map.tryFind nmi
      |> Option.defaultValue Map.empty
      |> Map.change suffix (function
        | Some existing -> Some(pending :: existing)
        | None -> Some [ pending ])

    { state with
        Readings = state.Readings |> Map.add nmi channels }

  let private addTransaction (nmi: string) (suffix: string) (transaction: Transaction) (state: ParserState) =
    let channels =
      state.Transactions
      |> Map.tryFind nmi
      |> Option.defaultValue Map.empty
      |> Map.change suffix (function
        | Some existing -> Some(existing @ [ transaction ])
        | None -> Some [ transaction ])

    { state with
        Transactions = state.Transactions |> Map.add nmi channels }

  let private patchLastInterval (context: ChannelContext) (event: EventRecord) (state: ParserState) =
    let update (pending: Pending) =
      match pending with
      | PendingManual reading -> Ok(PendingManual reading)
      | PendingInterval readings ->
        if event.EndInterval > List.length readings then
          Error(sprintf "Event interval %d is outside the last 300 row" event.EndInterval)
        else
          Ok(
            PendingInterval(
              readings
              |> List.mapi (fun index reading ->
                if index >= event.StartInterval - 1 && index <= event.EndInterval - 1 then
                  Reading.withEvent event reading
                else
                  reading)
            )
          )

    match state.Readings |> Map.tryFind context.Nmi |> Option.bind (Map.tryFind context.Suffix) with
    | Some(head :: tail) ->
      match update head with
      | Ok patched ->
        let channels =
          state.Readings
          |> Map.find context.Nmi
          |> Map.add context.Suffix (patched :: tail)

        Ok
          { state with
              Readings = state.Readings |> Map.add context.Nmi channels }
      | Error detail -> Error detail
    | _ -> Error "400 row appears before any 300 row"

  let private finish (state: ParserState) =
    { Readings =
        state.Readings
        |> Map.map (fun _ channels ->
          channels
          |> Map.map (fun _ pendings ->
            pendings
            |> List.rev
            |> List.collect (function
              | PendingInterval readings -> readings
              | PendingManual reading -> [ reading ])))
      Transactions = state.Transactions
      Warnings = state.Warnings }

  let private skippedRecord (indicator: int) (line: int) (state: ParserState) =
    { state with
        Warnings =
          state.Warnings
          @ [ sprintf "Record indicator %d on line %d not supported and was skipped" indicator line ] }

  let private handleNem12Row (line: int) (row: string list) (state: ParserState) : Result<ParserState, string> =
    match Text.tryItem 0 row |> Option.bind Text.parseInt with
    | None -> Error "Record indicator is not a number"
    | Some 900 ->
      let warnings =
        if List.isEmpty state.EndRecordLines then
          state.Warnings
        else
          state.Warnings
          @ [ sprintf
                "Found multiple end of data (900) rows on lines %s"
                (state.EndRecordLines @ [ line ] |> List.map string |> String.concat ", ") ]

      Ok
        { state with
            EndRecordLines = state.EndRecordLines @ [ line ]
            Warnings = warnings }
    | Some 200 ->
      match parse200Row row with
      | Error detail -> Error detail
      | Ok details ->
        let context =
          { Nmi = details.Nmi
            Suffix = details.NmiSuffix
            Uom = details.Uom
            IntervalLength = details.IntervalLength
            MeterSerialNumber = details.MeterSerialNumber }

        let next = state |> ensureReadingsChannel details.Nmi details.NmiSuffix
        let next = next |> ensureTransactionsChannel details.Nmi details.NmiSuffix
        Ok { next with Current = Some context }
    | Some 300 ->
      match state.Current with
      | None -> Error "300 row appears before any 200 row"
      | Some context ->
        let expected = MinutesPerDay / context.IntervalLength

        if List.length row < expected + 2 then
          Ok
            { state with
                Warnings =
                  state.Warnings
                  @ [ sprintf
                        "Skipping 300 record for %s %s %s on row %d. It does not have the expected %d intervals"
                        context.Nmi
                        context.Suffix
                        (Text.tryItem 1 row |> Option.defaultValue "")
                        line
                        expected ] }
        else
          match parse300Row row context.IntervalLength context.Uom context.MeterSerialNumber with
          | Error detail -> Error detail
          | Ok interval -> Ok(state |> addPending context.Nmi context.Suffix (PendingInterval interval.IntervalValues))
    | Some 400 ->
      match state.Current with
      | None -> Error "400 row appears before any 200 row"
      | Some context ->
        match parse400Row row context.IntervalLength with
        | Error detail -> Error detail
        | Ok event -> patchLastInterval context event state
    | Some 500 ->
      match state.Current with
      | None -> Error "500 row appears before any 200 row"
      | Some context ->
        match parse500Row row with
        | Error detail -> Error detail
        | Ok details -> Ok(state |> addTransaction context.Nmi context.Suffix (B2B12 details))
    | Some indicator -> Ok(skippedRecord indicator line state)

  let private handleNem13Row
    (line: int)
    (indicator: int)
    (row: string list)
    (state: ParserState)
    : Result<ParserState, string> =
    match indicator with
    | 550 ->
      match state.Current with
      | None -> Error "550 row appears before any 250 row"
      | Some context ->
        match parse550Row row with
        | Error detail -> Error detail
        | Ok details -> Ok(state |> addTransaction context.Nmi context.Suffix (B2B13 details))
    | 250 ->
      match parse250Row row with
      | Error detail -> Error detail
      | Ok basic ->
        match calculateManualReading basic with
        | Error detail -> Error detail
        | Ok reading ->
          let context =
            { Nmi = basic.Nmi
              Suffix = basic.NmiSuffix
              Uom = basic.Uom
              IntervalLength = 0
              MeterSerialNumber = basic.MeterSerialNumber }

          let next = state |> ensureReadingsChannel basic.Nmi basic.NmiSuffix
          let next = next |> ensureTransactionsChannel basic.Nmi basic.NmiSuffix
          let next = next |> addPending basic.Nmi basic.NmiSuffix (PendingManual reading)
          Ok { next with Current = Some context }
    | other -> Ok(skippedRecord other line state)

  /// Parse the data rows of a NEM12 file.
  let parseNem12Rows (rows: string list list) : Result<NemReadings, NemError> =
    let rec loop (line: int) (state: ParserState) (remaining: string list list) =
      match remaining with
      | [] ->
        let state =
          if List.isEmpty state.EndRecordLines then
            { state with
                Warnings = state.Warnings @ [ "Missing end of data (900) row." ] }
          else
            state

        Ok(finish state)
      | row :: rest ->
        if List.isEmpty row then
          loop (line + 1) state rest
        else
          match handleNem12Row line row state with
          | Ok next -> loop (line + 1) next rest
          | Error detail -> Error(InvalidRow(line, detail))

    loop 1 initialState rows

  /// Parse the data rows of a NEM13 file.
  let parseNem13Rows (rows: string list list) : Result<NemReadings, NemError> =
    let rec loop (line: int) (state: ParserState) (remaining: string list list) =
      match remaining with
      | [] -> Ok(finish state)
      | row :: rest ->
        if List.isEmpty row then
          loop (line + 1) state rest
        else
          match Text.tryItem 0 row |> Option.bind Text.parseInt with
          | None -> Error(InvalidRow(line, "Record indicator is not a number"))
          | Some 900 -> Ok(finish state)
          | Some indicator ->
            match handleNem13Row line indicator row state with
            | Ok next -> loop (line + 1) next rest
            | Error detail -> Error(InvalidRow(line, detail))

    loop 1 initialState rows
