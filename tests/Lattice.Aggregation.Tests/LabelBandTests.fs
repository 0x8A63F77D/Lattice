module Lattice.Aggregation.Tests.LabelBandTests

open System
open Xunit
open FsCheck
open FsCheck.FSharp
open FsCheck.Xunit
open Lattice.App.Aggregation.LabelBand

let private valid a d c =
    match metrics a d c with
    | Ok m -> m
    | Error e -> failwithf "Unexpected metrics error: %A" e

type BandArbs =
    static member Metrics() =
        gen {
            let! a = Gen.choose (1, 6400)
            let! d = Gen.choose (0, 3200)
            let! c = Gen.choose (1, 6400)
            return valid (float a / 100.) (float d / 100.) (float c / 100.)
        } |> Arb.fromGen

[<Property(Arbitrary = [| typeof<BandArbs> |], MaxTest = 300)>]
let ``geometry is the top anchored content box and cap band`` (m: FaceMetrics) (b: int) =
    let g = geometry m
    let above, below = slotInsets g
    abs (g.BoxHeight - (m.Ascent + m.Descent)) < 1e-10
    && abs (g.Baseline - m.Ascent) < 1e-10
    && abs (g.BandBottom - g.BandTop - m.CapHeight) < 1e-10
    && abs (g.BandCentre - (m.Ascent - m.CapHeight / 2.)) < 1e-10
    && above = g.BandTop
    && abs (g.BoxHeight - below - g.BandBottom) < 1e-10
    && abs (drawOrigin g (float b / 100.) + float b / 100. - g.Baseline) < 1e-8
    && swatchSide m = m.CapHeight

[<Fact>]
let ``metrics rejects nonfinite values in every position`` () =
    for bad in [ Double.NaN; Double.PositiveInfinity; Double.NegativeInfinity ] do
        Assert.Equal(Error NonFinite, metrics bad 2. 8.)
        Assert.Equal(Error NonFinite, metrics -10. bad 8.)
        Assert.Equal(Error NonFinite, metrics -10. 2. bad)

[<Fact>]
let ``metrics validates ascent and cap height and takes signed magnitudes`` () =
    Assert.Equal(Error NoAscent, metrics 0. 2. 8.)
    Assert.Equal(Error NoCapHeight, metrics -10. 2. 0.)
    Assert.Equal(Error NoCapHeight, metrics -10. 2. -8.)
    Assert.Equal(valid 10. 2. 8., valid -10. -2. 8.)
    Assert.Equal(0., (valid -10. 0. 8.).Descent)
    Assert.Equal(2., SwatchCornerRadius)

[<Property>]
let ``user data never follows any reference`` (runs: (int * bool) list) =
    let reference = runs |> List.map (fun (face, carries) -> { Face = face; CarriesScript = carries })
    selectFace UserData -1 reference = -1

[<Fact>]
let ``face selection table follows first script bearing run only for localized labels`` () =
    let references =
        [ [], "primary"
          [ { Face = "digit"; CarriesScript = false } ], "primary"
          [ { Face = "digit"; CarriesScript = false }
            { Face = "script"; CarriesScript = true }
            { Face = "last"; CarriesScript = true } ], "script" ]
    for labelClass in [ Localized; UserData ] do
        for runs, localizedFace in references do
            let expected =
                match labelClass with
                | Localized -> localizedFace
                | UserData -> "primary"
            Assert.Equal(expected, selectFace labelClass "primary" runs)
