namespace Lattice.App.Aggregation

/// RULING #206 (docs/design/alignment/RULING.md) R1 + R2 as arithmetic: everything a mark-beside-
/// label site needs, computed from ONE metrics read on ONE face at the label's resolved size.
///
/// Coordinates are DIPs relative to the label content box top, y growing downward. The module never sees a
/// font: the caller resolves the face (R1 "Face selection") and reads its SKFontMetrics; this
/// module only decides which face (`selectFace`) and what follows from its metrics (`geometry`).
module LabelBand =

    /// R1 "Face selection ... resolved per label class".
    type LabelClass =
        /// Chrome text from the resolved resource set. The metric face is the face the label's
        /// stack resolves for that resource set's SCRIPT, read off a fixed reference string of the
        /// set — never off the live label.
        | Localized
        /// Script unknown: project names and the figures beside them. The metric face is the
        /// stack's PRIMARY face, whatever the content.
        | UserData

    /// Why a metrics read was refused. Data for the gate's failure message; the shell degrades
    /// to plain TextBlock layout on any of them and the gate reports the site.
    type MetricsError =
        | NonFinite
        | NoAscent
        | NoCapHeight

    /// One SKFontMetrics read as magnitudes, in DIPs at the resolved size. The representation is
    /// private, so every FaceMetrics in existence passed `metrics` and is finite with A, C > 0.
    [<NoComparison>]
    type FaceMetrics =
        private
            { ascent: float
              descent: float
              capHeight: float }

        member m.Ascent = m.ascent
        member m.Descent = m.descent
        member m.CapHeight = m.capHeight

    /// From the raw SKFontMetrics fields, Skia's signs (Ascent ≤ 0, Descent ≥ 0). Magnitudes are
    /// taken here, once: RULING writes |ascent| and |descent|.
    let metrics (skAscent: float) (skDescent: float) (skCapHeight: float) : Result<FaceMetrics, MetricsError> =
        let finite v = not (System.Double.IsNaN v || System.Double.IsInfinity v)

        if not (List.forall finite [ skAscent; skDescent; skCapHeight ]) then Error NonFinite
        elif abs skAscent = 0.0 then Error NoAscent
        elif skCapHeight <= 0.0 then Error NoCapHeight
        else
            Ok
                { ascent = abs skAscent
                  descent = abs skDescent
                  capHeight = skCapHeight }

    /// R1, relative to the label box top.
    type Geometry =
        { /// labelBox.Height = |ascent| + |descent|. Line gap is outside the geometry.
          BoxHeight: float
          /// baseline − labelBox.Top = A(face, size). Top-anchored; nothing above the ascent.
          Baseline: float
          /// bandTop − labelBox.Top = baseline − capHeight.
          BandTop: float }

        /// bandBottom = baseline.
        member g.BandBottom = g.Baseline
        /// centerY(mark) = baseline − capHeight / 2.
        member g.BandCentre = (g.BandTop + g.Baseline) / 2.0

    let geometry (m: FaceMetrics) : Geometry =
        { BoxHeight = m.Ascent + m.Descent
          Baseline = m.Ascent
          BandTop = m.Ascent - m.CapHeight }

    /// How far the label's layout SLOT is inset from its box, (above, below), so that the slot IS
    /// the band. A panel that centres the slot then centres the band, and every mark it centres
    /// beside the label lands on the band with no lever of its own. Applied as a negative margin.
    let slotInsets (g: Geometry) : float * float = g.BandTop, g.BoxHeight - g.BandBottom

    /// Where the text must be drawn so its baseline lands on the geometry's, given the baseline
    /// the shaped layout reports for its first line (content-dependent, F1). The result is the
    /// layout's draw origin relative to the box top: the live baseline is cancelled, not used.
    let drawOrigin (g: Geometry) (layoutBaseline: float) : float = g.Baseline - layoutBaseline

    /// R2: the swatch box IS the band — side capHeight; its edges are BandTop and BandBottom.
    let swatchSide (m: FaceMetrics) : float = m.CapHeight

    /// R2: cornerRadius = 2 (= borderRadiusSmall).
    [<Literal>]
    let SwatchCornerRadius = 2.0

    /// One shaped run of the reference string, in logical order: the face that shaped it and
    /// whether its text carries the script (a letter of any case or a CJK ideograph — not a
    /// digit, space or punctuation, which every script shares).
    type ShapedRun<'face> = { Face: 'face; CarriesScript: bool }

    /// R1 face selection. `primary` is the stack's primary face; `reference` is the resolved
    /// resource set's fixed reference string, shaped in the label's typeface and size.
    /// UserData never looks at the reference; Localized takes the first script-bearing run's face
    /// (the fallback face when the primary lacks the script), and the primary when no run carries
    /// script (a degenerate reference — nothing to follow).
    let selectFace (labelClass: LabelClass) (primary: 'face) (reference: ShapedRun<'face> list) : 'face =
        match labelClass with
        | UserData -> primary
        | Localized ->
            reference
            |> List.tryFind _.CarriesScript
            |> Option.map _.Face
            |> Option.defaultValue primary
