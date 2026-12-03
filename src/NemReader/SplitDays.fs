namespace NemReader

open System

/// A period of time produced when splitting or resampling readings.
type DateRange =
  { Start: DateTime
    End: DateTime }

/// The part of a reading value that falls within a single day.
type ReadingSlice =
  { Start: DateTime
    End: DateTime
    Value: float option }

/// Helpers for splitting multi day readings and resampling to a fixed interval.
module SplitDays =

  /// Split a reading that spans several days into one reading per day.
  let splitReadingIntoDays (start: DateTime) (finish: DateTime) (value: float option) : ReadingSlice list =
    let duration = finish - start
    let totalSeconds = duration.TotalSeconds

    let proportion (fromDate: DateTime) (toDate: DateTime) =
      let difference = toDate - fromDate
      difference.TotalSeconds / totalSeconds

    let valueBetween fromDate toDate =
      value |> Option.map (fun reading -> reading * proportion fromDate toDate)

    let startOfDay = start.Date
    let nextDay = startOfDay.AddDays 1.0

    let rec loop (periodStart: DateTime) (accumulated: ReadingSlice list) =
      if periodStart >= finish then
        List.rev accumulated
      else
        let periodEnd = min finish (periodStart.AddDays 1.0)

        let slice =
          { Start = periodStart
            End = periodEnd
            Value = valueBetween periodStart periodEnd }

        loop periodEnd (slice :: accumulated)

    let firstSlice =
      { Start = start
        End = nextDay
        Value = valueBetween start nextDay }

    firstSlice :: loop nextDay []

  /// Split readings so that none of them cover more than 24 hours.
  let splitMultidayReads (readings: Reading list) : Reading list =
    readings
    |> List.collect (fun reading ->
      let duration = reading.TEnd - reading.TStart
      let intervalSeconds = duration.TotalSeconds
      let intervalDays = intervalSeconds / 60.0 / 60.0 / 24.0

      if intervalDays <= 1.0 then
        [ reading ]
      else
        splitReadingIntoDays reading.TStart reading.TEnd reading.ReadValue
        |> List.map (fun slice ->
          { reading with
              TStart = slice.Start
              TEnd = slice.End
              ReadValue = slice.Value
              ValStart = None
              ValEnd = None }))

  /// Equally spaced intervals between two dates, when the new interval divides evenly.
  let newIntervals (start: DateTime) (finish: DateTime) (intervalMinutes: int) : DateRange list option =
    let delta = TimeSpan.FromMinutes(float intervalMinutes)
    let original = finish - start

    if delta.TotalSeconds <= 0.0 then
      None
    elif (original.TotalSeconds / delta.TotalSeconds) % 1.0 <> 0.0 then
      None
    else
      let count = int (original.TotalSeconds / delta.TotalSeconds)

      Some(
        [ 0 .. count - 1 ]
        |> List.map (fun index ->
          let intervalStart = start.AddTicks(delta.Ticks * int64 index)

          { Start = intervalStart
            End = intervalStart.AddTicks delta.Ticks })
      )

  /// Round a time up to the next multiple of the interval within the hour.
  let rec groupEnd (finish: DateTime) (intervalMinutes: int) : DateTime =
    if intervalMinutes <= 0 || finish.Minute % intervalMinutes = 0 then
      finish
    else
      groupEnd (finish.AddMinutes 1.0) intervalMinutes

  let private meanOrNone (values: float list) =
    match values with
    | [] -> None
    | _ -> Some(List.average values)

  let private sumOrNone (values: float list) =
    match values with
    | [] -> None
    | _ -> Some(List.sum values)

  let private aggregateGroup (delta: TimeSpan) (finish: DateTime) (group: Reading list) : Reading =
    let first = List.head group

    let firstOf =
      function
      | value :: _ -> value
      | [] -> ""

    let qualities =
      group |> List.map (fun reading -> reading.QualityMethod) |> List.distinct

    let eventCodes =
      group
      |> List.map (fun reading -> reading.EventCode)
      |> List.filter (fun code -> code <> "")
      |> List.distinct

    let eventDescriptions =
      group
      |> List.map (fun reading -> reading.EventDesc)
      |> List.filter (fun description -> description <> "")
      |> List.distinct

    let qualityMethod, eventCode, eventDescription =
      match qualities with
      | [ quality ] -> quality, firstOf eventCodes, firstOf eventDescriptions
      | _ -> "V", first.EventCode, first.EventDesc

    let values = group |> List.choose (fun reading -> reading.ReadValue)

    let value =
      if first.Uom.EndsWith("h", StringComparison.OrdinalIgnoreCase) then
        sumOrNone values
      elif first.Uom.EndsWith("v", StringComparison.OrdinalIgnoreCase) then
        let nonZero = values |> List.filter (fun reading -> reading <> 0.0)
        meanOrNone (if List.isEmpty nonZero then values else nonZero)
      else
        meanOrNone values

    { TStart = finish - delta
      TEnd = finish
      ReadValue = value
      Uom = first.Uom
      MeterSerialNumber = first.MeterSerialNumber
      QualityMethod = qualityMethod
      EventCode = eventCode
      EventDesc = eventDescription
      ValStart = None
      ValEnd = None }

  /// Resample readings to a fixed interval.
  ///
  /// Longer intervals are split evenly, shorter intervals are aggregated.
  /// Readings whose interval does not divide evenly are skipped.
  let makeSetInterval (newIntervalMinutes: int) (readings: Reading list) : Reading list =
    let delta = TimeSpan.FromMinutes(float newIntervalMinutes)

    let chunks, groups =
      readings
      |> List.fold
        (fun (chunks, groups) reading ->
          let duration = reading.TEnd - reading.TStart

          if duration = delta then
            [ reading ] :: chunks, groups
          elif duration > delta then
            match newIntervals reading.TStart reading.TEnd newIntervalMinutes with
            | None -> chunks, groups
            | Some intervals ->
              let count = List.length intervals

              let value =
                if reading.Uom.EndsWith("h", StringComparison.OrdinalIgnoreCase) then
                  reading.ReadValue |> Option.map (fun readingValue -> readingValue / float count)
                else
                  reading.ReadValue

              let pieces =
                intervals
                |> List.map (fun interval ->
                  { reading with
                      TStart = interval.Start
                      TEnd = interval.End
                      ReadValue = value
                      ValStart = None
                      ValEnd = None })

              pieces :: chunks, groups
          else
            let finish = groupEnd reading.TEnd newIntervalMinutes

            let groups =
              groups
              |> Map.change finish (function
                | Some existing -> Some(existing @ [ reading ])
                | None -> Some [ reading ])

            chunks, groups)
        ([], Map.empty)

    let aggregated =
      groups
      |> Map.toList
      |> List.map (fun (finish, group) -> aggregateGroup delta finish group)

    (chunks |> List.rev |> List.concat) @ aggregated
