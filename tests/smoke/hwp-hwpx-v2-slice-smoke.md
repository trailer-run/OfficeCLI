# HWP/HWPX v2 Slice Smoke Tests

This document captures focused smoke coverage for the HWP/HWPX v2 slice discussed in planning.

Scope:
- In-place paragraph text set preserving controls
- HWP/HWPX paragraph and cell paragraph character formatting
- `get`/`query` table/cell/footnote paths
- HWPX raw `/hwpx` listing/read/raw-set XML
- HWP raw `/hwp` stream read
- Unsupported HWP raw-set/add-part errors

Notes:
- Use a binary built from current source that includes `.hwp`/`.hwpx` dispatch.
- Commands below assume `officecli` is on `PATH`.
- Keep fixture copies under `/tmp` to avoid mutating committed files.

## 0) Fixture Setup

```bash
set -euo pipefail
TMP=/tmp/officecli-hwp-hwpx-v2
rm -rf "$TMP"
mkdir -p "$TMP"

# Existing HWP fixture from this repo.
cp "bin/release/한글문서파일형식_5.0_revision1.3.hwp" "$TMP/sample.hwp"

# Baseline HWPX fixture.
officecli create "$TMP/sample.hwpx"
officecli add "$TMP/sample.hwpx" /body --type p --prop text="alpha"
officecli add "$TMP/sample.hwpx" /body --type p --prop text="beta"

# Optional richer fixtures (recommended for v2 validation):
# - a paragraph containing inline/table controls
# - at least one table with 2x2 cells
# - at least one footnote
# Copy these as needed:
# cp <prepared-control-fixture>.hwpx "$TMP/controls.hwpx"
```

## 1) In-Place Paragraph `set` Preserves Controls

### Current implementation check

```bash
# If controls fixture is available, inspect control-bearing paragraph before set.
officecli get "$TMP/controls.hwpx" '/body/p[1]' --json

# Replace paragraph text.
officecli set "$TMP/controls.hwpx" '/body/p[1]' --prop text='updated text'

# Re-read the same paragraph.
officecli get "$TMP/controls.hwpx" '/body/p[1]' --json
```

Expected current behavior: paragraph text is rewritten in place through the rhwp bridge. Use the raw XML probe below for control-bearing fixtures when control preservation matters.

### Acceptance

```bash
# Control markers/child structure present before set should still exist after set.
# Suggested verification path for HWPX fixtures:
officecli raw "$TMP/controls.hwpx" /hwpx/Contents/section0.xml
```

Pass criteria:
- Paragraph text changed to requested value.
- Existing controls in that paragraph (table/field/footnote anchor, etc.) are preserved.
- Control order and count within paragraph remain unchanged.

## 2) `get` / `query` Table, Cell, Footnote Paths

### Current implementation check

```bash
# get path probes
officecli get "$TMP/sample.hwpx" '/body/p[1]/table[1]' --json
officecli get "$TMP/sample.hwpx" '/body/p[1]/table[1]/cell[1,1]' --json
officecli get "$TMP/sample.hwpx" '/body/p[1]/footnote[1]' --json

# query selector probes
officecli query "$TMP/sample.hwpx" table --json
officecli query "$TMP/sample.hwpx" cell --json
officecli query "$TMP/sample.hwpx" footnote --json
```

Expected current behavior:
- `get` resolves `/`, `/body/p[N]`, table, cell, cell paragraph, footnote, and footnote paragraph paths when those objects exist.
- `query` supports `paragraph`/`p`, `table`, `cell`, and `footnote`.
- Missing fixtures fail with `not_found`; unsupported selectors fail with `unsupported_selector`.

### Acceptance

Pass criteria:
- `get` resolves table/cell/footnote paths and returns stable node envelopes.
- `query table|cell|footnote` returns non-error lists (possibly empty where fixture lacks that element).
- Path shapes are consistent and reusable for `set` where supported. Cell text replacement uses cell paragraph paths such as `/body/p[1]/table[1]/cell[1,1]/p[1]`.

## 3) HWPX raw `/hwpx` Listing / Read / raw-set XML

### Current implementation check

