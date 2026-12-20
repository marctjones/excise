#!/usr/bin/env python3
"""Build the PDF 2.0 conformance table (#1709): what ISO 32000-2 asks, and what
running excise was observed to do with it.

    python3 scripts/build-pdf20-conformance.py [--wiki DIR] [--results DIR]

Writes test-pdfs/manifests/pdf20-conformance.tsv. DERIVED: regenerate, never edit.

THE ROWS come from the spec's published data, never from excise:
  * one row per Arlington (object, key) pair -- the 3,973 rows of
    arlington-inventory.json (Arlington PDF Model, tsv/2.0);
  * one row per Annex A content-stream operator -- 73, each once;
  * one row per ISO table that neither of those covers (lexical syntax, xref
    streams, structure types, ICC, ...), routed by iso32000-2-table-checklist.json.
    A gap is a row, not silence.
Each row cites the ISO table(s) and the clause it sits in. The clause is the
nearest sub-clause heading above the table's caption in the ISO text held in
the excise.wiki clone (--wiki), so it is derived too.

THE STATUS is machine output, never a claim:
  read    object keys: the Arlington observation recorder
          (ArlingtonKeyObservationTests, arlington-observation*.json). 'exposed'
          means excise's own object API returned the key with a type-compatible
          value in a real document. That is excise reporting on itself at parse
          level: it says the bytes were read, not that the feature is handled.
          operators: OperatorParseRecognitionTests, run now. 'recognised' means qpdf
          confirmed the operator is in the fixture and excise classified it.
          BI, ID and EI never reach excise as operators (the parser returns the
          whole image as one BI), so their rows say excise found the image they
          delimit: the dictionary, exactly the data between ID and EI, and the
          operator after EI.
  render  operators and their variants: the mutool/pdftocairo pixel
          differentials, run now. A variant row (Tr:4, sh:6, cs:Lab, ...) is
          one value of an operand or one kind of resource the spec enumerates
          (VARIANTS); its status is OperatorVariantConformanceTests' outcome for
          that id. An operator with variants takes its status from them:
          'matches-reference' only when every in-scope variant matches,
          'partial' when some do and none differ. An operator that enumerates
          nothing (Tc, BT, h, ...) is credited by its probe in the same class
          (OPERATOR_PROBES); one with no visual effect to probe says why
          (NO_RENDER_PROBE).
  write   nothing observes it yet (the writer-delta check #1732 is parked), so
          every row is 'unknown'.
No evidence means 'unknown'. Nothing here ever reads 'supported'.

THE SCOPE column is a decision, not an observation: test-pdfs/manifests/
pdf20-scope.tsv lists what excise opts out of, each with its reason and issue.
A row it does not name is 'in'. An out-of-scope row stays in the table, so the
opt-out is visible, and the header counts it apart.
"""

from __future__ import annotations

import argparse
import collections
import glob
import json
import os
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
MANIFESTS = ROOT / "test-pdfs" / "manifests"
OUTPUT = MANIFESTS / "pdf20-conformance.tsv"
TEST_HOST = ROOT / "Excise.Rendering.Tests" / "bin" / "Debug" / "net10.0" / "Excise.Rendering.Tests"
TEST_NS = "Excise.Rendering.Tests.Differential.Conformance."

# HAND-AUTHORED: each Annex A operator -> the ISO 32000-2 table that introduces it
# (Annex A's own index; the generator checks every table is one the checklist
# routes to annex-a-operators, and that the 73 are exactly Annex A's set).
OPERATOR_TABLES = {
    "33": ["BX", "EX"],
    "56": ["q", "Q", "cm", "w", "J", "j", "M", "d", "ri", "i", "gs"],
    "58": ["m", "l", "c", "v", "y", "h", "re"],
    "59": ["S", "s", "f", "F", "f*", "B", "B*", "b", "b*", "n"],
    "60": ["W", "W*"],
    "73": ["CS", "cs", "SC", "SCN", "sc", "scn", "G", "g", "RG", "rg", "K", "k"],
    "76": ["sh"],
    "86": ["Do"],
    "90": ["BI", "ID", "EI"],
    "103": ["Tc", "Tw", "Tz", "TL", "Tf", "Tr", "Ts"],
    "105": ["BT", "ET"],
    "106": ["Td", "TD", "Tm", "T*"],
    "107": ["Tj", "TJ", "'", '"'],
    "111": ["d0", "d1"],
    "352": ["MP", "DP", "BMC", "BDC", "EMC"],
}
ANNEX_A_OPERATOR_COUNT = 73
# Tables the checklist routes to annex-a-operators that are not operator
# tables: folded into an operator row, descriptive, or a real obligation of
# their own (which then gets a table row).
ANNEX_A_FOLDED = {"104": "Tr", "50": None, "A.1": None}   # 50 and A.1 are indexes

