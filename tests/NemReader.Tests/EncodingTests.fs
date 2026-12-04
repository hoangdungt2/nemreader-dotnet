module NemReader.Tests.EncodingTests

open System.Text
open Xunit
open NemReader

let private fileWithDescription (description: string) =
  String.concat
    "\n"
    [ "100,NEM12,200309010132,MDA1,Ret1"
      "200,VBCD000022,E1Q1,1,E1,N1,METSER223,kWh,30,"
      "300,20030801," + String.concat "," (List.replicate 48 "1") + ",,,,"
      $"400,1,48,F14,76,{description}"
      "900" ]

let private readBytes (bytes: byte[]) : NemData =
  match NemFile.readBytes ReadOptions.defaults "encoded.csv" bytes with
  | Ok data -> data
  | Error error -> failwith (NemError.describe error)

let private descriptions (data: NemData) =
  data.Readings["VBCD000022"]["E1"] |> List.map (fun reading -> reading.EventDesc)

[<Fact>]
let ``Reads UTF-8 descriptions`` () =
  let data = readBytes (Encoding.UTF8.GetBytes(fileWithDescription "Données"))

  Assert.All(descriptions data, fun description -> Assert.Equal("Données", description))
  Assert.All(data.Readings["VBCD000022"]["E1"], fun reading -> Assert.Equal("F14", reading.QualityMethod))

[<Fact>]
let ``Falls back to Latin-1 for single byte encodings`` () =
  let latin1 = Encoding.GetEncoding(28591)
  let data = readBytes (latin1.GetBytes(fileWithDescription "Données"))

  Assert.All(descriptions data, fun description -> Assert.Equal("Données", description))
  Assert.All(data.Readings["VBCD000022"]["E1"], fun reading -> Assert.Equal("F14", reading.QualityMethod))

[<Fact>]
let ``Does not produce replacement characters`` () =
  let latin1 = Encoding.GetEncoding(28591)
  let data = readBytes (latin1.GetBytes(fileWithDescription "Meter café"))

  Assert.DoesNotContain(data.Warnings, fun warning -> warning.Contains '\uFFFD')
  Assert.DoesNotContain(descriptions data, fun description -> description.Contains '\uFFFD')
  Assert.All(descriptions data, fun description -> Assert.Equal("Meter café", description))
