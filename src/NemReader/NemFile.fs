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

  /// NEM files are meant to be ASCII or UTF-8, but some exports use a single
  /// byte encoding, so fall back to Latin-1 rather than produce replacement
  /// characters and a page of warnings.
  let private strictUtf8 = UTF8Encoding(false, true)
  let private latin1 = Encoding.GetEncoding(28591)

  let private decode (bytes: byte[]) : string =
    try
      strictUtf8.GetString bytes
    with :? DecoderFallbackException ->
      latin1.GetString bytes

  let private stripBom (text: string) =
    if text.Length > 0 && text[0] = '\uFEFF' then text.Substring 1 else text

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
        match header.VersionHeader with
        | "NEM12" -> Parsing.parseNem12Rows remaining |> Result.map (assemble header)
        | "NEM13" -> Parsing.parseNem13Rows remaining |> Result.map (assemble header)
        | other -> Error(InvalidVersion other)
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

  let private zipEntries (archive: ZipArchive) : ZipArchiveEntry list =
    archive.Entries
    |> Seq.filter (fun entry -> not (String.IsNullOrEmpty entry.Name))
    |> Seq.toList

  /// Prefer the first CSV entry, as zip files exported from a folder often
  /// carry other files alongside the data.
  let private chooseEntry (entries: ZipArchiveEntry list) : ZipArchiveEntry option =
    let isCsv (entry: ZipArchiveEntry) =
      entry.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)

    match entries |> List.tryFind isCsv with
    | Some entry -> Some entry
    | None ->
      match entries with
      | [ entry ] -> Some entry
      | _ -> None

  /// Expanded size allowed for a single zip entry. Meter files are a few
  /// megabytes; anything near this is a mistake or a zip bomb.
  let private maxExpandedBytes = 200L * 1024L * 1024L

  let private readEntry (entry: ZipArchiveEntry) : byte[] =
    if entry.Length > maxExpandedBytes then
      raise (InvalidDataException $"The file inside the zip expands to more than {maxExpandedBytes / 1024L / 1024L} MB")

    use entryStream = entry.Open()
    use buffer = new MemoryStream()
    let chunk = Array.zeroCreate<byte> 81920
    let mutable total = 0L
    let mutable bytesRead = entryStream.Read(chunk, 0, chunk.Length)

    while bytesRead > 0 do
      total <- total + int64 bytesRead

      if total > maxExpandedBytes then
        raise (InvalidDataException $"The file inside the zip expands to more than {maxExpandedBytes / 1024L / 1024L} MB")

      buffer.Write(chunk, 0, bytesRead)
      bytesRead <- entryStream.Read(chunk, 0, chunk.Length)

    buffer.ToArray()

  /// Parse a file from its raw bytes, detecting zip archives.
  let readBytes (options: ReadOptions) (fileName: string) (bytes: byte[]) : Result<NemData, NemError> =
    if bytes.Length >= 2 && bytes[0] = 0x50uy && bytes[1] = 0x4Buy then
      try
        use stream = new MemoryStream(bytes)
        use archive = new ZipArchive(stream, ZipArchiveMode.Read)

        match chooseEntry (zipEntries archive) with
        | Some entry -> readText options entry.FullName (decode (readEntry entry))
        | None ->
          Error(InvalidZip "The zip file does not contain a CSV file. Unzip it and choose the NEM12 or NEM13 CSV inside.")
      with
      | :? InvalidDataException as error -> Error(InvalidZip error.Message)
    else
      readText options fileName (decode bytes)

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
