namespace NemReader

open System
open System.IO
open System.IO.Compression
open System.Text

/// Options controlling how strictly a file is read.
type ReadOptions =
  { /// Treat a missing header (100) row as an error instead of assuming NEM12.
    Strict: bool }

module ReadOptions =
  let defaults = { Strict = false }

/// Read NEM12 and NEM13 files from paths, text, bytes or streams.
module NemFile =

  let private stripBom (text: string) =
    if text.Length > 0 && text.[0] = '\uFEFF' then text.Substring 1 else text

  let private splitLines (text: string) =
    text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n')
    |> Array.toList

  let private assemble (header: HeaderRecord) (readings: NemReadings) =
    { Header = header
      Readings = readings.Readings
      Transactions = readings.Transactions
      Warnings = readings.Warnings }

  /// Parse lines that have already been split into rows.
  let readLines (options: ReadOptions) (fileName: string) (lines: string list) : Result<NemData, NemError> =
    let rows: string list list = lines |> List.map Csv.parseLine

    let firstRow, remaining, allRows =
      match rows with
      | first :: rest when List.isEmpty first ->
        match rest with
        | second :: more -> second, more, second :: more
        | [] -> [], [], []
      | first :: rest -> first, rest, first :: rest
      | [] -> [], [], []

    match Text.tryItem 0 firstRow |> Option.bind Text.parseInt with
    | Some 100 ->
      match Parsing.parseHeaderRow fileName firstRow with
      | Error detail -> Error(InvalidRow(1, detail))
      | Ok header ->
        if header.VersionHeader <> "NEM12" && header.VersionHeader <> "NEM13" then
          Error(InvalidVersion header.VersionHeader)
        else
          let parsed =
            if header.VersionHeader = "NEM12" then
              Parsing.parseNem12Rows remaining
            else
              Parsing.parseNem13Rows remaining

          parsed |> Result.map (assemble header)
    | _ ->
      if options.Strict then
        Error(MissingHeader fileName)
      else
        let header =
          { VersionHeader = "NEM12"
            CreationDate = None
            FromParticipant = ""
            ToParticipant = ""
            FileName = fileName
            Assumed = true }

        Parsing.parseNem12Rows allRows
        |> Result.map (fun readings ->
          assemble
            header
            { readings with
                Warnings = "Missing header (100) row, assuming NEM12." :: readings.Warnings })

  /// Parse a file that has already been decoded to text.
  let readText (options: ReadOptions) (fileName: string) (text: string) : Result<NemData, NemError> =
    readLines options fileName (splitLines (stripBom text))

  /// Parse a file from its raw bytes, detecting single entry zip archives.
  let readBytes (options: ReadOptions) (fileName: string) (bytes: byte[]) : Result<NemData, NemError> =
    if bytes.Length >= 2 && bytes.[0] = 0x50uy && bytes.[1] = 0x4Buy then
      try
        use stream = new MemoryStream(bytes)
        use archive = new ZipArchive(stream, ZipArchiveMode.Read)

        match archive.Entries |> Seq.toList with
        | [ entry ] ->
          use entryStream = entry.Open()
          use reader = new StreamReader(entryStream, Encoding.UTF8)
          readText options entry.FullName (reader.ReadToEnd())
        | _ -> Error(InvalidZip "Only zip files with one file are supported")
      with
      | :? InvalidDataException as error -> Error(InvalidZip error.Message)
    else
      readText options fileName (Encoding.UTF8.GetString bytes)

  /// Parse a file from an open stream.
  let readStream (options: ReadOptions) (fileName: string) (stream: Stream) : Result<NemData, NemError> =
    try
      use buffer = new MemoryStream()
      stream.CopyTo buffer
      readBytes options fileName (buffer.ToArray())
    with error -> Error(IoError error.Message)

  /// Read a NEM file from disk.
  let readWith (options: ReadOptions) (fileName: string) : Result<NemData, NemError> =
    try
      readBytes options fileName (File.ReadAllBytes fileName)
    with error -> Error(IoError error.Message)

  /// Read a NEM file from disk, assuming NEM12 when the header row is missing.
  let read (fileName: string) : Result<NemData, NemError> =
    readWith ReadOptions.defaults fileName