# HAND-AUTHORED: render differential -> the operators whose spec effect its
# fixture isolates. Operators a fixture merely needs (BT/Tf/ET around text) are
# not credited. Every test named here must exist and must have run; otherwise
# the build fails rather than read as 'unknown' by accident. Never list
# AuthoritativeOperatorInventory_SurvivesRoundTrip_ConfirmedByQpdf: excise
# byte-copies unedited streams, so it passes for invented operators too.
# A probe whose assertion is "output unchanged" cannot fail when excise ignores
# the operator, so it credits nothing. Checked 2026-12-18 by routing ri, i, n, h,
# BDC and EMC to the ignored default: RenderingIntent_ri_AndFlatness_i, NoOpPathPaint_n,
# MarkedContent_BDC_EMC_DoNotAlterRendering and the h in the LVYH fixture all still
# passed, so they credit nothing here; BDC keeps the OCG-off one, which failed.
# n, h and EMC are credited by OPERATOR_PROBES instead, whose probes each failed
# with the operator ignored (2026-12-19).
RENDER_PROBES = {
    "OperatorVerificationParityTests": {
        "NonzeroFill_F_DonutIsSolid_MatchesIndependentRenderers": ["f"],
        "EvenOddFill_FStar_DonutHasHole_MatchesIndependentRenderers": ["f*"],
        "Clip_W_NonzeroWindingConfinesSubsequentFill_MatchesIndependentRenderers": ["W"],
        "Clip_WStar_EvenOddConfinesSubsequentFill_MatchesIndependentRenderers": ["W*"],
        "DashPattern_D_ReducesStrokeInkVsSolid_MatchesMutool": ["d"],
        "LineCap_J_RoundExtendsPastButt_MatchesMutool": ["J"],
        "FillColorOperators_G_RG_Cs_Sc_Scn_MatchIndependentRendererPixelColor": ["g", "rg", "cs", "sc", "scn"],
        "StrokeColorOperators_G_RG_Cs_Sc_Scn_MatchIndependentRendererPixelColor": ["G", "RG", "CS", "SC", "SCN"],
        "TextRenderMode_Tr3Invisible_PaintsNoInk_MatchesMutool": ["Tr"],
        "HorizontalScaling_Tz_HalvesWidth_MatchesMutool": ["Tz"],
        "Leading_TL_And_NextLine_TStar_ShiftsByLeadingAmount_MatchesMutool": ["TL", "T*"],
        "AxialShading_Sh_GradientDirection_MatchesIndependentRenderers": ["sh"],
        "LineWidth_w_ThickensTheStrokedBand_MatchesMutool": ["w"],
        "MiterLimit_M_ClampsASharpJoinToABevel_MatchesMutool": ["M"],
        "RenderingIntent_ri_AndFlatness_i_AreOutputNeutral_MatchesMutool": [],
        "ExtGState_gs_AppliesFillAlphaAndLineWidth_MatchesMutool": ["gs"],
        "CubicBezier_c_ApexFollowsTheCurveNotTheControlPoints_MatchesMutool": ["c"],
        "Rectangle_re_PlacesTheBoxAtTheRequestedCorner_MatchesMutool": ["re"],
        "CloseAndStroke_s_DrawsTheClosingSegmentUnlike_S_MatchesMutool": ["s", "S"],
        "UppercaseFill_F_IsASynonymForLowercase_f_MatchesMutool": ["F"],
        "FillThenStroke_B_And_BStar_DifferOnlyInTheFillRule_MatchesMutool": ["B", "B*"],
        "CloseFillStroke_b_StrokesTheClosingSegmentUnlike_B_MatchesMutool": ["b"],
        "CloseFillStroke_bStar_UsesTheEvenOddRuleUnlike_b_MatchesMutool": ["b*"],
        "NoOpPathPaint_n_LeavesThePageBlank_MatchesMutool": [],
        "CmykColor_k_And_K_ProduceTheRightHue_MatchesMutoolOrdering": ["k", "K"],
        "TextRise_Ts_LiftsTheBaseline_MatchesMutool": ["Ts"],
        "TextPosition_Td_OffsetsFromTheLineStart_MatchesMutool": ["Td"],
        "TextPosition_TD_AlsoSetsTheLeading_MatchesMutool": ["TD"],
        "TextMatrix_Tm_ScalesTheGlyphInPlace_MatchesMutool": ["Tm"],
        "ShowText_Tj_PaintsTheRunAtTheTextOrigin_MatchesMutool": ["Tj"],
        "ShowTextArray_TJ_AppliesTheArrayAdjustment_MatchesMutool": ["TJ"],
        "NextLineShowText_Apostrophe_StepsDownByTheLeading_MatchesMutool": ["'"],
        "NextLineShowText_Quote_SetsSpacingAndStepsDown_MatchesMutool": ['"'],
        "MarkedContent_BDC_EMC_DoNotAlterRendering_MatchesMutool": [],
        "MarkedContent_BDC_WithAnOffOptionalContentGroup_HidesTheContent_MatchesMutool": ["BDC"],
    },
    "RendererRequirementVerificationOperatorTests": {
        "SaveRestore_RestoresFillColorAfterQ_AgreesWithIndependentRenderer": ["q", "Q"],
        "Translation_cm_MovesRect_MatchesIndependentRenderer": ["cm"],
        "RoundLineCap_ExtendsInkPastEndpoints_AgreesWithIndependentRenderer": ["J"],
        "RoundLineJoin_StaysBoundedUnlikeAMiterSpike_AgreesWithIndependentRenderer": ["j"],
        "MiterLimit_ForcesBevelWhenRatioExceedsLimit_AgreesWithIndependentRenderer": ["M"],
        "DashPattern_LeavesGapsInStroke_AgreesWithIndependentRenderer": ["d"],
        "PathConstructionPrimitives_ClosedPathViaLVYH_MatchesIndependentRenderer": ["m", "l", "v", "y"],
        "StrokeOnly_S_LeavesInteriorUnpainted_MatchesIndependentRenderer": ["S"],
        "FillOnly_f_PaintsSolidInterior_MatchesIndependentRenderer": ["f"],
        "FillEvenOdd_StarFixture_LeavesCenterUnpaintedUnlikeNonzero_AgreesWithIndependentRenderer": ["f*"],
        "ClipNonzero_W_ConfinesPaintToNonzeroStarRegion_AgreesWithIndependentRenderer": ["W"],
        "ClipEvenOdd_WStar_ExcludesCenterHoleUnlikeNonzeroClip_AgreesWithIndependentRenderer": ["W*"],
        "GrayscaleFillAndStroke_PixelValuesMatchIndependentRenderer": ["g", "G"],
        "RgbFillAndStroke_PixelValuesMatchIndependentRenderer": ["rg", "RG"],
    },
}
PARSE_CLASS = "OperatorParseRecognitionTests"
PARSE_THEORY = "EachAnnexAOperator_IsSeenByQpdf_AndRecognisedByExcisesParser"
# BI, ID, EI: the parser returns one BI per image, so their rows rest on the
# image each token delimits. The control fact must pass, or the theory grades nothing.
PARSE_INLINE_THEORY = "InlineImageOperator_IsSeenByQpdf_AndDelimitsTheImageInExcisesParser"
PARSE_INLINE_CONTROL = "AnInlineImageWithoutADelimitedEI_FailsTheInlineImageAssertion"