```bash
# Root listing intent
officecli raw "$TMP/sample.hwpx" /hwpx

# Read concrete XML part
officecli raw "$TMP/sample.hwpx" /hwpx/Contents/section0.xml

# Targeted raw-set
officecli raw-set "$TMP/sample.hwpx" /hwpx/Contents/section0.xml \
  --xpath '//*[local-name()="t"][1]' \
  --action replace \
  --xml '<hp:t xmlns:hp="http://www.hancom.co.kr/schema/2011/hwpml">gamma</hp:t>'
```

Expected current behavior: HWPX `raw` lists and reads ZIP entries under `/hwpx`, and HWPX `raw-set` mutates existing XML ZIP entries.

### Acceptance

Pass criteria:
- `raw <hwpx> /hwpx` lists readable XML parts.
- `raw` part read returns exact XML payload for selected part.
- `raw-set` mutates target XML and changes are observable via subsequent `raw` and `get/query`.
- Invalid XPath/action/xml combinations return structured validation errors.

## 4) HWP/HWPX Character Formatting

### Current implementation check

```bash
officecli create "$TMP/format.hwpx"
officecli set "$TMP/format.hwpx" '/body/p[1]' \
  --prop text='테스트' \
  --prop size=24pt \
  --prop color=FF0000 \
  --prop font=Arial \
  --prop bold=true \
  --prop alignment=center

officecli get "$TMP/format.hwpx" '/body/p[1]' --json
officecli raw "$TMP/format.hwpx" /hwpx/Contents/header.xml

officecli add "$TMP/format.hwpx" '/body/p[1]' --type table --prop rows=1 --prop cols=1
officecli set "$TMP/format.hwpx" '/body/p[1]/table[1]/cell[1,1]/p[1]' \
  --prop text='셀' \
  --prop size=10.5pt \
  --prop color=#00AA00 \
  --prop font=Arial \
  --prop bold=true
officecli get "$TMP/format.hwpx" '/body/p[1]/table[1]/cell[1,1]/p[1]' --json
```

Expected current behavior:
- Paragraph `size=24pt` is passed to rhwp as `fontSize: 2400`; `size=10.5pt` is passed as `fontSize: 1050`.
- `color=FF0000` and `color=#00AA00` are normalized to `#RRGGBB`.
- `font=Arial` is resolved through rhwp to a numeric `fontId`.
- `alignment=center` remains paragraph formatting, not character formatting.

### Acceptance

Pass criteria:
- `get --json` shows paragraph char formatting changes such as `fontSize`, `textColor`, `bold`, and font readback where rhwp exposes it.
- `raw .../header.xml` includes a character property with `height="2400"` for the 24pt paragraph format.
- Cell paragraph formatting applies only through `/cell[R,C]/p[K]`; cell-level `/cell[R,C]` remains reserved for cell layout props such as `verticalAlign` and `textDirection`.

## 5) HWP raw `/hwp` Stream Read

### Current implementation check

```bash
# Root stream listing intent
officecli raw "$TMP/sample.hwp" /hwp

# Stream read intents
officecli raw "$TMP/sample.hwp" /hwp/FileHeader
officecli raw "$TMP/sample.hwp" /hwp/PrvText
officecli raw "$TMP/sample.hwp" /hwp/BodyText/Section0
```

Expected current behavior: HWP `raw` lists and reads CFB streams under `/hwp`.

### Acceptance

Pass criteria:
- `/hwp` returns stream/storage listing (e.g., `FileHeader`, `PrvText`, `BodyText/...`).
- Reading a stream returns deterministic encoded output format (binary-safe or decoded text with metadata).
- Missing streams return structured `not_found` style errors.

## 6) Unsupported HWP `raw-set` / `add-part` Errors

### RED/GREEN (must remain unsupported)

```bash
officecli raw-set "$TMP/sample.hwp" /hwp/FileHeader \
  --xpath '/stream' \
  --action replace \
  --xml '<stream />'

officecli add-part "$TMP/sample.hwp" /hwp --type stream
```

Pass criteria:
- Both commands fail.
- Error code is `unsupported_operation`.
- Message clearly states HWP raw mutation/add-part is unsupported.
- Suggestion points users to supported read-only alternatives.

## Suggested Execution Order

1. Run sections 0, 2, and 6 first to lock path/query and unsupported-mutation contracts.
2. Run sections 3 and 5 to validate raw HWPX/HWP access.
3. Run section 4 to validate paragraph and cell paragraph character formatting.
4. Run section 1 with a control-bearing fixture to verify paragraph edits preserve required control structure.
5. Re-run section 2 after structural edits to confirm paths remain stable.
