module NemReader.Tests.ZipTests

open System.IO
open System.IO.Compression
open System.Text
open Xunit
open NemReader

let private nem12 (nmi: string) =
  String.concat
    "\n"
    [ "100,NEM12,200506081149,UNITEDDP,NEMMCO"
      $"200,{nmi},E1E2,1,E1,N1,METSER123,kWh,30,"
      "300,20050301," + String.concat "," (List.replicate 48 "1") + ",,,,"
      "900" ]

let private zip (entries: (string * string) list) : byte[] =
  use buffer = new MemoryStream()

  do
    use archive = new ZipArchive(buffer, ZipArchiveMode.Create, true)

    for name, text in entries do
      let entry = archive.CreateEntry name
      use stream = entry.Open()
      let bytes = Encoding.UTF8.GetBytes text
      stream.Write(bytes, 0, bytes.Length)

  buffer.ToArray()

let private readZip (entries: (string * string) list) =
  NemFile.readBytes ReadOptions.defaults "archive.zip" (zip entries)

[<Fact>]
let ``Reads the first CSV when a zip holds several files`` () =
  let entries =
    [ "notes.txt", "Not meter data"
      "first.csv", nem12 "NEM0001"
      "second.csv", nem12 "NEM0002" ]

  match readZip entries with
  | Error error -> failwith $"Expected the zip to be read: {NemError.describe error}"
  | Ok data ->
    Assert.Equal<string list>([ "NEM0001" ], NemData.nmis data)
    Assert.Equal("first.csv", data.Header.FileName)

[<Fact>]
let ``Reads a CSV from a zip that also holds other files`` () =
  let entries = [ "readme.txt", "Not meter data"; "nested/data.csv", nem12 "NEM0003" ]

  match readZip entries with
  | Error error -> failwith $"Expected the zip to be read: {NemError.describe error}"
  | Ok data -> Assert.Equal<string list>([ "NEM0003" ], NemData.nmis data)

[<Fact>]
let ``Reads a zip with a single entry`` () =
  match readZip [ "data.txt", nem12 "NEM0004" ] with
  | Error error -> failwith $"Expected the zip to be read: {NemError.describe error}"
  | Ok data -> Assert.Equal<string list>([ "NEM0004" ], NemData.nmis data)

[<Fact>]
let ``Rejects a zip entry that expands past the limit`` () =
  use buffer = new MemoryStream()

  do
    use archive = new ZipArchive(buffer, ZipArchiveMode.Create, true)
    let entry = archive.CreateEntry "huge.csv"
    use stream = entry.Open()
    let chunk = Array.zeroCreate<byte> (1024 * 1024)

    for _ in 1..201 do
      stream.Write(chunk, 0, chunk.Length)

  match NemFile.readBytes ReadOptions.defaults "huge.zip" (buffer.ToArray()) with
  | Ok _ -> failwith "Expected the zip to be rejected"
  | Error (InvalidZip detail) -> Assert.Contains("200 MB", detail)
  | Error error -> failwith $"Unexpected error: {NemError.describe error}"

[<Fact>]
let ``Rejects a zip without a CSV`` () =
  match readZip [ "a.txt", "Not meter data"; "b.txt", "Still not" ] with
  | Ok _ -> failwith "Expected the zip to be rejected"
  | Error (InvalidZip detail) -> Assert.Contains("CSV", detail)
  | Error error -> failwith $"Unexpected error: {NemError.describe error}"

[<Fact>]
let ``Rejects an empty zip`` () =
  match readZip [] with
  | Ok _ -> failwith "Expected the zip to be rejected"
  | Error (InvalidZip _) -> ()
  | Error error -> failwith $"Unexpected error: {NemError.describe error}"