SCOPE_FILE = MANIFESTS / "pdf20-scope.tsv"

# ---- operator variants -------------------------------------------------------
# What the spec enumerates for an operator, each value with the ISO table that
# defines it. The fixture for an id lives in OperatorVariantCases.cs under the
# same id; an entry with a reason has no fixture, and the reason is the row's
# evidence. Hand-authored like OPERATOR_TABLES; the build fails when this and
# the test disagree in either direction.
VARIANT_CLASS = "OperatorVariantConformanceTests"
VARIANT_THEORY = "Variant_RendersAsTheReferenceRenderersDo"
COMPARATOR_CLASS = "CellGridTests"
NON_DISCRIMINATING = "NON-DISCRIMINATING FIXTURE:"
COLOUR_FAMILIES = ["DeviceGray", "DeviceRGB", "DeviceCMYK", "CalGray", "CalRGB", "Lab", "ICCBased",
                   "Indexed", "Pattern", "Separation", "DeviceN"]
VARIANTS: dict[str, tuple[list[str], str | None]] = {
    **{f"Tr:{m}": (["104"], None) for m in range(8)},
    **{f"J:{v}": (["53"], None) for v in range(3)},
    **{f"j:{v}": (["54"], None) for v in range(3)},
    **{f"{op}:{fam}": (["61"], None) for op in ("cs", "CS") for fam in COLOUR_FAMILIES},
    **{f"{op}:{kind}": ([table], None) for op in ("scn", "SCN")
       for kind, table in (("tiling-coloured", "74"), ("tiling-uncoloured", "74"), ("shading", "75"))},
    **{f"sh:{t}": ([str(77 + t)], None) for t in range(1, 7)},
    "sh:7": (["83", "85"], None),
    "Do:Image": (["87"], None),
    "Do:Form": (["93"], None),
    **{f"Tf:{t}": (["108"], None) for t in ("Type1", "TrueType", "Type3", "Type0-CIDFontType0", "Type0-CIDFontType2")},
    "Tf:MMType1": (["108"], None),
}
# HAND-AUTHORED: operators that enumerate no values, each probed by a case of
# its own in OperatorVariantCases.Probes (same three checks as a variant). The
# probe id -> the operators its fixture isolates. Each was shown able to fail on
# 2026-12-19 by routing the operator to the ignored default in ContentOperatorRoute.
PROBE_THEORY = "Operator_RendersAsTheReferenceRenderersDo"
OPERATOR_PROBES = {
    "Tc": ["Tc"], "Tw": ["Tw"], "BT": ["BT"], "ET": ["ET"],
    "h": ["h"], "n": ["n"], "d1": ["d1"], "BMC": ["BMC"], "EMC": ["EMC"],
    "BI": ["BI"],
}
# Operators left without a render probe, and why. Each would be an "output
# unchanged" probe: it passes with the operator ignored, so it credits nothing.
NO_RENDER_PROBE = {
    "MP": "no render probe: a marked-content point has no visual effect (\u00a714.6), so a renderer ignoring it is correct",
    "DP": "no render probe: a marked-content point has no visual effect (\u00a714.6), so a renderer ignoring it is correct",
    "BX": "no render probe: BX/EX only silence errors for unknown operators (\u00a77.8.2); outside BX, mutool and "
          "pdftocairo both still paint after one (2026-12-19), and excise routes BX/EX to the ignored default",
    "EX": "no render probe: BX/EX only silence errors for unknown operators (\u00a77.8.2); outside BX, mutool and "
          "pdftocairo both still paint after one (2026-12-19), and excise routes BX/EX to the ignored default",
    "d0": "no render probe: d0 declares a coloured glyph (\u00a79.6.4), which is what a renderer ignoring it draws; "
          "excise reads its wx only where /Widths misses the code, outside the route a mutation can isolate",
    "ri": "no render probe: a Lab fill, and an ICCBased fill whose profile's white point is far from D50, render "
          "identically under /AbsoluteColorimetric, /Perceptual and no ri in mutool and pdftocairo (2026-12-19)",
    "ID": "no render probe of its own: ID and EI delimit BI's data and reach no renderer as operators, "
          "so no mutation can isolate them; BI's probe renders the data they delimit",
    "EI": "no render probe of its own: ID and EI delimit BI's data and reach no renderer as operators, "
          "so no mutation can isolate them; BI's probe renders the data they delimit",
    "i": "no render probe: flatness is a tolerance; renderers may ignore it (\u00a710.7.2), so no fixture discriminates",
}

