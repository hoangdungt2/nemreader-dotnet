namespace NemReader

open System
open System.Globalization
open System.IO

/// A value in a frame column.
[<RequireQualifiedAccess>]
type Cell =
  | Text of string
  | Number of float
  | Timestamp of DateTime
  | Null

module Cell =
  let tryText cell =
    match cell with
    | Cell.Text value -> Some value
    | _ -> None

  let tryNumber cell =
    match cell with
    | Cell.Number value -> Some value
    | _ -> None

  let tryDateTime cell =
    match cell with
    | Cell.Timestamp value -> Some value
    | _ -> None

  let isNull cell =
    match cell with
    | Cell.Null -> true
    | _ -> false

  let asString cell =
    match cell with
    | Cell.Text value -> value
    | Cell.Number value -> value.ToString(CultureInfo.InvariantCulture)
    | Cell.Timestamp value -> value.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)
    | Cell.Null -> ""

/// A small immutable table of named columns and rows.
type Frame =
  { Columns: string list
    Rows: Map<string, Cell> list }

module Frame =
  let empty =
    { Columns = []
      Rows = [] }

  /// Number of rows.
  let count (frame: Frame) =
    List.length frame.Rows

  /// Row at a zero based index.
  let item (index: int) (frame: Frame) =
    List.tryItem index frame.Rows

  /// Last row, if the frame has any.
  let last (frame: Frame) =
    List.tryLast frame.Rows

  let cell (name: string) (row: Map<string, Cell>) =
    Map.tryFind name row

  let cellText name row =
    cell name row |> Option.bind Cell.tryText

  let cellNumber name row =
    cell name row |> Option.bind Cell.tryNumber

  let cellDateTime name row =
    cell name row |> Option.bind Cell.tryDateTime

  /// All cells of a column, including nulls.
  let tryColumn (name: string) (frame: Frame) =
    if List.contains name frame.Columns then
      Some(frame.Rows |> List.map (fun row -> cell name row |> Option.defaultValue Cell.Null))
    else
      None

  let column name frame =
    tryColumn name frame |> Option.defaultValue []

  /// Number of values in a column that are not null.
  let countColumn name frame =
    column name frame |> List.filter (Cell.isNull >> not) |> List.length

  let sumColumn name frame =
    column name frame |> List.choose Cell.tryNumber |> List.sum

  let filter (predicate: Map<string, Cell> -> bool) (frame: Frame) =
    { frame with
        Rows = frame.Rows |> List.filter predicate }

  let dropColumn name (frame: Frame) =
    { frame with
        Columns = frame.Columns |> List.filter ((<>) name)
        Rows = frame.Rows |> List.map (Map.remove name) }

  let renameColumn (oldName: string) (newName: string) (frame: Frame) =
    if not (List.contains oldName frame.Columns) then
      frame
    else
      { Columns = frame.Columns |> List.map (fun name -> if name = oldName then newName else name)
        Rows =
          frame.Rows
          |> List.map (fun row ->
            match Map.tryFind oldName row with
            | Some value -> row |> Map.remove oldName |> Map.add newName value
            | None -> Map.remove oldName row) }

  /// Render the frame as CSV.
  let toCsv (frame: Frame) =
    let rows =
      frame.Rows
      |> List.map (fun row ->
        frame.Columns
        |> List.map (fun name -> cell name row |> Option.defaultValue Cell.Null |> Cell.asString)
        |> Csv.formatRow)

    String.concat "\n" (Csv.formatRow frame.Columns :: rows)

  /// Write the frame to a CSV file.
  let writeCsv (path: string) (frame: Frame) =
    File.WriteAllText(path, toCsv frame + "\n")
