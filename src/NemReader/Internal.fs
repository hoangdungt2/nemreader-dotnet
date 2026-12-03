namespace NemReader

open System
open System.Globalization

/// Small parsing helpers shared by the row parsers.
module internal Text =

  /// Nth item of a row, if it exists.
  let tryItem (index: int) (items: string list) : string option =
    List.tryItem index items

  let parseInt (text: string) : int option =
    match Int32.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture) with
    | true, value -> Some value
    | _ -> None

  /// NEM reading values are blank for missing reads and otherwise numeric.
  let parseFloat (text: string) : float option =
    if String.IsNullOrWhiteSpace text then None
    else
      match Double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture) with
      | true, value -> Some value
      | _ -> None

  let private dateFormats = [| "yyyyMMdd"; "yyyyMMddHHmm"; "yyyyMMddHHmmss" |]

  /// NEM defines Date8, DateTime12 and DateTime14 values.
  let parseDate (text: string) : DateTime option =
    if String.IsNullOrWhiteSpace text then None
    else
      match DateTime.TryParseExact(text.Trim(), dateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None) with
      | true, value -> Some value
      | _ -> None

/// Minimal CSV reading and writing with RFC 4180 style quoting.
module internal Csv =

  /// Split a single CSV line into fields.
  let parseLine (line: string) : string list =
    if line = "" then
      []
    else
      let rec loop (remaining: char list) (field: char list) (fields: string list) (quoted: bool) =
        match remaining with
        | [] -> List.rev (String(List.rev field |> List.toArray) :: fields)
        | '"' :: '"' :: rest when quoted -> loop rest ('"' :: field) fields quoted
        | '"' :: rest -> loop rest field fields (not quoted)
        | ',' :: rest when not quoted -> loop rest [] (String(List.rev field |> List.toArray) :: fields) quoted
        | character :: rest -> loop rest (character :: field) fields quoted

      loop (List.ofSeq line) [] [] false

  /// Quote a field when it contains a delimiter, quote or newline.
  let escape (value: string) =
    if value.Contains "\"" || value.Contains "," || value.Contains "\n" || value.Contains "\r" then
      "\"" + value.Replace("\"", "\"\"") + "\""
    else
      value

  let formatRow (values: string list) =
    values |> List.map escape |> String.concat ","