# The initial value of the state the operator sets: an excise that ignored the
# operator would pass. Credited only when a non-initial sibling matches too.
INITIAL_VALUE_VARIANTS = {"Tr:0": "9.3.6", "cs:DeviceGray": "8.6.8", "CS:DeviceGray": "8.6.8"}

# HAND-AUTHORED: variants whose fixture passes but whose planted failure stayed
# green, so a pass proves nothing about the variant (#2339). The test still runs
# and a failure still reads differs-from-reference; a pass reads unknown.
UNCREDITED_VARIANTS = {
    "Tf:MMType1": "passed, but cannot fail: excise has no MMType1 path of its own (removing MMType1 from the "
                  "simple-font gates in PdfFontResolver and SimpleFontEncoding left it green, 2026-12-19); the "
                  "embedded instance is an ordinary Type 1 program (\u00a79.6.2.3), drawn as Tf:Type1 is (#2339)",
}

NON_KEY_ROUTES = {"hand-authored-syntax", "arlington-gap", "arlington-builtin", "unrouted"}


def fail(message: str) -> None:
    sys.exit(f"build-pdf20-conformance: {message}")


def load(name: str) -> dict:
    return json.loads((MANIFESTS / name).read_text(encoding="utf-8"))


def table_clauses(wiki: Path) -> tuple[dict[str, str], str]:
    """Table id -> the sub-clause it is captioned in, read from the wiki's ISO text."""
    pages = sorted(wiki.glob("PDF20-Spec-*.md"))
    if not pages:
        fail(f"no PDF20-Spec-*.md pages under {wiki}: clone the excise wiki (see docs/CONFORMANCE.md)")
    heading = re.compile(r"^((?:\d+|[A-Z])(?:\.\d+)+)(?:\s+[A-Z].*)?$")
    title = re.compile(r"^# (?:Chapter )?(\d+(?:\.\d+)*|Annex [A-Z])\b")
    caption = re.compile(r"^Table ([A-Z]\.\d+|\d+) [—–-]")
    found: dict[str, str] = {}
    for page in pages:
        current = chapter = None
        for line in page.read_text(encoding="utf-8").splitlines():
            line = line.rstrip()
            if current is None and (m := title.match(line)):
                current = m.group(1)
                chapter = current.removeprefix("Annex ").split(".")[0]
                continue
            # A heading is only one of this page's chapter: "2.0" in a table
            # body (an ICC version) is not clause 2.0.
            if (m := heading.match(line)) and m.group(1).split(".")[0] in (chapter, None):
                current = m.group(1)
                continue
            if (m := caption.match(line)) and current:
                found.setdefault(m.group(1), current)
    rev = subprocess.run(["git", "-C", str(wiki), "rev-parse", "--short", "HEAD"],
                         capture_output=True, text=True).stdout.strip() or "unknown"
    return found, rev


def run_tests(results: Path, classes: list[str], report: str, reuse: bool) -> Path:
    """Run the classes now, so the outcomes belong to the tree the header names.
    --reuse-results keeps an earlier report, and the header then says so."""
    out = results / report
    if reuse:
        if not out.exists():
            fail(f"--reuse-results: no {out}")
        return out
    out.unlink(missing_ok=True)
    if not TEST_HOST.exists():
        fail(f"{TEST_HOST} not built: dotnet build Excise.Rendering.Tests, or pass --results with CTRF reports")
    cmd = [str(TEST_HOST), "--report-ctrf", "--report-ctrf-filename", report,
           "--results-directory", str(results)]
    for c in classes:
        cmd += ["--filter-class", f"*{c}"]
    print("running:", " ".join(cmd[1:]), file=sys.stderr)
    subprocess.run(cmd, cwd=TEST_HOST.parent, check=False)
    if not out.exists():
        fail(f"the test run wrote no {out}")
    return out


