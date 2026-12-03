namespace NemReader

open System

/// Header record (100 row).
type HeaderRecord =
  { VersionHeader: string
    CreationDate: DateTime option
    FromParticipant: string
    ToParticipant: string
    FileName: string
    Assumed: bool }

/// NMI data details record (200 row).
type NmiDetails =
  { Nmi: string
    NmiConfiguration: string
    RegisterId: string
    NmiSuffix: string
    MdmDataStreamIdentifier: string
    MeterSerialNumber: string
    Uom: string
    IntervalLength: int
    NextScheduledReadDate: DateTime option }

/// A single meter reading.
type Reading =
  { TStart: DateTime
    TEnd: DateTime
    ReadValue: float option
    Uom: string
    MeterSerialNumber: string
    QualityMethod: string
    EventCode: string
    EventDesc: string
    /// Register value at the start of the period (NEM13 only).
    ValStart: float option
    /// Register value at the end of the period (NEM13 only).
    ValEnd: float option }

/// Basic meter data record (250 row), used by NEM13.
type BasicMeterData =
  { Nmi: string
    NmiConfiguration: string
    RegisterId: string
    NmiSuffix: string
    MdmDataStreamIdentifier: string
    MeterSerialNumber: string
    DirectionIndicator: string
    PreviousRegisterRead: float
    PreviousRegisterReadDateTime: DateTime option
    PreviousQualityMethod: string
    PreviousReasonCode: string
    PreviousReasonDescription: string
    CurrentRegisterRead: float
    CurrentRegisterReadDateTime: DateTime option
    CurrentQualityMethod: string
    CurrentReasonCode: string
    CurrentReasonDescription: string
    Quantity: float
    Uom: string
    NextScheduledReadDate: DateTime option
    UpdateDateTime: DateTime option
    MsatsLoadDateTime: DateTime option }

/// Interval data record (300 row).
type IntervalRecord =
  { IntervalDate: DateTime
    IntervalValues: Reading list
    QualityMethod: string
    MeterSerialNumber: string
    ReasonCode: string
    ReasonDescription: string
    UpdateDateTime: DateTime option
    MsatsLoadDateTime: DateTime option }

/// Interval event record (400 row).
type EventRecord =
  { StartInterval: int
    EndInterval: int
    QualityMethod: string
    ReasonCode: string
    ReasonDescription: string }

/// Business to business details record (500 row).
type B2BDetails12 =
  { TransCode: string
    RetServiceOrder: string
    ReadDateTime: DateTime option
    IndexRead: string }

/// Business to business details record (550 row).
type B2BDetails13 =
  { PreviousTransCode: string
    PreviousRetServiceOrder: string
    CurrentTransCode: string
    CurrentRetServiceOrder: string }

/// A transaction recorded against an NMI channel.
type Transaction =
  | B2B12 of B2BDetails12
  | B2B13 of B2BDetails13

/// Readings for the channels of a single NMI.
type ChannelReadings = Map<string, Reading list>

/// Readings for every NMI in a file.
type NmiReadings = Map<string, ChannelReadings>

/// Transactions for the channels of a single NMI.
type ChannelTransactions = Map<string, Transaction list>

/// Transactions for every NMI in a file.
type NmiTransactions = Map<string, ChannelTransactions>

/// Readings and transactions parsed from the data rows of a file.
type NemReadings =
  { Readings: NmiReadings
    Transactions: NmiTransactions
    Warnings: string list }

/// The parsed contents of a NEM12 or NEM13 file.
type NemData =
  { Header: HeaderRecord
    Readings: NmiReadings
    Transactions: NmiTransactions
    /// Non fatal problems found while parsing, such as missing records.
    Warnings: string list }

/// Reasons a file could not be parsed.
type NemError =
  | MissingHeader of fileName: string
  | InvalidVersion of version: string
  | InvalidRow of line: int * detail: string
  | InvalidZip of detail: string
  | IoError of detail: string

module NemError =
  /// A short human readable description of the error.
  let describe error =
    match error with
    | MissingHeader fileName -> sprintf "%s does not start with a header (100) row" fileName
    | InvalidVersion version -> sprintf "Invalid NEM version %s" version
    | InvalidRow (line, detail) -> sprintf "Unable to parse line %d: %s" line detail
    | InvalidZip detail -> detail
    | IoError detail -> detail

module NemReadings =
  let empty =
    { Readings = Map.empty
      Transactions = Map.empty
      Warnings = [] }

module Reading =
  /// Apply a 400 row to a reading.
  let withEvent (event: EventRecord) (reading: Reading) =
    { reading with
        QualityMethod = event.QualityMethod
        EventCode = event.ReasonCode
        EventDesc = event.ReasonDescription }

module NemData =
  /// NMIs that have readings or transactions in the file.
  let nmis (data: NemData) : string list =
    data.Transactions |> Map.toList |> List.map fst

  /// Channels (NMI suffixes) recorded for an NMI.
  let channels (nmi: string) (data: NemData) : string list =
    data.Transactions
    |> Map.tryFind nmi
    |> Option.map (Map.toList >> List.map fst)
    |> Option.defaultValue []

  /// Every NMI in the file with its channels.
  let nmiChannels (data: NemData) : (string * string list) list =
    data |> nmis |> List.map (fun nmi -> nmi, channels nmi data)
