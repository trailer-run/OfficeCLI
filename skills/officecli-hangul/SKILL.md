---
# officecli: v1.0.67
name: officecli-hangul
description: "Use this skill any time a .hwp or .hwpx file is involved, or when the user mentions Hangul, Korean Hangul word processor files, 한글, 아래아한글, HWP, or HWPX documents. This includes creating, reading, validating, inspecting, or modifying HWP/HWPX documents with officecli."
---

# OfficeCLI Hangul Skill

Use this skill for `.hwp` and `.hwpx` documents. It is the Hangul-specific companion to the base `officecli` skill and covers what the current HWP/HWPX handlers expose.

## Before You Start

Verify `officecli` and `node` are available:

```bash
officecli --version
node --version
```

HWP/HWPX create and edit operations use the bundled rhwp bridge and require a local Node.js runtime. Reading HWP raw streams and HWPX ZIP entries is handled by `officecli`, but semantic create/edit still depends on the bridge.

## Help-First Rule

Do not run `officecli help docx <element>` for HWP/HWPX property names or path support. HWP/HWPX have their own schema help entries and a concise format overview.

Use these commands as the authority for the installed binary:

```bash
officecli help hwp
officecli help hwpx
officecli help hwp paragraph
officecli help hwpx table
```

When this skill and command help disagree, command help is authoritative.

## Mental Model

`.hwpx` is a ZIP package containing XML entries. `officecli` exposes semantic document paths for common paragraph, table, cell, and footnote operations, and raw access under `/hwpx` for existing XML ZIP entries.

`.hwp` is a binary CFB container. `officecli` exposes semantic reading/editing through the rhwp bridge where supported, and raw CFB streams under `/hwp` as read-only output.

Prefer semantic commands first, then raw inspection. Use raw mutation only for existing HWPX XML entries.

## Shell Discipline

Always quote paths that contain brackets or commas:

```bash
officecli get memo.hwpx '/body/p[1]'
officecli set memo.hwpx '/body/p[1]/table[1]/cell[2,3]/p[1]' --prop text="셀 텍스트"
```

Run commands incrementally and check each result. HWP/HWPX table and footnote behavior depends on the control structure exposed by rhwp, so re-read the target path after structural edits.

## Common Workflow

1. Orient before editing.

```bash
officecli view memo.hwpx outline
officecli view memo.hwpx text
officecli get memo.hwpx / --depth 1
```

2. Create a new file when needed.

```bash
officecli create memo.hwpx
officecli create memo.hwp
```

3. Add and edit content through semantic paths.

```bash
officecli add memo.hwpx /body --type p --prop text="회의 메모"
officecli set memo.hwpx '/body/p[1]' --prop text="수정된 회의 메모" --prop bold=true
officecli add memo.hwpx '/body/p[1]' --type table --prop rows=2 --prop cols=3
officecli set memo.hwpx '/body/p[1]/table[1]/cell[2,3]/p[1]' --prop text="확인"
officecli add memo.hwpx '/body/p[1]' --type footnote --prop text="각주 내용"
```

4. Verify after edits.

```bash
officecli validate memo.hwpx
officecli view memo.hwpx text
officecli view memo.hwpx html
```

Use `view html` when the rendered structure matters. Use `view text` for content QA and to catch leaked placeholders or literal shell escapes.

## Supported Paths

Standard HWP/HWPX paths are 1-based:

```text
/body/p[N]
/body/p[N]/table[T]
/body/p[N]/table[T]/cell[R,C]
/body/p[N]/table[T]/cell[R,C]/p[K]
/body/p[N]/footnote[F]
/body/p[N]/footnote[F]/p[K]
```

Nested tables may extend the same natural path recursively when rhwp exposes them:

```text
/body/p[N]/table[T]/cell[R,C]/p[K]/table[T]
/body/p[N]/table[T]/cell[R,C]/p[K]/table[T]/cell[R,C]
```

Advanced aliases may expose rhwp's 0-based internal coordinates, such as:

```text
/section[S]/p[P]/control[C]
/section[S]/p[P]/control[C]/cell[I]/p[K]
```

Treat advanced aliases as implementation-facing. For user-facing workflows, prefer `/body/...` paths; use advanced aliases only when `get` or `query` returns one and you need to address that exact rhwp-backed object.

## Commands And Selectors

Use these semantic commands for normal work:

```bash
officecli get memo.hwpx '/body/p[1]' --depth 2
officecli query memo.hwpx paragraph
officecli query memo.hwpx table
officecli query memo.hwpx cell
officecli query memo.hwpx footnote
officecli add memo.hwpx /body --type p --prop text="새 문단"
officecli add memo.hwpx '/body/p[1]' --type table --prop rows=2 --prop cols=2
officecli add memo.hwpx '/body/p[1]' --type footnote --prop text="참고"
officecli set memo.hwpx '/body/p[1]' --prop text="본문" --prop alignment=center
officecli remove memo.hwpx '/body/p[2]'
officecli move memo.hwpx '/body/p[3]' --before '/body/p[1]'
```

Core paragraph formatting props include:

```text
text, bold, italic, underline, color, size, font, alignment, style
```

Cell paragraph paths (`.../cell[R,C]/p[K]`) accept paragraph text and formatting where supported:

```text
text, bold, italic, underline, color, size, font, alignment, style
```

Cell object paths (`.../cell[R,C]`) expose cell properties, not direct text replacement:

```text
verticalAlign, textDirection
```

Confirm exact current support with `officecli help hwp` or `officecli help hwpx`.

## Raw Access

HWPX raw access lists ZIP entries and reads XML:

```bash
officecli raw memo.hwpx /hwpx
officecli raw memo.hwpx /hwpx/Contents/section0.xml
```

HWPX raw mutation is limited to existing XML entries:

```bash
officecli raw-set memo.hwpx /hwpx/Contents/section0.xml --xpath "..." --action replace --xml "..."
```

HWP raw access is read-only CFB stream inspection:

```bash
officecli raw memo.hwp /hwp
officecli raw memo.hwp /hwp/FileHeader
```

Do not use `add-part` for HWP/HWPX.

## QA Checklist

Before declaring a Hangul document task done:

- Run `officecli validate <file>`.
- Run `officecli view <file> text` and confirm the requested content appears correctly.
- Re-read any edited table, cell, or footnote path with `get --depth 2`.
- Use `officecli view <file> html` when layout or table rendering matters.
- For raw HWPX edits, re-open the raw XML entry and validate the document.

## Known Limits

- HWP `raw-set` and `add-part` are not supported.
- HWPX `raw-set` only mutates existing XML ZIP entries under `/hwpx/...xml`.
- Paragraph `move` and `copy` are plain-text centered; do not expect complex controls to be preserved.
- Table and footnote edits depend on the control structure exposed by rhwp. Re-query the path and run `validate` after editing.
- OOXML format help entries, OOXML element names, and OOXML raw part conventions do not apply to HWP/HWPX.