def outcomes(ctrf: Path) -> dict[str, str]:
    """Fully qualified test name (with theory arguments) -> passed/failed/skipped."""
    return {name: t["status"] for name, t in tests_of(ctrf).items()}


def tests_of(ctrf: Path) -> dict[str, dict]:
    """Fully qualified test name -> the CTRF record (status, message, extra.reason)."""
    return {t["name"]: t for t in json.loads(ctrf.read_text(encoding="utf-8"))["results"]["tests"]}


def theory_argument(name: str, prefix: str) -> str:
    """The argument is a C# literal inside an escaped display name: \\"y\\" for y,
    \\"\\\\\\"\\" for the " operator. Unescape twice."""
    arg = name[len(prefix):-1].removeprefix('\\"').removesuffix('\\"')
    return re.sub(r"\\(.)", r"\1", re.sub(r"\\(.)", r"\1", arg))


def load_scope() -> list[dict]:
    """The opt-out decisions: selector, scope, reason, issue. Hand-authored."""
    rows = []
    for n, line in enumerate(SCOPE_FILE.read_text(encoding="utf-8").splitlines(), 1):
        if not line.strip() or line.startswith("#") or line.startswith("selector\t"):
            continue
        parts = line.split("\t")
        if len(parts) != 4 or parts[1] != "out" or not re.fullmatch(r"#\d+", parts[3]):
            fail(f"{SCOPE_FILE.name}:{n}: want selector<TAB>out<TAB>reason<TAB>#issue, got {line!r}")
        kind, _, value = parts[0].partition(":")
        if kind not in ("table", "key", "operator", "variant") or not value:
            fail(f"{SCOPE_FILE.name}:{n}: selector must be table:N, key:Obj.Key, operator:op or variant:id")
        rows.append({"kind": kind, "value": value, "reason": parts[2], "issue": parts[3], "used": False})
    return rows


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--wiki", default=os.environ.get("EXCISE_WIKI", str(ROOT.parent / "excise.wiki")),
                    help="clone of the excise wiki (ISO 32000-2 text by clause)")
    ap.add_argument("--results", default=str(ROOT / "logs" / "pdf20-conformance"),
                    help="directory for the CTRF test reports")
    ap.add_argument("--reuse-results", action="store_true",
                    help="use the reports already in --results instead of running the tests (header says so)")
    ap.add_argument("--output", default=str(OUTPUT))
    args = ap.parse_args()

    scope = load_scope()
    inventory = load("arlington-inventory.json")
    checklist = load("iso32000-2-table-checklist.json")
    clause_of, wiki_rev = table_clauses(Path(args.wiki))

    tables = {e["table"]: e for e in checklist["entries"]}
    tables_of_object: dict[str, list[str]] = collections.defaultdict(list)
    for e in checklist["entries"]:
        for obj in e["arlingtonObjects"]:
            tables_of_object[obj].append(e["table"])

    def cite(table_ids: list[str]) -> tuple[str, str]:
        clauses = sorted({clause_of.get(t, "") for t in table_ids} - {""},
                         key=lambda c: [int(p) if p.isdigit() else p for p in re.split(r"[. ]", c)])
        return ",".join(clauses) or "-", ",".join(table_ids) or "-"

    # ---- read: object keys, from every observation the recorder has written ----
    observations = sorted(MANIFESTS.glob("arlington-observation*.json"))
    seen: dict[tuple[str, str], dict] = {}
    corpora = []
    for path in observations:
        obs = json.loads(path.read_text(encoding="utf-8"))
        corpus = obs["corpus"]["directory"]
        corpora.append(f"{corpus} ({obs['corpus']['documents']} docs, {path.name})")
        for k in obs["keys"]:
            row = seen.setdefault((k["Object"], k["Key"]), {"docs": [], "mistyped": 0})
            if k["Occurrences"] > 0:
                row["docs"].append(f"{k['Documents']}/{obs['corpus']['documents']} {corpus}")
            row["mistyped"] += k["TypeMismatches"]

    rows = []
    keys = set()
    for e in inventory["entries"]:
        ident = (e["object"], e["key"])
        if ident in keys:
            fail(f"Arlington key counted twice: {ident}")
        keys.add(ident)
        o = seen.get(ident)
        if o and o["mistyped"]:
            read, evidence = "mistyped", f"{o['mistyped']} type mismatches; " + "; ".join(o["docs"])
        elif o and o["docs"]:
            read, evidence = "exposed", "; ".join(o["docs"])
        else:
            read, evidence = "unknown", "-"
        clause, cited = cite(tables_of_object.get(e["object"], []))
        rows.append(["object-key", f"{e['object']}.{e['key']}", clause, cited, e["sinceVersion"],
                     "yes" if e["newInPdf20"] else "no", read, evidence, "-", "-", "unknown", "in", ""])
    if len(keys) != inventory["summary"]["keys"]:
        fail(f"{len(keys)} keys, the inventory says {inventory['summary']['keys']}")
    stale = set(seen) - keys
    if stale:
        fail(f"observations name keys the inventory does not have: {sorted(stale)[:5]}")

    # ---- operators: parse and render, from running the tests ----
    op_table = {}
    for table, ops in OPERATOR_TABLES.items():
        if tables.get(table, {}).get("coveredBy") != "annex-a-operators":
            fail(f"Table {table} is not an Annex A operator table in the checklist")
        for op in ops:
            if op in op_table:
                fail(f"operator {op} counted twice")
            op_table[op] = table
    if len(op_table) != ANNEX_A_OPERATOR_COUNT:
        fail(f"{len(op_table)} operators, Annex A has {ANNEX_A_OPERATOR_COUNT}")

    results = Path(args.results)
    results.mkdir(parents=True, exist_ok=True)
    parse = outcomes(run_tests(results, [PARSE_CLASS], "operator-parse.ctrf.json", args.reuse_results))
    render = outcomes(run_tests(results, list(RENDER_PROBES), "operator-render.ctrf.json", args.reuse_results))
    variant_tests = tests_of(run_tests(results, [VARIANT_CLASS, COMPARATOR_CLASS],
                                       "operator-variants.ctrf.json", args.reuse_results))

    parse_by_op: dict[str, str] = {}
    prefix = f"{TEST_NS}{PARSE_CLASS}.{PARSE_THEORY}(op: "
    for name, status in parse.items():
        if name.startswith(prefix):
            op = theory_argument(name, prefix)
            if op not in op_table:
                fail(f"{PARSE_CLASS} tests '{op}', which is not an Annex A operator")
            parse_by_op[op] = status
    if not parse_by_op:
        fail(f"no {PARSE_THEORY} rows in the parse report (#1701: a dropped test reads as no evidence)")
    control = parse.get(f"{TEST_NS}{PARSE_CLASS}.{PARSE_INLINE_CONTROL}")
    if control != "passed":
        fail(f"{PARSE_INLINE_CONTROL} {control or 'did not run'}: the inline-image rows rest on it")
    iprefix = f"{TEST_NS}{PARSE_CLASS}.{PARSE_INLINE_THEORY}(op: "
    for name, status in parse.items():
        if name.startswith(iprefix):
            op = theory_argument(name, iprefix)
            if op not in ("BI", "ID", "EI"):
                fail(f"{PARSE_INLINE_THEORY} tests '{op}', which is not an inline-image operator")
            if op in parse_by_op:
                fail(f"'{op}' is in both {PARSE_THEORY} and {PARSE_INLINE_THEORY}")
            parse_by_op[op] = status

    render_by_op: dict[str, list[tuple[str, str]]] = collections.defaultdict(list)
    for cls, probes in RENDER_PROBES.items():
        for test, ops in probes.items():
            name = f"{TEST_NS}{cls}.{test}"
            if name not in render:
                fail(f"{cls}.{test} did not run (renamed, deleted, or dropped by #1701)")
            for op in ops:
                if op not in op_table:
                    fail(f"{test} credits '{op}', which is not an Annex A operator")
                render_by_op[op].append((test, render[name]))

    # ---- operator variants: OperatorVariantConformanceTests, run now ----
    comparator = {n: t["status"] for n, t in variant_tests.items() if f".{COMPARATOR_CLASS}." in n}
    if not comparator or any(st != "passed" for st in comparator.values()):
        fail(f"{COMPARATOR_CLASS} did not pass ({comparator}): the variant verdicts rest on that comparison")
    vprefix = f"{TEST_NS}Pdf20.{VARIANT_CLASS}.{VARIANT_THEORY}(variant: "
    variant_outcome: dict[str, dict] = {}
    pprefix = f"{TEST_NS}Pdf20.{VARIANT_CLASS}.{PROBE_THEORY}(probe: "
    probes_run: set[str] = set()
    for name, t in variant_tests.items():
        if not name.startswith(pprefix):
            continue
        pid = theory_argument(name, pprefix)
        if pid not in OPERATOR_PROBES:
            fail(f"{VARIANT_CLASS} probes '{pid}', which OPERATOR_PROBES does not list")
        if NON_DISCRIMINATING in (t.get("message") or ""):
            fail(f"the probe {pid} cannot fail: {t['message'][:300]}")
        probes_run.add(pid)
        for op in OPERATOR_PROBES[pid]:
            if op not in op_table:
                fail(f"probe {pid} credits '{op}', which is not an Annex A operator")
            if op in NO_RENDER_PROBE:
                fail(f"probe {pid} credits '{op}', which NO_RENDER_PROBE says has none")
            render_by_op[op].append((f"{PROBE_THEORY}({pid})", t["status"]))
    if missing_probes := sorted(set(OPERATOR_PROBES) - probes_run):
        fail(f"no {PROBE_THEORY} result for {missing_probes} (renamed, deleted, or dropped by #1701)")
    for name, t in variant_tests.items():
        if f".{VARIANT_CLASS}." not in name or name.startswith(pprefix):
            continue
        if not name.startswith(vprefix):
            # A theory that failed as a whole (its data threw) has no argument.
            fail(f"{name} {t['status']}: {(t.get('message') or '')[:300]}")
        vid = theory_argument(name, vprefix)
        if vid not in VARIANTS:
            fail(f"{VARIANT_CLASS} tests '{vid}', which VARIANTS does not list")
        if VARIANTS[vid][1]:
            fail(f"{VARIANT_CLASS} tests '{vid}', which VARIANTS says has no fixture ({VARIANTS[vid][1]})")
        if NON_DISCRIMINATING in (t.get("message") or ""):
            fail(f"the fixture for {vid} cannot fail: {t['message'][:300]}")
        variant_outcome[vid] = t
    missing = [v for v, (_, reason) in VARIANTS.items() if not reason and v not in variant_outcome]
    if missing:
        fail(f"no {VARIANT_CLASS} result for {missing} (renamed, deleted, or dropped by #1701)")
    for vid in UNCREDITED_VARIANTS:
        if vid not in VARIANTS:
            fail(f"UNCREDITED_VARIANTS names '{vid}', which VARIANTS does not list")
    for vid in VARIANTS:
        if vid.split(":")[0] not in op_table:
            fail(f"variant {vid} names no Annex A operator")

    scoped: dict[tuple[str, str], dict] = {}
    for d in scope:
        scoped[(d["kind"], d["value"])] = d

    def scope_of(kind: str, value: str) -> tuple[str, str]:
        d = scoped.get((kind, value))
        if not d:
            return "in", ""
        d["used"] = True
        return "out", f"{d['reason']} ({d['issue']})"

    variant_rows: dict[str, list[list[str]]] = collections.defaultdict(list)
    passed_ids = {v for v, t in variant_outcome.items() if t["status"] == "passed"}
    for vid, (vtables, no_case) in VARIANTS.items():
        t = variant_outcome.get(vid)
        if no_case:
            rend, ev = "unknown", no_case
        elif t["status"] == "passed":
            rend, ev = "matches-reference", f"{VARIANT_CLASS} passed"
            op = vid.split(":")[0]
            if vid in INITIAL_VALUE_VARIANTS and not any(
                    p.split(":")[0] == op and p != vid and p not in INITIAL_VALUE_VARIANTS for p in passed_ids):
                rend = "unknown"
                ev = (f"{VARIANT_CLASS} passed, but {vid} is the initial value (\u00a7{INITIAL_VALUE_VARIANTS[vid]}): "
                      "an excise ignoring the operator passes too; no non-initial sibling matches")
            if vid in UNCREDITED_VARIANTS:
                rend, ev = "unknown", f"{VARIANT_CLASS} {UNCREDITED_VARIANTS[vid]}"
        elif t["status"] == "failed":
            rend, ev = "differs-from-reference", f"{VARIANT_CLASS} failed: {(t.get('message') or '').splitlines()[0][:200]}"
        else:
            rend, ev = "unknown", f"{VARIANT_CLASS} {t['status']}: {t.get('extra', {}).get('reason', '')}"
        sc, sc_ev = scope_of("variant", vid)
        clause, cited = cite(vtables)
        variant_rows[vid.split(":")[0]].append(
            ["variant", vid, clause, cited, "-", "-", "-", "-", rend, ev.replace("\t", " "), "unknown", sc, sc_ev])

    for op, table in sorted(op_table.items(), key=lambda kv: (float(kv[1]), kv[0])):
        status = parse_by_op.get(op)
        read = {"passed": "recognised", "failed": "not-recognised"}.get(status, "unknown")
        read_ev = f"{PARSE_CLASS} {status}" if status else "-"
        probes = render_by_op.get(op, [])
        variants = [r for r in variant_rows.get(op, []) if r[11] == "in"]
        vstates = collections.Counter(r[8] for r in variants)
        if any(s == "failed" for _, s in probes) or vstates["differs-from-reference"]:
            rend = "differs-from-reference"
        elif variants:
            # An operator with variants is only as covered as its variants.
            if vstates["matches-reference"] == len(variants):
                rend = "matches-reference"
            elif vstates["matches-reference"]:
                rend = "partial"
            else:
                rend = "unknown"
        elif probes and all(s == "passed" for _, s in probes):
            rend = "matches-reference"
        else:
            rend = "unknown"
        evidence = []
        if variants:
            evidence.append(f"variants {vstates['matches-reference']}/{len(variants)} match" +
                            "".join(f", {n} {s}" for s, n in sorted(vstates.items()) if s != "matches-reference"))
        evidence += [f"{t} {s}" for t, s in probes]
        if not evidence and op in NO_RENDER_PROBE:
            evidence.append(NO_RENDER_PROBE[op])
        rend_ev = "; ".join(evidence) or "-"
        clause, cited = cite([table])
        sc, sc_ev = scope_of("operator", op)
        rows.append(["operator", op, clause, cited, "-", "-", read, read_ev, rend, rend_ev, "unknown", sc, sc_ev])
        rows += variant_rows.get(op, [])

    # ---- spec tables that neither an Arlington key nor an operator row covers ----
    for e in checklist["entries"]:
        t, route = e["table"], e["coveredBy"]
        own_obligation = route == "annex-a-operators" and t not in OPERATOR_TABLES and t not in ANNEX_A_FOLDED
        if route in NON_KEY_ROUTES or own_obligation:
            clause, cited = cite([t])
            sc, sc_ev = scope_of("table", t)
            rows.append(["table", e["caption"].replace("\t", " "), clause, cited, "-", "-",
                         "unknown", f"route: {route}", "-", "-", "unknown", sc, sc_ev])

    # ---- scope of object keys: named directly, or every table they cite is out ----
    out_tables = {d["value"]: d for d in scope if d["kind"] == "table"}
    for d in out_tables.values():
        if d["value"] not in tables:
            fail(f"{SCOPE_FILE.name}: table:{d['value']} is not an ISO 32000-2 table in the checklist")
    for r in rows:
        if r[0] != "object-key":
            continue
        sc, sc_ev = scope_of("key", r[1])
        cited = [] if r[3] == "-" else r[3].split(",")
        if sc == "in" and cited and all(t in out_tables for t in cited):
            for t in cited:
                out_tables[t]["used"] = True
            sc, sc_ev = "out", "; ".join(sorted({f"table {t}: {out_tables[t]['reason']} ({out_tables[t]['issue']})"
                                                 for t in cited}))
        r[11], r[12] = sc, sc_ev
    unused = [f"{d['kind']}:{d['value']}" for d in scope if not d["used"]]
    if unused:
        fail(f"{SCOPE_FILE.name} names rows the table does not have: {unused}")

    # ---- write ----
    in_scope = [r for r in rows if r[11] == "in"]
    counts = collections.Counter((r[0], "read", r[6]) for r in in_scope if r[6] != "-")
    counts.update((r[0], "render", r[8]) for r in in_scope if r[8] != "-")
    counts.update((r[0], "write", r[10]) for r in in_scope)
    kinds = collections.Counter(r[0] for r in rows)
    out_kinds = collections.Counter(r[0] for r in rows if r[11] == "out")
    head = git_head() if not args.reuse_results else f"REUSED REPORTS from {results} (not run on {git_head()})"
    lines = [
        "# PDF 2.0 conformance (#1709). DERIVED by scripts/build-pdf20-conformance.py: regenerate, never edit.",
        "# Rows: ISO 32000-2 as published data (Arlington tsv/2.0 keys, Annex A operators, uncovered ISO tables).",
        "# Status: observed by running excise; no evidence is 'unknown'. 'exposed' = excise's own parser returned",
        "# the key, type-compatible, in a real document (parse level, self-reported, not proof of handling).",
        f"# Arlington {inventory['source']['revision'][:12]}; clauses from excise.wiki {wiki_rev}; "
        f"tests run on excise {head}; key observations: {', '.join(corpora)}.",
        f"# Rows: {sum(kinds.values())} = {kinds['object-key']} object keys + {kinds['operator']} operators + "
        f"{kinds['variant']} operator variants + {kinds['table']} uncovered tables.",
        f"# Scope: {len(rows) - sum(out_kinds.values())} in; {sum(out_kinds.values())} out by decision "
        f"({', '.join(f'{n} {k}' for k, n in sorted(out_kinds.items())) or 'none'}), from {SCOPE_FILE.name}. "
        "Status counts below are in-scope rows only.",
        f"# Citations: {sum(1 for r in rows if r[3] == '-')} rows cite no ISO table (Arlington helper objects such as "
        f"ArrayOf*); {sum(1 for r in rows if r[2] == '-')} have no clause (those, plus tables the wiki text lacks, "
        f"e.g. 13.2 Multimedia).",
    ]
    for kind in ("object-key", "operator", "variant", "table"):
        parts = []
        for axis in ("read", "render", "write"):
            states = {s: n for (k, a, s), n in counts.items() if k == kind and a == axis}
            if states:
                parts.append(axis + " " + ", ".join(f"{s} {n}" for s, n in sorted(states.items())))
        lines.append(f"# {kind}: " + "; ".join(parts))
    lines.append("kind\tfeature\tclause\tiso_table\tsince\tnew_in_2_0\tread\tread_evidence\trender\trender_evidence"
                 "\twrite\tscope\tscope_reason")
    lines += ["\t".join(c or "-" for c in r) for r in rows]
    Path(args.output).write_text("\n".join(lines) + "\n", encoding="utf-8")
    print("\n".join(l for l in lines if l.startswith("# Rows") or l.startswith("# object") or
                    l.startswith("# Scope") or l.startswith("# operator") or l.startswith("# variant") or
                    l.startswith("# table")))
    print(f"wrote {Path(args.output).relative_to(ROOT) if Path(args.output).is_relative_to(ROOT) else args.output}")
    return 0


def git_head() -> str:
    head = subprocess.run(["git", "-C", str(ROOT), "rev-parse", "--short", "HEAD"],
                          capture_output=True, text=True).stdout.strip()
    # Only product code decides what the tests ran against.
    dirty = subprocess.run(["git", "-C", str(ROOT), "status", "--porcelain", "--untracked-files=no",
                            "--", ":(glob)Excise.*/**"], capture_output=True, text=True).stdout.strip()
    return head + ("+dirty" if dirty else "")


if __name__ == "__main__":
    sys.exit(main())
