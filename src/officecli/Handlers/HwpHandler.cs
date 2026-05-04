// Copyright 2025 OfficeCli (officecli.ai)
// SPDX-License-Identifier: Apache-2.0

using System.IO.Compression;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
using OpenMcdf;
using OfficeCli.Core;
using OfficeCli.Handlers.Hwp;

namespace OfficeCli.Handlers;

public sealed class HwpHandler : IDocumentHandler
{
    private const int HwpTagParaText = 67;
    private const int HwpTagDistributeDocData = 28;
    private const int InlineRecordSizeMarker = 0xFFF;

    private readonly string _filePath;
    private readonly string _format;
    private ExtractedText? _text;
    private JsonObject? _tree;

    public HwpHandler(string filePath, bool editable)
    {
        _filePath = filePath;
        _format = Path.GetExtension(filePath).Equals(".hwpx", StringComparison.OrdinalIgnoreCase)
            ? "HWPX"
            : "HWP";
    }

    public string ViewAsHtml(string? pageFilter = null)
    {
        var pageSelection = HwpPageSelection.Parse(pageFilter);
        var documentBase64 = Convert.ToBase64String(File.ReadAllBytes(_filePath));
        var jsBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(HwpResourceLoader.RhwpJavaScript));
        var wasmBase64 = Convert.ToBase64String(HwpResourceLoader.RhwpWasm);
        var fileName = Path.GetFileName(_filePath);
        var title = HtmlEncoder.Default.Encode(fileName);
        var fileNameJson = "\"" + JsonEncodedText.Encode(fileName).ToString() + "\"";
        var pageJson = pageSelection.ToJson();

        return $$"""
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline' 'wasm-unsafe-eval' 'unsafe-eval' blob:; style-src 'unsafe-inline'; img-src data: blob:; font-src data:; connect-src 'none'; object-src 'none'; base-uri 'none'; form-action 'none'">
<title>{{title}}</title>
<style>
:root { color-scheme: light dark; --bg: #eef0f3; --panel: #ffffff; --text: #1d232a; --muted: #5b6470; --border: #cfd5dd; --accent: #1769aa; }
@media (prefers-color-scheme: dark) { :root { --bg: #171a1f; --panel: #23272f; --text: #eef2f6; --muted: #a7b0bc; --border: #3a414c; --accent: #7ab7f5; } }
* { box-sizing: border-box; }
body { margin: 0; background: var(--bg); color: var(--text); font: 14px/1.4 system-ui, -apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif; }
header { position: sticky; top: 0; z-index: 2; display: flex; gap: 8px; align-items: center; padding: 10px 12px; border-bottom: 1px solid var(--border); background: color-mix(in srgb, var(--panel) 94%, transparent); backdrop-filter: blur(8px); }
button, input { font: inherit; }
button { min-width: 34px; height: 32px; border: 1px solid var(--border); border-radius: 6px; background: var(--panel); color: var(--text); cursor: pointer; }
button:hover { border-color: var(--accent); }
button:disabled { cursor: not-allowed; opacity: .45; }
input[type=number] { width: 68px; height: 32px; border: 1px solid var(--border); border-radius: 6px; background: var(--panel); color: var(--text); padding: 0 8px; }
.spacer { flex: 1; }
.status { color: var(--muted); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
main { min-height: calc(100vh - 54px); padding: 20px; display: flex; justify-content: center; }
#page { transform-origin: top center; transition: transform .12s ease; }
#page svg { display: block; background: white; box-shadow: 0 10px 36px rgb(0 0 0 / .18); max-width: none; }
#message { margin: 48px auto; max-width: 760px; padding: 18px 20px; border: 1px solid var(--border); border-radius: 8px; background: var(--panel); white-space: pre-wrap; }
</style>
</head>
<body>
<header>
  <button id="prev" title="Previous page" aria-label="Previous page">&lt;</button>
  <input id="pageNo" type="number" min="1" value="1" aria-label="Page number">
  <span id="total" class="status">/ ...</span>
  <button id="next" title="Next page" aria-label="Next page">&gt;</button>
  <button id="zoomOut" title="Zoom out" aria-label="Zoom out">-</button>
  <button id="zoomIn" title="Zoom in" aria-label="Zoom in">+</button>
  <button id="fit" title="Fit width" aria-label="Fit width">Fit</button>
  <button id="reload" title="Reload page" aria-label="Reload page">Reload</button>
  <span class="spacer"></span>
  <span id="status" class="status">{{title}}</span>
</header>
<main>
  <div id="page"></div>
  <div id="message">Loading...</div>
</main>
<script>
const RHWP_JS_B64 = "{{jsBase64}}";
const RHWP_WASM_B64 = "{{wasmBase64}}";
const DOCUMENT_B64 = "{{documentBase64}}";
const PAGE_SELECTION = {{pageJson}};
const FILE_NAME = {{fileNameJson}};

const $ = (id) => document.getElementById(id);
const state = { doc: null, total: 0, page: 0, zoom: 1, allowed: null };

function decodeBase64(value) {
  const bin = atob(value);
  const bytes = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
  return bytes;
}

function setMessage(text) {
  $("message").textContent = text;
  $("message").style.display = "block";
  $("page").style.display = "none";
}

function setPageVisible() {
  $("message").style.display = "none";
  $("page").style.display = "block";
}

function normalizeSelection(total) {
  if (!PAGE_SELECTION || PAGE_SELECTION.length === 0) return null;
  const pages = [];
  for (const range of PAGE_SELECTION) {
    const start = Math.max(1, range.start);
    const end = Math.min(total, range.end);
    for (let p = start; p <= end; p++) pages.push(p - 1);
  }
  const unique = [...new Set(pages)].sort((a, b) => a - b);
  if (unique.length === 0) {
    throw new Error(`Requested page is out of range. Total pages: ${total}.`);
  }
  return unique;
}

function updateToolbar() {
  $("pageNo").value = String(state.page + 1);
  $("total").textContent = `/ ${state.total}`;
  $("prev").disabled = !canStep(-1);
  $("next").disabled = !canStep(1);
  $("status").textContent = `${FILE_NAME} - page ${state.page + 1} of ${state.total} - ${Math.round(state.zoom * 100)}%`;
}

function canStep(delta) {
  if (!state.allowed) {
    const next = state.page + delta;
    return next >= 0 && next < state.total;
  }
  const idx = state.allowed.indexOf(state.page);
  const nextIdx = idx + delta;
  return nextIdx >= 0 && nextIdx < state.allowed.length;
}

function step(delta) {
  if (!canStep(delta)) return;
  if (state.allowed) {
    state.page = state.allowed[state.allowed.indexOf(state.page) + delta];
  } else {
    state.page += delta;
  }
  render();
}

function setZoom(next) {
  state.zoom = Math.min(3, Math.max(0.25, next));
  $("page").style.transform = `scale(${state.zoom})`;
  updateToolbar();
}

function fitWidth() {
  const svg = $("page").querySelector("svg");
  if (!svg) return;
  const box = svg.viewBox && svg.viewBox.baseVal && svg.viewBox.baseVal.width
    ? svg.viewBox.baseVal.width
    : svg.getBoundingClientRect().width;
  const available = Math.max(240, document.querySelector("main").clientWidth - 40);
  setZoom(Math.min(2, available / box));
}

function render() {
  try {
    const svg = state.doc.renderPageSvg(state.page);
    $("page").innerHTML = svg;
    setPageVisible();
    setZoom(state.zoom);
  } catch (err) {
    setMessage(err && err.stack ? err.stack : String(err));
  }
}

globalThis.measureTextWidth = function measureTextWidth(text, font) {
  const canvas = measureTextWidth.canvas || (measureTextWidth.canvas = document.createElement("canvas"));
  const ctx = canvas.getContext("2d");
  ctx.font = font || "12px sans-serif";
  return ctx.measureText(text || "").width;
};

(async function boot() {
  try {
    const moduleSource = new Blob([decodeBase64(RHWP_JS_B64)], { type: "text/javascript" });
    const moduleUrl = URL.createObjectURL(moduleSource);
    const rhwp = await import(moduleUrl);
    URL.revokeObjectURL(moduleUrl);
    await rhwp.default({ module_or_path: decodeBase64(RHWP_WASM_B64) });
    state.doc = new rhwp.HwpDocument(decodeBase64(DOCUMENT_B64));
    state.total = state.doc.pageCount();
    if (!state.total) throw new Error("rhwp reported zero pages.");
    state.allowed = normalizeSelection(state.total);
    state.page = state.allowed ? state.allowed[0] : 0;
    updateToolbar();
    render();
  } catch (err) {
    setMessage(err && err.stack ? err.stack : String(err));
  }
})();

$("prev").addEventListener("click", () => step(-1));
$("next").addEventListener("click", () => step(1));
$("zoomOut").addEventListener("click", () => setZoom(state.zoom - 0.1));
$("zoomIn").addEventListener("click", () => setZoom(state.zoom + 0.1));
$("fit").addEventListener("click", fitWidth);
$("reload").addEventListener("click", render);
$("pageNo").addEventListener("change", () => {
  const next = Number.parseInt($("pageNo").value, 10);
  if (!Number.isFinite(next) || next < 1) return updateToolbar();
  const idx = next - 1;
  if (idx >= state.total) return updateToolbar();
  if (state.allowed && !state.allowed.includes(idx)) return updateToolbar();
  state.page = idx;
  render();
});
</script>
</body>
</html>
""";
    }

    public string ViewAsText(int? startLine = null, int? endLine = null, int? maxLines = null, HashSet<string>? cols = null)
    {
        var paragraphs = SliceParagraphs(startLine, endLine, maxLines);
        if (paragraphs.Count == 0 && Text.Source == "unavailable")
            return "(no preview text available)";
        return string.Join(Environment.NewLine, paragraphs.Select(p => $"{p.Path} {p.Text}"));
    }

    public string ViewAsAnnotated(int? startLine = null, int? endLine = null, int? maxLines = null, HashSet<string>? cols = null)
        => ViewAsText(startLine, endLine, maxLines, cols);

    public string ViewAsOutline()
    {
        var paragraphs = Text.Paragraphs;
        if (paragraphs.Count == 0) return "(empty outline)";
        return string.Join(Environment.NewLine, paragraphs.Select(p => $"- {p.Text}"));
    }

    public string ViewAsStats()
    {
        var text = Text;
        var chars = text.Paragraphs.Sum(p => p.Text.Length);
        return string.Join(Environment.NewLine, [
            $"File: {Path.GetFileName(_filePath)}",
            $"Format: {_format}",
            $"Size: {new FileInfo(_filePath).Length} bytes",
            $"Paragraphs: {text.Paragraphs.Count}",
            $"Characters: {chars}",
            $"Text source: {text.Source}"
        ]);
    }

    public JsonNode ViewAsStatsJson()
    {
        var text = Text;
        return new JsonObject
        {
            ["file"] = Path.GetFileName(_filePath),
            ["format"] = _format,
            ["byteSize"] = new FileInfo(_filePath).Length,
            ["paragraphCount"] = text.Paragraphs.Count,
            ["characterCount"] = text.Paragraphs.Sum(p => p.Text.Length),
            ["textSource"] = text.Source
        };
    }

    public JsonNode ViewAsOutlineJson()
    {
        var arr = new JsonArray();
        foreach (var p in Text.Paragraphs)
            arr.Add((JsonNode)new JsonObject { ["path"] = p.Path, ["level"] = 1, ["text"] = p.Text });
        return new JsonObject { ["items"] = arr };
    }

    public JsonNode ViewAsTextJson(int? startLine = null, int? endLine = null, int? maxLines = null, HashSet<string>? cols = null)
    {
        var arr = new JsonArray();
        var paragraphs = SliceParagraphs(startLine, endLine, maxLines);
        foreach (var p in paragraphs)
            arr.Add((JsonNode)new JsonObject { ["path"] = p.Path, ["type"] = "paragraph", ["text"] = p.Text });

        return new JsonObject
        {
            ["totalElements"] = Text.Paragraphs.Count,
            ["elements"] = arr
        };
    }

    public List<DocumentIssue> ViewAsIssues(string? issueType = null, int? limit = null) => [];

    public DocumentNode Get(string path, int depth = 1)
    {
        if (path is "" or "/")
        {
            var root = new DocumentNode
            {
                Path = "/",
                Type = _format.ToLowerInvariant(),
                ChildCount = Text.Paragraphs.Count
            };
            if (depth > 0)
                root.Children = Text.Paragraphs.Select(ToNode).ToList();
            return root;
        }

        if (TryGetParagraph(path, out var paragraph))
        {
            var node = ParagraphNode(paragraph);
            if (depth > 0)
                AddParagraphChildren(node, paragraph, depth);
            return node;
        }

        if (TryGetTable(path, out var table, out var tableParagraph, out _))
        {
            var node = TableNode(tableParagraph, table);
            if (depth > 0)
                node.Children = TableCells(tableParagraph, table).Select(c => CellNode(tableParagraph, table, c, depth - 1)).ToList();
            node.ChildCount = TableCells(tableParagraph, table).Count;
            return node;
        }

        if (TryGetCell(path, out var cell, out var cellParagraph, out var cellTable))
            return CellNode(cellParagraph, cellTable, cell, depth);

        if (TryGetCellParagraph(path, out var cellPara, out var cpParagraph, out var cpTable, out var cpCell))
            return CellParagraphNode(cpParagraph, cpTable, cpCell, cellPara, depth);

        if (TryGetFootnote(path, out var footnote, out var fnParagraph, out _))
        {
            var node = FootnoteNode(fnParagraph, footnote);
            if (depth > 0)
                node.Children = FootnoteParagraphs(footnote).Select(fp => FootnoteParagraphNode(fnParagraph, footnote, fp)).ToList();
            node.ChildCount = FootnoteParagraphs(footnote).Count;
            return node;
        }

        if (TryGetFootnoteParagraph(path, out var footnotePara, out var fpParagraph, out var fpFootnote))
        {
            return FootnoteParagraphNode(fpParagraph, fpFootnote, footnotePara);
        }

        throw new CliException($"Path not found: {path}")
        {
            Code = "not_found",
            Suggestion = "Use /, /body/p[N], /body/p[N]/table[T]/cell[R,C]/p[K], or /body/p[N]/footnote[F]/p[K]."
        };
    }

    public List<DocumentNode> Query(string selector)
    {
        var normalized = selector.Trim().ToLowerInvariant();
        var bracket = normalized.IndexOf('[');
        if (bracket >= 0) normalized = normalized[..bracket];
        if (normalized is "paragraph" or "p")
            return ParagraphObjects().Select(ParagraphNode).ToList();
        if (normalized == "table")
            return ParagraphObjects().SelectMany(p => TablesDeep(p).Select(t => TableNode(t.Paragraph, t.Table))).ToList();
        if (normalized == "cell")
            return ParagraphObjects().SelectMany(p => TablesDeep(p).SelectMany(t => TableCells(t.Paragraph, t.Table).Select(c => CellNode(t.Paragraph, t.Table, c, 0)))).ToList();
        if (normalized == "footnote")
            return ParagraphObjects().SelectMany(p => Footnotes(p).Select(f => FootnoteNode(p, f))).ToList();
        throw new CliException($"Unsupported HWP/HWPX selector: {selector}")
        {
            Code = "unsupported_selector",
            Suggestion = "Use selector 'paragraph', 'table', 'cell', or 'footnote'."
        };
    }

    public List<string> Set(string path, Dictionary<string, string> properties)
    {
        var operations = new List<JsonObject>();
        var unsupported = new List<string>();
        var charProps = BuildHwpCharProps(properties, unsupported);
        var paraProps = BuildHwpParaProps(properties, unsupported);

        if (TryGetParagraph(path, out var paragraph))
        {
            int? formatEndOverride = null;
            if (properties.TryGetValue("text", out var text))
            {
                formatEndOverride = text.Length;
                operations.Add(new JsonObject
                {
                    ["kind"] = "replaceText",
                    ["sectionIndex"] = IntProp(paragraph, "sectionIndex"),
                    ["paragraphIndex"] = IntProp(paragraph, "paragraphIndex"),
                    ["length"] = IntProp(paragraph, "charLength"),
                    ["text"] = text,
                });
            }
            AddFormatOperations(operations, paragraph, charProps, paraProps, formatEndOverride);
        }
        else if (TryGetCellParagraph(path, out var cellPara, out var paragraphForCell, out var tableForCell, out var cell))
        {
            int? formatEndOverride = null;
            if (properties.TryGetValue("text", out var text))
            {
                formatEndOverride = text.Length;
                var pathJson = TextProp(cellPara, "pathJson");
                operations.Add(string.IsNullOrWhiteSpace(pathJson)
                    ? new JsonObject
                {
                    ["kind"] = "replaceCellText",
                    ["sectionIndex"] = IntProp(paragraphForCell, "sectionIndex"),
                    ["paragraphIndex"] = IntProp(paragraphForCell, "paragraphIndex"),
                    ["controlIndex"] = IntProp(tableForCell, "controlIndex"),
                    ["cellIndex"] = IntProp(cell, "cellIndex"),
                    ["cellParagraphIndex"] = IntProp(cellPara, "cellParagraphIndex"),
                    ["length"] = IntProp(cellPara, "charLength"),
                    ["text"] = text,
                }
                    : new JsonObject
                {
                    ["kind"] = "replaceCellTextByPath",
                    ["sectionIndex"] = IntProp(paragraphForCell, "sectionIndex"),
                    ["paragraphIndex"] = IntProp(paragraphForCell, "paragraphIndex"),
                    ["pathJson"] = pathJson,
                    ["length"] = IntProp(cellPara, "charLength"),
                    ["text"] = text,
                });
            }
            if (string.IsNullOrWhiteSpace(TextProp(cellPara, "pathJson")))
            {
                AddCellFormatOperations(operations, paragraphForCell, tableForCell, cell, cellPara, charProps, paraProps, formatEndOverride);
            }
            else
            {
                foreach (var key in properties.Keys.Where(k => !k.Equals("text", StringComparison.OrdinalIgnoreCase)))
                {
                    if (!unsupported.Contains(key, StringComparer.OrdinalIgnoreCase))
                        unsupported.Add(key);
                }
            }
        }
        else if (TryGetCell(path, out var cellNode, out var paragraphForCellProps, out var tableForCellProps))
        {
            var cellProps = BuildHwpCellProps(properties, unsupported);
            foreach (var key in properties.Keys.Where(k => !IsCellOnlyProp(k)))
            {
                if (!unsupported.Contains(key, StringComparer.OrdinalIgnoreCase))
                    unsupported.Add(key);
            }
            if (cellProps.Count > 0)
            {
                operations.Add(new JsonObject
                {
                    ["kind"] = "setCellProperties",
                    ["sectionIndex"] = IntProp(paragraphForCellProps, "sectionIndex"),
                    ["paragraphIndex"] = IntProp(paragraphForCellProps, "paragraphIndex"),
                    ["controlIndex"] = IntProp(tableForCellProps, "controlIndex"),
                    ["cellIndex"] = IntProp(cellNode, "cellIndex"),
                    ["props"] = cellProps,
                });
            }
        }
        else if (TryGetFootnoteParagraph(path, out var footnotePara, out var paragraphForFootnote, out var footnote))
        {
            foreach (var key in properties.Keys.Where(k => !k.Equals("text", StringComparison.OrdinalIgnoreCase)))
            {
                if (!unsupported.Contains(key, StringComparer.OrdinalIgnoreCase))
                    unsupported.Add(key);
            }
            if (properties.TryGetValue("text", out var text))
            {
                operations.Add(new JsonObject
                {
                    ["kind"] = "replaceFootnoteText",
                    ["sectionIndex"] = IntProp(paragraphForFootnote, "sectionIndex"),
                    ["paragraphIndex"] = IntProp(paragraphForFootnote, "paragraphIndex"),
                    ["controlIndex"] = IntProp(footnote, "controlIndex"),
                    ["footnoteParagraphIndex"] = IntProp(footnotePara, "footnoteParagraphIndex"),
                    ["currentTextLength"] = TextProp(footnotePara, "text").Length,
                    ["text"] = text,
                });
            }
        }
        else
        {
            throw PathNotFound(path);
        }

        if (operations.Count > 0)
        {
            RhwpBridgeRunner.Mutate(_filePath, _format.ToLowerInvariant(), operations);
            InvalidateTextCache();
        }
        else if (properties.Count > 0 && unsupported.Count == 0)
        {
            unsupported.AddRange(properties.Keys);
        }
        return unsupported;
    }

    public string Add(string parentPath, string type, InsertPosition? position, Dictionary<string, string> properties)
    {
        var normalizedType = type.Trim().ToLowerInvariant();
        if (normalizedType is "paragraph") normalizedType = "p";
        if (normalizedType == "p")
        {
            if (TryGetCell(parentPath, out var cell, out var paragraph, out var table))
                return AddCellParagraph(parentPath, paragraph, table, cell, properties);
            if (TryGetFootnote(parentPath, out var footnote, out var footnoteParagraph, out _))
                return AddFootnoteParagraph(parentPath, footnoteParagraph, footnote, properties);
            return AddParagraph(parentPath, position, properties);
        }
        if (normalizedType == "table")
            return AddTable(parentPath, properties);
        if (normalizedType == "footnote")
            return AddFootnote(parentPath, properties);
        throw Unsupported($"add {type}");
    }

    public string? Remove(string path)
    {
        if (TryGetTable(path, out var nestedTable, out _, out _) && !string.IsNullOrWhiteSpace(TextProp(nestedTable, "pathJson")))
            throw new CliException($"Removing nested HWP/HWPX tables is not supported yet: {path}")
            {
                Code = "unsupported_operation",
                Suggestion = "Edit nested cell text, or remove the containing cell paragraph/table manually."
            };

        if (TryGetCellParagraph(path, out var cellPara, out var paragraph, out var table, out var cell))
        {
            RhwpBridgeRunner.Mutate(_filePath, _format.ToLowerInvariant(), [new JsonObject
            {
                ["kind"] = "removeCellParagraph",
                ["sectionIndex"] = IntProp(paragraph, "sectionIndex"),
                ["paragraphIndex"] = IntProp(paragraph, "paragraphIndex"),
                ["controlIndex"] = IntProp(table, "controlIndex"),
                ["cellIndex"] = IntProp(cell, "cellIndex"),
                ["cellParagraphIndex"] = IntProp(cellPara, "cellParagraphIndex"),
            }]);
            InvalidateTextCache();
            return null;
        }

        if (TryGetFootnoteParagraph(path, out var footnotePara, out var footnoteParagraph, out var footnote))
        {
            RhwpBridgeRunner.Mutate(_filePath, _format.ToLowerInvariant(), [new JsonObject
            {
                ["kind"] = "removeFootnoteParagraph",
                ["sectionIndex"] = IntProp(footnoteParagraph, "sectionIndex"),
                ["paragraphIndex"] = IntProp(footnoteParagraph, "paragraphIndex"),
                ["controlIndex"] = IntProp(footnote, "controlIndex"),
                ["footnoteParagraphIndex"] = IntProp(footnotePara, "footnoteParagraphIndex"),
            }]);
            InvalidateTextCache();
            return null;
        }

        var paraIndex = ParseParagraphPath(path);
        var paragraphs = ParagraphTexts();
        EnsureParagraphIndex(paraIndex, paragraphs.Count, path);
        paragraphs.RemoveAt(paraIndex);
        if (paragraphs.Count == 0) paragraphs.Add("");
        SaveParagraphs(paragraphs);
        return null;
    }

    public string Move(string sourcePath, string? targetParentPath, InsertPosition? position)
    {
        if (targetParentPath != null && !IsBodyPath(targetParentPath))
            throw new CliException($"Unsupported HWP/HWPX move target: {targetParentPath}")
            {
                Code = "unsupported_operation",
                Suggestion = "Use /body as the target parent for paragraph moves."
            };
        var sourceIndex = ParseParagraphPath(sourcePath);
        var paragraphs = ParagraphTexts();
        EnsureParagraphIndex(sourceIndex, paragraphs.Count, sourcePath);
        var insertIndex = ResolveInsertIndex(position, paragraphs.Count);
        var text = paragraphs[sourceIndex];
        paragraphs.RemoveAt(sourceIndex);
        if (sourceIndex < insertIndex)
            insertIndex--;
        paragraphs.Insert(insertIndex, text);
        SaveParagraphs(paragraphs);
        return $"/body/p[{insertIndex + 1}]";
    }

    public string CopyFrom(string sourcePath, string targetParentPath, InsertPosition? position)
    {
        if (!IsBodyPath(targetParentPath))
            throw new CliException($"Unsupported HWP/HWPX copy target: {targetParentPath}")
            {
                Code = "unsupported_operation",
                Suggestion = "Use /body as the target parent for paragraph copies."
            };
        var sourceIndex = ParseParagraphPath(sourcePath);
        var paragraphs = ParagraphTexts();
        EnsureParagraphIndex(sourceIndex, paragraphs.Count, sourcePath);
        var insertIndex = ResolveInsertIndex(position, paragraphs.Count);
        paragraphs.Insert(insertIndex, paragraphs[sourceIndex]);
        SaveParagraphs(paragraphs);
        return $"/body/p[{insertIndex + 1}]";
    }
    public string Raw(string partPath, int? startRow = null, int? endRow = null, HashSet<string>? cols = null)
        => _format == "HWPX" ? RawHwpx(partPath) : RawHwp(partPath);

    public void RawSet(string partPath, string xpath, string action, string? xml)
    {
        if (_format != "HWPX")
            throw UnsupportedRawSet();
        RawSetHwpx(partPath, xpath, action, xml);
    }

    public (string RelId, string PartPath) AddPart(string parentPartPath, string partType, Dictionary<string, string>? properties = null)
        => throw new CliException("HWP/HWPX add-part is not supported. HWPX raw-set can modify existing XML ZIP entries only; HWP raw streams are read-only.")
        {
            Code = "unsupported_operation",
            Suggestion = "Use HWPX raw-set on /hwpx/...xml for existing XML entries, or use semantic add/set commands."
        };
    public List<ValidationError> Validate()
    {
        var response = RhwpBridgeRunner.Validate(_filePath);
        var errors = new List<ValidationError>();
        if (response.Validation?.Warnings != null)
        {
            foreach (var warning in response.Validation.Warnings)
            {
                if (warning == null) continue;
                var type = warning["type"]?.GetValue<string>() ?? "rhwp_warning";
                var message = warning["message"]?.GetValue<string>()
                    ?? warning["description"]?.GetValue<string>()
                    ?? warning.ToJsonString();
                var path = warning["path"]?.GetValue<string>();
                errors.Add(new ValidationError(type, message, path, _format.ToLowerInvariant()));
            }
        }
        return errors;
    }
    public bool TryExtractBinary(string path, string destPath, out string? contentType, out long byteCount)
    {
        contentType = null;
        byteCount = 0;
        return false;
    }

    public void Dispose()
    {
    }

    private ExtractedText Text => _text ??= ExtractText();

    private JsonObject Tree => _tree ??= RhwpBridgeRunner.InspectTree(_filePath).Tree
        ?? throw new CliException("rhwp bridge did not return an inspection tree.")
        {
            Code = "corrupt_file",
            Suggestion = "Verify the HWP/HWPX file can be opened and is not corrupted."
        };

    private void InvalidateTextCache()
    {
        _text = null;
        _tree = null;
    }

    private List<JsonObject> ParagraphObjects()
        => (Tree["paragraphs"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];

    private bool TryGetParagraph(string path, out JsonObject paragraph)
    {
        paragraph = new JsonObject();
        var match = Regex.Match(path, @"^/body/p\[(\d+)\]$", RegexOptions.IgnoreCase);
        if (match.Success)
        {
            var bodyIndex = int.Parse(match.Groups[1].Value);
            paragraph = ParagraphObjects().FirstOrDefault(p => IntProp(p, "bodyIndex") == bodyIndex) ?? new JsonObject();
            return paragraph.Count > 0;
        }

        match = Regex.Match(path, @"^/section\[(\d+)\]/p\[(\d+)\]$", RegexOptions.IgnoreCase);
        if (match.Success)
        {
            var sectionIndex = int.Parse(match.Groups[1].Value);
            var paragraphIndex = int.Parse(match.Groups[2].Value);
            paragraph = ParagraphObjects().FirstOrDefault(p =>
                IntProp(p, "sectionIndex") == sectionIndex
                && IntProp(p, "paragraphIndex") == paragraphIndex) ?? new JsonObject();
            return paragraph.Count > 0;
        }

        return false;
    }

    private bool TryGetTable(string path, out JsonObject table, out JsonObject paragraph, out int tableOrdinal)
    {
        table = new JsonObject();
        paragraph = new JsonObject();
        tableOrdinal = 0;
        var match = Regex.Match(path, @"^/body/p\[(\d+)\]/table\[(\d+)\]$", RegexOptions.IgnoreCase);
        if (match.Success)
        {
            if (!TryGetParagraph($"/body/p[{match.Groups[1].Value}]", out paragraph)) return false;
            tableOrdinal = int.Parse(match.Groups[2].Value);
            table = Tables(paragraph).ElementAtOrDefault(tableOrdinal - 1) ?? new JsonObject();
            return table.Count > 0;
        }

        match = Regex.Match(path, @"^/section\[(\d+)\]/p\[(\d+)\]/control\[(\d+)\]$", RegexOptions.IgnoreCase);
        if (match.Success)
        {
            if (!TryGetParagraph($"/section[{match.Groups[1].Value}]/p[{match.Groups[2].Value}]", out paragraph)) return false;
            var controlIndex = int.Parse(match.Groups[3].Value);
            table = Tables(paragraph).FirstOrDefault(t => IntProp(t, "controlIndex") == controlIndex) ?? new JsonObject();
            return table.Count > 0;
        }

        foreach (var candidateParagraph in ParagraphObjects())
        {
            foreach (var (candidateTable, candidateOrdinal) in TablesDeep(candidateParagraph).Select((value, index) => (value.Table, index + 1)))
            {
                if (PathMatches(candidateTable, path))
                {
                    paragraph = candidateParagraph;
                    table = candidateTable;
                    tableOrdinal = candidateOrdinal;
                    return true;
                }
            }
        }

        return false;
    }

    private bool TryGetCell(string path, out JsonObject cell, out JsonObject paragraph, out JsonObject table)
    {
        cell = new JsonObject();
        paragraph = new JsonObject();
        table = new JsonObject();
        var match = Regex.Match(path, @"^(/body/p\[\d+\]/table\[\d+\])/cell\[(\d+),(\d+)\]$", RegexOptions.IgnoreCase);
        if (match.Success)
        {
            if (!TryGetTable(match.Groups[1].Value, out table, out paragraph, out _)) return false;
            var row = int.Parse(match.Groups[2].Value);
            var col = int.Parse(match.Groups[3].Value);
            cell = TableCells(paragraph, table).FirstOrDefault(c => IntProp(c, "row") == row && IntProp(c, "col") == col) ?? new JsonObject();
            return cell.Count > 0;
        }

        match = Regex.Match(path, @"^(/section\[\d+\]/p\[\d+\]/control\[\d+\])/cell\[(\d+)\]$", RegexOptions.IgnoreCase);
        if (match.Success)
        {
            if (!TryGetTable(match.Groups[1].Value, out table, out paragraph, out _)) return false;
            var cellIndex = int.Parse(match.Groups[2].Value);
            cell = TableCells(paragraph, table).FirstOrDefault(c => IntProp(c, "cellIndex") == cellIndex) ?? new JsonObject();
            return cell.Count > 0;
        }

        foreach (var candidateParagraph in ParagraphObjects())
        {
            foreach (var (_, candidateTable) in TablesDeep(candidateParagraph))
            {
                var candidateCell = TableCells(candidateParagraph, candidateTable)
                    .FirstOrDefault(c => PathMatches(c, path));
                if (candidateCell != null)
                {
                    paragraph = candidateParagraph;
                    table = candidateTable;
                    cell = candidateCell;
                    return true;
                }
            }
        }

        return false;
    }

    private bool TryGetCellParagraph(string path, out JsonObject cellPara, out JsonObject paragraph, out JsonObject table, out JsonObject cell)
    {
        cellPara = new JsonObject();
        paragraph = new JsonObject();
        table = new JsonObject();
        cell = new JsonObject();
        var match = Regex.Match(path, @"^(.+/cell\[(?:\d+,\d+|\d+)\])/p\[(\d+)\]$", RegexOptions.IgnoreCase);
        if (!match.Success || !TryGetCell(match.Groups[1].Value, out cell, out paragraph, out table)) return false;
        var paraIndex = int.Parse(match.Groups[2].Value);
        var isAdvanced = match.Groups[1].Value.StartsWith("/section[", StringComparison.OrdinalIgnoreCase);
        cellPara = CellParagraphs(cell).FirstOrDefault(p =>
            IntProp(p, "cellParagraphIndex") == (isAdvanced ? paraIndex : paraIndex - 1)) ?? new JsonObject();
        if (cellPara.Count > 0) return true;

        foreach (var candidateParagraph in ParagraphObjects())
        {
            foreach (var (_, candidateTable) in TablesDeep(candidateParagraph))
            {
                foreach (var candidateCell in TableCells(candidateParagraph, candidateTable))
                {
                    var candidateCellPara = CellParagraphs(candidateCell)
                        .FirstOrDefault(p => PathMatches(p, path));
                    if (candidateCellPara != null)
                    {
                        paragraph = candidateParagraph;
                        table = candidateTable;
                        cell = candidateCell;
                        cellPara = candidateCellPara;
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private bool TryGetFootnote(string path, out JsonObject footnote, out JsonObject paragraph, out int footnoteOrdinal)
    {
        footnote = new JsonObject();
        paragraph = new JsonObject();
        footnoteOrdinal = 0;
        var match = Regex.Match(path, @"^/body/p\[(\d+)\]/footnote\[(\d+)\]$", RegexOptions.IgnoreCase);
        if (match.Success)
        {
            if (!TryGetParagraph($"/body/p[{match.Groups[1].Value}]", out paragraph)) return false;
            footnoteOrdinal = int.Parse(match.Groups[2].Value);
            footnote = Footnotes(paragraph).ElementAtOrDefault(footnoteOrdinal - 1) ?? new JsonObject();
            return footnote.Count > 0;
        }

        match = Regex.Match(path, @"^/section\[(\d+)\]/p\[(\d+)\]/control\[(\d+)\]$", RegexOptions.IgnoreCase);
        if (match.Success)
        {
            if (!TryGetParagraph($"/section[{match.Groups[1].Value}]/p[{match.Groups[2].Value}]", out paragraph)) return false;
            var controlIndex = int.Parse(match.Groups[3].Value);
            footnote = Footnotes(paragraph).FirstOrDefault(f => IntProp(f, "controlIndex") == controlIndex) ?? new JsonObject();
            return footnote.Count > 0;
        }

        return false;
    }

    private bool TryGetFootnoteParagraph(string path, out JsonObject footnotePara, out JsonObject paragraph, out JsonObject footnote)
    {
        footnotePara = new JsonObject();
        paragraph = new JsonObject();
        footnote = new JsonObject();
        var match = Regex.Match(path, @"^(.+/footnote\[\d+\])/p\[(\d+)\]$", RegexOptions.IgnoreCase);
        if (!match.Success || !TryGetFootnote(match.Groups[1].Value, out footnote, out paragraph, out _)) return false;
        var paraIndex = int.Parse(match.Groups[2].Value);
        footnotePara = FootnoteParagraphs(footnote).FirstOrDefault(p => IntProp(p, "footnoteParagraphIndex") == paraIndex - 1) ?? new JsonObject();
        return footnotePara.Count > 0;
    }

    private static List<JsonObject> Tables(JsonObject paragraph)
        => (paragraph["tables"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];

    private static List<JsonObject> TableCells(JsonObject paragraph, JsonObject table)
        => (table["cells"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];

    private static List<JsonObject> CellParagraphs(JsonObject cell)
        => (cell["paragraphs"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];

    private static List<JsonObject> NestedTables(JsonObject cellPara)
        => (cellPara["tables"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];

    private static bool PathMatches(JsonObject obj, string path)
        => TextProp(obj, "path").Equals(path, StringComparison.OrdinalIgnoreCase)
            || TextProp(obj, "advancedPath").Equals(path, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<(JsonObject Paragraph, JsonObject Table)> TablesDeep(JsonObject paragraph)
    {
        foreach (var table in Tables(paragraph))
        {
            foreach (var nested in TablesDeep(paragraph, table))
                yield return nested;
        }
    }

    private static IEnumerable<(JsonObject Paragraph, JsonObject Table)> TablesDeep(JsonObject paragraph, JsonObject table)
    {
        yield return (paragraph, table);
        foreach (var cell in TableCells(paragraph, table))
        {
            foreach (var cellPara in CellParagraphs(cell))
            {
                foreach (var nestedTable in NestedTables(cellPara))
                {
                    foreach (var nested in TablesDeep(paragraph, nestedTable))
                        yield return nested;
                }
            }
        }
    }

    private static List<JsonObject> Footnotes(JsonObject paragraph)
        => (paragraph["footnotes"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];

    private static List<JsonObject> FootnoteParagraphs(JsonObject footnote)
        => (footnote["paragraphs"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];

    private void AddParagraphChildren(DocumentNode node, JsonObject paragraph, int depth)
    {
        var children = new List<DocumentNode>();
        children.AddRange(Tables(paragraph).Select(t => TableNode(paragraph, t)));
        children.AddRange(Footnotes(paragraph).Select(f => FootnoteNode(paragraph, f)));
        node.Children = children;
        node.ChildCount = children.Count;
        if (depth <= 1) return;

        foreach (var tableNode in node.Children.Where(c => c.Type == "table"))
        {
            if (TryGetTable(tableNode.Path, out var table, out var p, out _))
                tableNode.Children = TableCells(p, table).Select(c => CellNode(p, table, c, depth - 2)).ToList();
        }
        foreach (var footnoteNode in node.Children.Where(c => c.Type == "footnote"))
        {
            if (TryGetFootnote(footnoteNode.Path, out var footnote, out var p, out _))
                footnoteNode.Children = FootnoteParagraphs(footnote).Select(fp => FootnoteParagraphNode(p, footnote, fp)).ToList();
        }
    }

    private static DocumentNode ParagraphNode(JsonObject paragraph)
    {
        var text = TextProp(paragraph, "text");
        return new DocumentNode
        {
            Path = $"/body/p[{IntProp(paragraph, "bodyIndex")}]",
            Type = "paragraph",
            Text = text,
            Preview = text.Length <= 80 ? text : text[..77] + "...",
            ChildCount = Tables(paragraph).Count + Footnotes(paragraph).Count,
            Format =
            {
                ["sectionIndex"] = IntProp(paragraph, "sectionIndex"),
                ["paragraphIndex"] = IntProp(paragraph, "paragraphIndex"),
                ["charLength"] = IntProp(paragraph, "charLength"),
                ["char"] = JsonText(paragraph["charFormat"]),
                ["para"] = JsonText(paragraph["paraFormat"]),
            }
        };
    }

    private static DocumentNode TableNode(JsonObject paragraph, JsonObject table)
    {
        var ordinal = Tables(paragraph).FindIndex(t => ReferenceEquals(t, table)) + 1;
        var path = TextProp(table, "path");
        if (string.IsNullOrWhiteSpace(path))
            path = $"/body/p[{IntProp(paragraph, "bodyIndex")}]/table[{ordinal}]";
        var advancedPath = TextProp(table, "advancedPath");
        return new DocumentNode
        {
            Path = path,
            Type = "table",
            ChildCount = IntProp(table, "cellCount"),
            Format =
            {
                ["sectionIndex"] = IntProp(paragraph, "sectionIndex"),
                ["paragraphIndex"] = IntProp(paragraph, "paragraphIndex"),
                ["controlIndex"] = IntProp(table, "controlIndex"),
                ["rows"] = IntProp(table, "rowCount"),
                ["cols"] = IntProp(table, "colCount"),
                ["pathJson"] = TextProp(table, "pathJson"),
                ["advancedPath"] = advancedPath,
                ["properties"] = JsonText(table["properties"]),
            }
        };
    }

    private static DocumentNode CellNode(JsonObject paragraph, JsonObject table, JsonObject cell, int depth)
    {
        var tableOrdinal = Tables(paragraph).FindIndex(t => ReferenceEquals(t, table)) + 1;
        var children = depth > 0
            ? CellParagraphs(cell).Select(cp => CellParagraphNode(paragraph, table, cell, cp, depth - 1)).ToList()
            : [];
        var path = TextProp(cell, "path");
        if (string.IsNullOrWhiteSpace(path))
            path = $"/body/p[{IntProp(paragraph, "bodyIndex")}]/table[{tableOrdinal}]/cell[{IntProp(cell, "row")},{IntProp(cell, "col")}]";
        var advancedPath = TextProp(cell, "advancedPath");
        return new DocumentNode
        {
            Path = path,
            Type = "cell",
            Text = string.Join(Environment.NewLine, CellParagraphs(cell).Select(p => TextProp(p, "text"))),
            ChildCount = CellParagraphs(cell).Count,
            Children = children,
            Format =
            {
                ["sectionIndex"] = IntProp(paragraph, "sectionIndex"),
                ["paragraphIndex"] = IntProp(paragraph, "paragraphIndex"),
                ["controlIndex"] = IntProp(table, "controlIndex"),
                ["cellIndex"] = IntProp(cell, "cellIndex"),
                ["row"] = IntProp(cell, "row"),
                ["col"] = IntProp(cell, "col"),
                ["pathJson"] = TextProp(cell, "pathJson"),
                ["advancedPath"] = advancedPath,
                ["properties"] = JsonText(cell["properties"]),
            }
        };
    }

    private static DocumentNode CellParagraphNode(JsonObject paragraph, JsonObject table, JsonObject cell, JsonObject cellPara, int depth = 0)
    {
        var tableOrdinal = Tables(paragraph).FindIndex(t => ReferenceEquals(t, table)) + 1;
        var text = TextProp(cellPara, "text");
        var nestedTables = NestedTables(cellPara);
        var path = TextProp(cellPara, "path");
        if (string.IsNullOrWhiteSpace(path))
            path = $"/body/p[{IntProp(paragraph, "bodyIndex")}]/table[{tableOrdinal}]/cell[{IntProp(cell, "row")},{IntProp(cell, "col")}]/p[{IntProp(cellPara, "cellParagraphIndex") + 1}]";
        var advancedPath = TextProp(cellPara, "advancedPath");
        var children = new List<DocumentNode>();
        if (depth > 0)
        {
            foreach (var nestedTable in nestedTables)
            {
                var tableNode = TableNode(paragraph, nestedTable);
                if (depth > 1)
                    tableNode.Children = TableCells(paragraph, nestedTable).Select(c => CellNode(paragraph, nestedTable, c, depth - 2)).ToList();
                children.Add(tableNode);
            }
        }

        return new DocumentNode
        {
            Path = path,
            Type = "paragraph",
            Text = text,
            Preview = text.Length <= 80 ? text : text[..77] + "...",
            ChildCount = nestedTables.Count,
            Children = children,
            Format =
            {
                ["sectionIndex"] = IntProp(paragraph, "sectionIndex"),
                ["paragraphIndex"] = IntProp(paragraph, "paragraphIndex"),
                ["controlIndex"] = IntProp(table, "controlIndex"),
                ["cellIndex"] = IntProp(cell, "cellIndex"),
                ["cellParagraphIndex"] = IntProp(cellPara, "cellParagraphIndex"),
                ["charLength"] = IntProp(cellPara, "charLength"),
                ["pathJson"] = TextProp(cellPara, "pathJson"),
                ["advancedPath"] = advancedPath,
                ["char"] = JsonText(cellPara["charFormat"]),
                ["para"] = JsonText(cellPara["paraFormat"]),
            }
        };
    }

    private static DocumentNode FootnoteNode(JsonObject paragraph, JsonObject footnote)
    {
        var ordinal = Footnotes(paragraph).FindIndex(f => ReferenceEquals(f, footnote)) + 1;
        return new DocumentNode
        {
            Path = $"/body/p[{IntProp(paragraph, "bodyIndex")}]/footnote[{ordinal}]",
            Type = "footnote",
            Text = string.Join(Environment.NewLine, FootnoteParagraphs(footnote).Select(p => TextProp(p, "text"))),
            ChildCount = FootnoteParagraphs(footnote).Count,
            Format =
            {
                ["sectionIndex"] = IntProp(paragraph, "sectionIndex"),
                ["paragraphIndex"] = IntProp(paragraph, "paragraphIndex"),
                ["controlIndex"] = IntProp(footnote, "controlIndex"),
                ["number"] = IntProp(footnote, "number"),
            }
        };
    }

    private static DocumentNode FootnoteParagraphNode(JsonObject paragraph, JsonObject footnote, JsonObject footnotePara)
    {
        var ordinal = Footnotes(paragraph).FindIndex(f => ReferenceEquals(f, footnote)) + 1;
        var text = TextProp(footnotePara, "text");
        return new DocumentNode
        {
            Path = $"/body/p[{IntProp(paragraph, "bodyIndex")}]/footnote[{ordinal}]/p[{IntProp(footnotePara, "footnoteParagraphIndex") + 1}]",
            Type = "paragraph",
            Text = text,
            Preview = text.Length <= 80 ? text : text[..77] + "...",
            Format =
            {
                ["sectionIndex"] = IntProp(paragraph, "sectionIndex"),
                ["paragraphIndex"] = IntProp(paragraph, "paragraphIndex"),
                ["controlIndex"] = IntProp(footnote, "controlIndex"),
                ["footnoteParagraphIndex"] = IntProp(footnotePara, "footnoteParagraphIndex"),
            }
        };
    }

    private static int IntProp(JsonObject obj, string name)
        => obj[name]?.GetValue<int>() ?? 0;

    private static string TextProp(JsonObject obj, string name)
        => obj[name]?.GetValue<string>() ?? "";

    private static string? JsonText(JsonNode? node)
        => node == null ? null : node.ToJsonString();

    private static JsonObject BuildHwpCharProps(Dictionary<string, string> properties, List<string> unsupported)
    {
        var result = new JsonObject();
        foreach (var (key, value) in properties)
        {
            switch (key.ToLowerInvariant())
            {
                case "text":
                case "alignment":
                case "align":
                case "verticalalign":
                case "vertical-align":
                case "textdirection":
                case "text-direction":
                    break;
                case "bold":
                case "italic":
                case "underline":
                    result[key.ToLowerInvariant()] = ParseBool(value, key);
                    break;
                case "color":
                    result["textColor"] = NormalizeHwpTextColor(value);
                    break;
                case "size":
                    result["fontSize"] = ParseHwpFontSize(value);
                    break;
                case "font":
                    result["fontFamily"] = value;
                    break;
                case "style":
                    result["style"] = value;
                    break;
                default:
                    unsupported.Add(key);
                    break;
            }
        }
        return result;
    }

    private static JsonObject BuildHwpParaProps(Dictionary<string, string> properties, List<string> unsupported)
    {
        var result = new JsonObject();
        foreach (var (key, value) in properties)
        {
            switch (key.ToLowerInvariant())
            {
                case "alignment":
                case "align":
                    result["alignment"] = value;
                    break;
            }
        }
        return result;
    }

    private static JsonObject BuildHwpCellProps(Dictionary<string, string> properties, List<string> unsupported)
    {
        var result = new JsonObject();
        foreach (var (key, value) in properties)
        {
            switch (key.ToLowerInvariant())
            {
                case "verticalalign":
                case "vertical-align":
                    result["verticalAlign"] = value;
                    break;
                case "textdirection":
                case "text-direction":
                    result["textDirection"] = value;
                    break;
                case "text":
                case "bold":
                case "italic":
                case "underline":
                case "color":
                case "size":
                case "font":
                case "alignment":
                case "align":
                case "style":
                    break;
                default:
                    unsupported.Add(key);
                    break;
            }
        }
        return result;
    }

    private static bool ParseBool(string value, string propertyName)
    {
        if (value.Equals("true", StringComparison.OrdinalIgnoreCase)
            || value.Equals("1", StringComparison.OrdinalIgnoreCase)
            || value.Equals("yes", StringComparison.OrdinalIgnoreCase)
            || value.Equals("on", StringComparison.OrdinalIgnoreCase))
            return true;
        if (value.Equals("false", StringComparison.OrdinalIgnoreCase)
            || value.Equals("0", StringComparison.OrdinalIgnoreCase)
            || value.Equals("no", StringComparison.OrdinalIgnoreCase)
            || value.Equals("off", StringComparison.OrdinalIgnoreCase))
            return false;

        throw new CliException($"Invalid HWP/HWPX boolean value for {propertyName}: '{value}'.")
        {
            Code = "invalid_argument",
            Suggestion = $"Use {propertyName}=true or {propertyName}=false."
        };
    }

    private static int ParseHwpFontSize(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.EndsWith("pt", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^2].Trim();

        if (!decimal.TryParse(trimmed, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var points)
            || points <= 0)
            throw new CliException($"Invalid HWP/HWPX font size: '{value}'.")
            {
                Code = "invalid_argument",
                Suggestion = "Use a positive point size such as size=24 or size=10.5pt."
            };

        return (int)Math.Round(points * 100m, MidpointRounding.AwayFromZero);
    }

    private static string NormalizeHwpTextColor(string value)
    {
        var trimmed = value.Trim();
        var hex = trimmed.StartsWith('#') ? trimmed[1..] : trimmed;
        if (hex.Length != 6 || !Regex.IsMatch(hex, "^[0-9a-fA-F]{6}$"))
            throw new CliException($"Invalid HWP/HWPX text color: '{value}'.")
            {
                Code = "invalid_argument",
                Suggestion = "Use a six-digit hex color such as color=#FF0000 or color=FF0000."
            };
        return "#" + hex.ToUpperInvariant();
    }

    private static bool IsCellOnlyProp(string key)
        => key.Equals("verticalAlign", StringComparison.OrdinalIgnoreCase)
            || key.Equals("vertical-align", StringComparison.OrdinalIgnoreCase)
            || key.Equals("textDirection", StringComparison.OrdinalIgnoreCase)
            || key.Equals("text-direction", StringComparison.OrdinalIgnoreCase);

    private static void AddFormatOperations(List<JsonObject> operations, JsonObject paragraph, JsonObject charProps, JsonObject paraProps, int? charEndOverride = null)
    {
        if (charProps.Count > 0)
        {
            operations.Add(new JsonObject
            {
                ["kind"] = "applyCharFormat",
                ["sectionIndex"] = IntProp(paragraph, "sectionIndex"),
                ["paragraphIndex"] = IntProp(paragraph, "paragraphIndex"),
                ["end"] = charEndOverride ?? IntProp(paragraph, "charLength"),
                ["props"] = charProps,
            });
        }

        if (paraProps.Count > 0)
        {
            operations.Add(new JsonObject
            {
                ["kind"] = "applyParaFormat",
                ["sectionIndex"] = IntProp(paragraph, "sectionIndex"),
                ["paragraphIndex"] = IntProp(paragraph, "paragraphIndex"),
                ["props"] = paraProps,
            });
        }
    }

    private static void AddCellFormatOperations(List<JsonObject> operations, JsonObject paragraph, JsonObject table, JsonObject cell, JsonObject cellPara, JsonObject charProps, JsonObject paraProps, int? charEndOverride = null)
    {
        if (charProps.Count > 0)
        {
            operations.Add(new JsonObject
            {
                ["kind"] = "applyCellCharFormat",
                ["sectionIndex"] = IntProp(paragraph, "sectionIndex"),
                ["paragraphIndex"] = IntProp(paragraph, "paragraphIndex"),
                ["controlIndex"] = IntProp(table, "controlIndex"),
                ["cellIndex"] = IntProp(cell, "cellIndex"),
                ["cellParagraphIndex"] = IntProp(cellPara, "cellParagraphIndex"),
                ["end"] = charEndOverride ?? IntProp(cellPara, "charLength"),
                ["props"] = charProps,
            });
        }

        if (paraProps.Count > 0)
        {
            operations.Add(new JsonObject
            {
                ["kind"] = "applyCellParaFormat",
                ["sectionIndex"] = IntProp(paragraph, "sectionIndex"),
                ["paragraphIndex"] = IntProp(paragraph, "paragraphIndex"),
                ["controlIndex"] = IntProp(table, "controlIndex"),
                ["cellIndex"] = IntProp(cell, "cellIndex"),
                ["cellParagraphIndex"] = IntProp(cellPara, "cellParagraphIndex"),
                ["props"] = paraProps,
            });
        }
    }

    private static CliException PathNotFound(string path)
        => new($"Path not found: {path}")
        {
            Code = "not_found",
            Suggestion = "Use /body/p[N], /body/p[N]/table[T]/cell[R,C]/p[K], or /body/p[N]/footnote[F]/p[K]."
        };

    private string AddParagraph(string parentPath, InsertPosition? position, Dictionary<string, string> properties)
    {
        if (!IsBodyPath(parentPath))
            throw new CliException($"Unsupported HWP/HWPX paragraph parent: {parentPath}")
            {
                Code = "unsupported_operation",
                Suggestion = "Use /body as the parent path."
            };

        var text = properties.TryGetValue("text", out var value) ? value : "";
        var paragraphs = ParagraphTexts();
        var resultIndex = 0;
        if (paragraphs.Count == 0)
            paragraphs.Add(text);
        else if (position == null && paragraphs.Count == 1 && paragraphs[0].Length == 0)
            paragraphs[0] = text;
        else
        {
            resultIndex = ResolveInsertIndex(position, paragraphs.Count);
            paragraphs.Insert(resultIndex, text);
        }

        SaveParagraphs(paragraphs);
        return $"/body/p[{resultIndex + 1}]";
    }

    private string AddTable(string parentPath, Dictionary<string, string> properties)
    {
        if (TryGetCellParagraph(parentPath, out var cellPara, out var paragraphForCellPara, out var tableForCellPara, out var cellForCellPara))
        {
            if (!string.IsNullOrWhiteSpace(TextProp(tableForCellPara, "pathJson")))
                throw Unsupported("add nested table inside nested table");
            return AddNestedTable(parentPath, paragraphForCellPara, tableForCellPara, cellForCellPara, cellPara, properties);
        }

        if (TryGetCell(parentPath, out var cell, out var paragraphForCell, out var tableForCell))
        {
            if (!string.IsNullOrWhiteSpace(TextProp(tableForCell, "pathJson")))
                throw Unsupported("add nested table inside nested table");
            var firstPara = CellParagraphs(cell).FirstOrDefault() ?? new JsonObject { ["cellParagraphIndex"] = 0, ["charLength"] = 0 };
            return AddNestedTable($"{parentPath}/p[{IntProp(firstPara, "cellParagraphIndex") + 1}]", paragraphForCell, tableForCell, cell, firstPara, properties);
        }

        if (!TryGetParagraph(parentPath, out var paragraph))
            throw PathNotFound(parentPath);

        var rows = ParsePositiveInt(properties, "rows");
        var cols = ParsePositiveInt(properties, "cols");
        var nextOrdinal = Tables(paragraph).Count + 1;
        var operations = new List<JsonObject>
        {
            new()
            {
                ["kind"] = "createTable",
                ["sectionIndex"] = IntProp(paragraph, "sectionIndex"),
                ["paragraphIndex"] = IntProp(paragraph, "paragraphIndex"),
                ["rows"] = rows,
                ["cols"] = cols,
            }
        };
        RhwpBridgeRunner.Mutate(_filePath, _format.ToLowerInvariant(), operations);
        InvalidateTextCache();
        return $"/body/p[{IntProp(paragraph, "bodyIndex")}]/table[{nextOrdinal}]";
    }

    private string AddNestedTable(string parentPath, JsonObject paragraph, JsonObject table, JsonObject cell, JsonObject cellPara, Dictionary<string, string> properties)
    {
        var rows = ParsePositiveInt(properties, "rows");
        var cols = ParsePositiveInt(properties, "cols");
        var html = BuildHtmlTable(rows, cols);
        RhwpBridgeRunner.Mutate(_filePath, _format.ToLowerInvariant(), [new JsonObject
        {
            ["kind"] = "pasteHtmlInCell",
            ["sectionIndex"] = IntProp(paragraph, "sectionIndex"),
            ["paragraphIndex"] = IntProp(paragraph, "paragraphIndex"),
            ["controlIndex"] = IntProp(table, "controlIndex"),
            ["cellIndex"] = IntProp(cell, "cellIndex"),
            ["cellParagraphIndex"] = IntProp(cellPara, "cellParagraphIndex"),
            ["charOffset"] = IntProp(cellPara, "charLength"),
            ["html"] = html,
            ["expectedRows"] = rows,
            ["expectedCols"] = cols,
        }]);
        InvalidateTextCache();
        return $"{parentPath}/table[1]";
    }

    private static string BuildHtmlTable(int rows, int cols)
    {
        var sb = new StringBuilder("<table>");
        for (var row = 0; row < rows; row++)
        {
            sb.Append("<tr>");
            for (var col = 0; col < cols; col++)
                sb.Append("<td></td>");
            sb.Append("</tr>");
        }
        sb.Append("</table>");
        return sb.ToString();
    }

    private string AddCellParagraph(string parentPath, JsonObject paragraph, JsonObject table, JsonObject cell, Dictionary<string, string> properties)
    {
        var text = properties.TryGetValue("text", out var value) ? value : "";
        var currentCount = Math.Max(1, CellParagraphs(cell).Count);
        RhwpBridgeRunner.Mutate(_filePath, _format.ToLowerInvariant(), [new JsonObject
        {
            ["kind"] = "insertCellParagraph",
            ["sectionIndex"] = IntProp(paragraph, "sectionIndex"),
            ["paragraphIndex"] = IntProp(paragraph, "paragraphIndex"),
            ["controlIndex"] = IntProp(table, "controlIndex"),
            ["cellIndex"] = IntProp(cell, "cellIndex"),
            ["cellParagraphIndex"] = currentCount - 1,
            ["text"] = text,
        }]);
        InvalidateTextCache();
        return $"{parentPath}/p[{currentCount + 1}]";
    }

    private string AddFootnote(string parentPath, Dictionary<string, string> properties)
    {
        if (!TryGetParagraph(parentPath, out var paragraph))
            throw PathNotFound(parentPath);

        var text = properties.TryGetValue("text", out var value) ? value : "";
        var currentCount = Footnotes(paragraph).Count;
        RhwpBridgeRunner.Mutate(_filePath, _format.ToLowerInvariant(), [new JsonObject
        {
            ["kind"] = "insertFootnote",
            ["sectionIndex"] = IntProp(paragraph, "sectionIndex"),
            ["paragraphIndex"] = IntProp(paragraph, "paragraphIndex"),
            ["charOffset"] = IntProp(paragraph, "charLength"),
            ["text"] = text,
        }]);
        InvalidateTextCache();
        return $"/body/p[{IntProp(paragraph, "bodyIndex")}]/footnote[{currentCount + 1}]";
    }

    private string AddFootnoteParagraph(string parentPath, JsonObject paragraph, JsonObject footnote, Dictionary<string, string> properties)
    {
        var text = properties.TryGetValue("text", out var value) ? value : "";
        var currentCount = Math.Max(1, FootnoteParagraphs(footnote).Count);
        RhwpBridgeRunner.Mutate(_filePath, _format.ToLowerInvariant(), [new JsonObject
        {
            ["kind"] = "insertFootnoteParagraph",
            ["sectionIndex"] = IntProp(paragraph, "sectionIndex"),
            ["paragraphIndex"] = IntProp(paragraph, "paragraphIndex"),
            ["controlIndex"] = IntProp(footnote, "controlIndex"),
            ["footnoteParagraphIndex"] = currentCount - 1,
            ["text"] = text,
        }]);
        InvalidateTextCache();
        var footnoteOrdinal = Footnotes(paragraph).FindIndex(f => ReferenceEquals(f, footnote)) + 1;
        return $"/body/p[{IntProp(paragraph, "bodyIndex")}]/footnote[{footnoteOrdinal}]/p[{currentCount + 1}]";
    }

    private List<string> ParagraphTexts()
    {
        var paragraphs = Text.Paragraphs.Select(p => p.Text).ToList();
        if (paragraphs.Count == 0)
            paragraphs.Add("");
        return paragraphs;
    }

    private void SaveParagraphs(List<string> paragraphs)
    {
        RhwpBridgeRunner.Mutate(
            _filePath,
            _format.ToLowerInvariant(),
            [RebuildParagraphsOperation(paragraphs)]);
        InvalidateTextCache();
    }

    private static JsonObject RebuildParagraphsOperation(List<string> paragraphs)
    {
        var arr = new JsonArray();
        foreach (var paragraph in paragraphs)
            arr.Add((JsonNode?)JsonValue.Create(paragraph));
        return new JsonObject
        {
            ["kind"] = "rebuildParagraphs",
            ["paragraphs"] = arr
        };
    }

    private int ResolveInsertIndex(InsertPosition? position, int childCount)
    {
        var resolved = position?.Resolve(path => ParseParagraphPath(path), childCount);
        if (!resolved.HasValue) return childCount;
        if (resolved.Value < 0 || resolved.Value > childCount)
            throw new CliException($"Insert index {resolved.Value} is out of range for {childCount} HWP/HWPX paragraphs.")
            {
                Code = "invalid_argument",
                Suggestion = $"Use an index between 0 and {childCount}."
            };
        return resolved.Value;
    }

    private static int ParseParagraphPath(string path)
    {
        var match = Regex.Match(path, @"^/body/p\[(\d+)\]$", RegexOptions.IgnoreCase);
        if (!match.Success)
            throw new CliException($"Unsupported HWP/HWPX path: {path}")
            {
                Code = "not_found",
                Suggestion = "Use /body/p[N]."
            };
        return int.Parse(match.Groups[1].Value) - 1;
    }

    private static void EnsureParagraphIndex(int index, int count, string path)
    {
        if (index >= 0 && index < count) return;
        throw new CliException($"Path not found: {path}")
        {
            Code = "not_found",
            Suggestion = $"Use a paragraph path between /body/p[1] and /body/p[{count}]."
        };
    }

    private static bool IsBodyPath(string path)
        => path.Equals("/body", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/", StringComparison.OrdinalIgnoreCase);

    private static int ParsePositiveInt(Dictionary<string, string> properties, string key)
    {
        if (!properties.TryGetValue(key, out var raw)
            || !int.TryParse(raw, out var value)
            || value <= 0)
        {
            throw new CliException($"HWP/HWPX table property '{key}' must be a positive integer.")
            {
                Code = "invalid_argument",
                Suggestion = $"Use --prop {key}=<positive integer>."
            };
        }
        return value;
    }

    private string RawHwpx(string partPath)
    {
        var entryPath = NormalizeHwpxPartPath(partPath);
        using var zip = ZipFile.OpenRead(_filePath);
        if (entryPath.Length == 0)
        {
            return string.Join(Environment.NewLine, zip.Entries
                .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
                .Select(e => $"/hwpx/{e.FullName}\t{e.Length} bytes"));
        }

        var entry = zip.GetEntry(entryPath)
            ?? throw new CliException($"HWPX raw part not found: /hwpx/{entryPath}")
            {
                Code = "not_found",
                Suggestion = "Run raw <file.hwpx> /hwpx to list available ZIP entries."
            };
        using var stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private void RawSetHwpx(string partPath, string xpath, string action, string? xml)
    {
        var entryPath = NormalizeHwpxPartPath(partPath);
        if (entryPath.Length == 0 || !entryPath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
        {
            throw new CliException("HWPX raw-set only supports existing XML ZIP entries under /hwpx.")
            {
                Code = "unsupported_operation",
                Suggestion = "Use a path such as /hwpx/Contents/section0.xml."
            };
        }

        var tempPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_filePath)) ?? Directory.GetCurrentDirectory(), $".{Path.GetFileName(_filePath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var matched = false;
            using (var source = ZipFile.OpenRead(_filePath))
            using (var target = ZipFile.Open(tempPath, ZipArchiveMode.Create))
            {
                foreach (var sourceEntry in source.Entries)
                {
                    var targetEntry = target.CreateEntry(sourceEntry.FullName, CompressionLevel.Optimal);
                    using var sourceStream = sourceEntry.Open();
                    using var targetStream = targetEntry.Open();
                    if (sourceEntry.FullName.Equals(entryPath, StringComparison.OrdinalIgnoreCase))
                    {
                        matched = true;
                        var xdoc = XDocument.Load(sourceStream, LoadOptions.PreserveWhitespace);
                        ExecuteRawXml(xdoc, xpath, action, xml);
                        using var writer = XmlWriter.Create(targetStream, new XmlWriterSettings
                        {
                            Encoding = new UTF8Encoding(false),
                            OmitXmlDeclaration = xdoc.Declaration == null,
                            Indent = false
                        });
                        xdoc.Save(writer);
                    }
                    else
                    {
                        sourceStream.CopyTo(targetStream);
                    }
                }
            }

            if (!matched)
                throw new CliException($"HWPX raw part not found: /hwpx/{entryPath}")
                {
                    Code = "not_found",
                    Suggestion = "Run raw <file.hwpx> /hwpx to list available ZIP entries."
                };

            File.Move(tempPath, _filePath, overwrite: true);
            InvalidateTextCache();
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch
            {
                // Best-effort cleanup only.
            }
        }
    }

    private string RawHwp(string partPath)
    {
        var storagePath = NormalizeHwpPartPath(partPath);
        using var root = RootStorage.OpenRead(_filePath, StorageModeFlags.None);
        if (storagePath.Length == 0)
            return string.Join(Environment.NewLine, EnumerateCfbEntries(root, ""));

        var parts = storagePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        Storage current = root;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (!current.TryOpenStorage(parts[i], out var next))
                throw HwpRawNotFound(partPath);
            current = next;
        }

        var streamName = parts[^1];
        if (!current.TryOpenStream(streamName, out var stream))
            throw HwpRawNotFound(partPath);

        using (stream)
        using (var ms = new MemoryStream())
        {
            stream.CopyTo(ms);
            var bytes = ms.ToArray();
            var text = TryDecodeText(bytes);
            if (text != null) return text;
            return string.Join(Environment.NewLine, [
                $"path: /hwp/{storagePath}",
                $"bytes: {bytes.Length}",
                "encoding: base64",
                Convert.ToBase64String(bytes)
            ]);
        }
    }

    private static string NormalizeHwpxPartPath(string partPath)
    {
        var path = partPath.Trim();
        if (path.Equals("/", StringComparison.Ordinal) || path.Equals("/hwpx", StringComparison.OrdinalIgnoreCase))
            return "";
        if (!path.StartsWith("/hwpx/", StringComparison.OrdinalIgnoreCase))
            throw new CliException($"Unsupported HWPX raw path: {partPath}")
            {
                Code = "not_found",
                Suggestion = "Use /hwpx to list entries or /hwpx/<zip-entry> to read one."
            };
        return path["/hwpx/".Length..];
    }

    private static string NormalizeHwpPartPath(string partPath)
    {
        var path = partPath.Trim();
        if (path.Equals("/", StringComparison.Ordinal) || path.Equals("/hwp", StringComparison.OrdinalIgnoreCase))
            return "";
        if (!path.StartsWith("/hwp/", StringComparison.OrdinalIgnoreCase))
            throw new CliException($"Unsupported HWP raw path: {partPath}")
            {
                Code = "not_found",
                Suggestion = "Use /hwp to list CFB streams or /hwp/<storage>/<stream> to read one."
            };
        return path["/hwp/".Length..];
    }

    private static IEnumerable<string> EnumerateCfbEntries(Storage storage, string prefix)
    {
        foreach (var entry in storage.EnumerateEntries().OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            var path = string.IsNullOrEmpty(prefix) ? entry.Name : $"{prefix}/{entry.Name}";
            var byteCount = 0L;
            if (entry.Type == EntryType.Stream && storage.TryOpenStream(entry.Name, out var entryStream))
            {
                using (entryStream)
                    byteCount = entryStream.Length;
            }
            yield return $"/hwp/{path}\t{entry.Type.ToString().ToLowerInvariant()}\t{byteCount} bytes";
            if (entry.Type == EntryType.Storage && storage.TryOpenStorage(entry.Name, out var child))
            {
                foreach (var nested in EnumerateCfbEntries(child, path))
                    yield return nested;
            }
        }
    }

    private static string? TryDecodeText(byte[] bytes)
    {
        if (bytes.Length == 0) return "";
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes).TrimEnd('\0');
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes).TrimEnd('\0');
        var controlCount = bytes.Count(b => b < 0x09 || (b > 0x0D && b < 0x20));
        if (controlCount == 0)
            return Encoding.UTF8.GetString(bytes).TrimEnd('\0');
        return null;
    }

    private static CliException HwpRawNotFound(string partPath)
        => new($"HWP raw stream not found: {partPath}")
        {
            Code = "not_found",
            Suggestion = "Run raw <file.hwp> /hwp to list available CFB streams."
        };

    private static CliException UnsupportedRawSet()
        => new("HWP raw-set is not supported. HWP CFB streams are exposed as read-only raw data.")
        {
            Code = "unsupported_operation",
            Suggestion = "Use raw <file.hwp> /hwp/<stream> for read-only inspection."
        };

    private static void ExecuteRawXml(XDocument xdoc, string xpath, string action, string? xml)
    {
        var nsManager = BuildNamespaceManager(xdoc);
        var nodes = xdoc.XPathSelectElements(xpath, nsManager).ToList();
        if (nodes.Count == 0)
            throw new CliException($"raw-set: XPath matched no elements: {xpath}")
            {
                Code = "not_found",
                Suggestion = "Use raw first to inspect namespaces and target XML."
            };

        foreach (var node in nodes)
        {
            switch (action.ToLowerInvariant())
            {
                case "append":
                    RequireXml(xml, action);
                    foreach (var el in ParseXmlFragment(xml!, xdoc))
                        node.Add(el);
                    break;
                case "prepend":
                    RequireXml(xml, action);
                    foreach (var el in ParseXmlFragment(xml!, xdoc).AsEnumerable().Reverse())
                        node.AddFirst(el);
                    break;
                case "insertbefore" or "before":
                    RequireXml(xml, action);
                    foreach (var el in ParseXmlFragment(xml!, xdoc).AsEnumerable().Reverse())
                        node.AddBeforeSelf(el);
                    break;
                case "insertafter" or "after":
                    RequireXml(xml, action);
                    foreach (var el in ParseXmlFragment(xml!, xdoc))
                        node.AddAfterSelf(el);
                    break;
                case "replace":
                    RequireXml(xml, action);
                    node.ReplaceWith(ParseXmlFragment(xml!, xdoc).ToArray());
                    break;
                case "remove" or "delete":
                    node.Remove();
                    break;
                case "setattr":
                    RequireXml(xml, action);
                    SetRawAttribute(node, xml!, nsManager);
                    break;
                default:
                    throw InvalidRawSetArgument($"Unknown action: {action}. Supported: append, prepend, insertbefore, insertafter, replace, remove, setattr");
            }
        }
    }

    private static void RequireXml(string? xml, string action)
    {
        if (xml == null)
            throw InvalidRawSetArgument($"--xml is required for {action}");
    }

    private static List<XElement> ParseXmlFragment(string xml, XDocument contextDoc)
    {
        var namespaceAttributes = contextDoc.Root?.Attributes().Where(a => a.IsNamespaceDeclaration).ToList() ?? [];
        var declarations = string.Join(" ", namespaceAttributes.Select(a =>
            a.Name.Namespace == XNamespace.Xmlns
                ? $"xmlns:{a.Name.LocalName}=\"{a.Value}\""
                : $"xmlns=\"{a.Value}\""));
        var defaultNamespace = contextDoc.Root?.Name.NamespaceName;
        if (!string.IsNullOrEmpty(defaultNamespace) && !declarations.Contains("xmlns=", StringComparison.Ordinal))
            declarations += $" xmlns=\"{defaultNamespace}\"";
        var wrapped = $"<_root {declarations}>{xml}</_root>";
        return XDocument.Parse(wrapped).Root!.Elements().ToList();
    }

    private static XmlNamespaceManager BuildNamespaceManager(XDocument xdoc)
    {
        var manager = new XmlNamespaceManager(new NameTable());
        if (xdoc.Root != null)
        {
            if (!string.IsNullOrEmpty(xdoc.Root.Name.NamespaceName))
                manager.AddNamespace("default", xdoc.Root.Name.NamespaceName);
            foreach (var attr in xdoc.Root.Attributes().Where(a => a.IsNamespaceDeclaration))
            {
                var prefix = attr.Name.Namespace == XNamespace.Xmlns ? attr.Name.LocalName : "default";
                manager.AddNamespace(prefix, attr.Value);
            }
        }
        return manager;
    }

    private static void SetRawAttribute(XElement node, string spec, XmlNamespaceManager nsManager)
    {
        var eq = spec.IndexOf('=');
        if (eq <= 0) throw InvalidRawSetArgument("setattr format: name=value");
        var name = spec[..eq];
        var value = spec[(eq + 1)..];
        var colon = name.IndexOf(':');
        if (colon > 0)
        {
            var prefix = name[..colon];
            var local = name[(colon + 1)..];
            var ns = nsManager.LookupNamespace(prefix);
            node.SetAttributeValue(ns == null ? name : XName.Get(local, ns), value);
        }
        else
        {
            node.SetAttributeValue(name, value);
        }
    }

    private static CliException InvalidRawSetArgument(string message)
        => new(message)
        {
            Code = "invalid_argument",
            Suggestion = "Use --action append|prepend|insertbefore|insertafter|replace|remove|setattr and provide --xml where required."
        };

    private ExtractedText ExtractText()
        => _format == "HWPX" ? ExtractHwpxText() : ExtractHwpText();

    private ExtractedText ExtractHwpText()
    {
        var bodyText = ExtractHwpBodyText();
        var previewText = ExtractHwpPreviewText();
        var semanticText = ExtractRhwpTreeText();
        var best = CharacterCount(bodyText) >= CharacterCount(previewText) ? bodyText : previewText;
        return CharacterCount(best) >= CharacterCount(semanticText) ? best : semanticText;
    }

    private ExtractedText ExtractRhwpTreeText()
    {
        try
        {
            var response = RhwpBridgeRunner.InspectTree(_filePath);
            var paragraphs = new List<string>();
            foreach (var paragraph in (response.Tree?["paragraphs"] as JsonArray)?.OfType<JsonObject>() ?? [])
            {
                var text = TextProp(paragraph, "text");
                if (!string.IsNullOrWhiteSpace(text))
                    paragraphs.Add(text);
                foreach (var tableText in Tables(paragraph).SelectMany(FlattenTableText))
                    paragraphs.Add(tableText);
            }
            return new ExtractedText(paragraphs.Count > 0 ? "rhwp semantic tree" : "unavailable", ToParagraphs(paragraphs));
        }
        catch
        {
            return new ExtractedText("unavailable", []);
        }
    }

    private static IEnumerable<string> FlattenTableText(JsonObject table)
    {
        foreach (var cell in TableCells(new JsonObject(), table))
        {
            foreach (var cellPara in CellParagraphs(cell))
            {
                var text = TextProp(cellPara, "text");
                if (!string.IsNullOrWhiteSpace(text))
                    yield return text;
                foreach (var nestedTable in NestedTables(cellPara))
                {
                    foreach (var nestedText in FlattenTableText(nestedTable))
                        yield return nestedText;
                }
            }
        }
    }

    private ExtractedText ExtractHwpBodyText()
    {
        try
        {
            var flags = ReadHwpFlags();
            var compressed = IsHwpCompressed(flags);
            var distribution = IsHwpDistribution(flags);
            var paragraphs = new List<string>();

            using var root = RootStorage.OpenRead(_filePath, StorageModeFlags.None);
            var storageName = distribution ? "ViewText" : "BodyText";
            if (!root.TryOpenStorage(storageName, out var bodyText))
                return new ExtractedText("unavailable", []);

            for (var sectionIndex = 0; sectionIndex < 1000; sectionIndex++)
            {
                if (!bodyText.TryOpenStream($"Section{sectionIndex}", out var section))
                {
                    if (sectionIndex == 0) return new ExtractedText("unavailable", []);
                    break;
                }

                using (section)
                using (var ms = new MemoryStream())
                {
                    section.CopyTo(ms);
                    var raw = ms.ToArray();
                    var sectionBytes = distribution
                        ? DecryptViewTextSection(raw, compressed)
                        : compressed ? DecompressHwpSection(raw) : raw;
                    paragraphs.AddRange(ExtractParagraphTextRecords(sectionBytes));
                }
            }

            return new ExtractedText(
                paragraphs.Count > 0
                    ? distribution ? "ViewText decrypted" : compressed ? "BodyText compressed" : "BodyText"
                    : "unavailable",
                ToParagraphs(paragraphs));
        }
        catch
        {
            return new ExtractedText("unavailable", []);
        }
    }

    private ExtractedText ExtractHwpPreviewText()
    {
        try
        {
            _ = TryReadCompoundStream(_filePath, "FileHeader");
            var bytes = TryReadCompoundStream(_filePath, "PrvText");
            if (bytes == null || bytes.Length == 0)
                return new ExtractedText("unavailable", []);
            var text = Encoding.Unicode.GetString(bytes).Trim('\uFEFF', '\0', '\r', '\n', ' ');
            return new ExtractedText("PrvText", SplitParagraphs(text));
        }
        catch
        {
            return new ExtractedText("unavailable", []);
        }
    }

    private ExtractedText ExtractHwpxText()
    {
        var paragraphs = new List<string>();
        try
        {
            using var zip = ZipFile.OpenRead(_filePath);
            foreach (var entry in zip.Entries
                .Where(e => e.FullName.StartsWith("Contents/", StringComparison.OrdinalIgnoreCase)
                    && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase))
            {
                using var stream = entry.Open();
                var doc = XDocument.Load(stream, LoadOptions.None);
                foreach (var p in doc.Descendants().Where(IsParagraphLike))
                {
                    var text = string.Concat(p.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value));
                    if (!string.IsNullOrWhiteSpace(text))
                        paragraphs.Add(NormalizeWhitespace(text));
                }
            }
        }
        catch
        {
            return new ExtractedText("unavailable", []);
        }

        return new ExtractedText(paragraphs.Count > 0 ? "HWPX XML" : "unavailable", ToParagraphs(paragraphs));
    }

    private static bool IsParagraphLike(XElement element)
    {
        var localName = element.Name.LocalName;
        return localName is "p" or "para" or "paragraph";
    }

    private static byte[]? TryReadCompoundStream(string filePath, string streamName)
    {
        using var root = RootStorage.OpenRead(filePath, StorageModeFlags.None);
        if (!root.TryOpenStream(streamName, out var stream)) return null;
        using (stream)
        using (var ms = new MemoryStream())
        {
            stream.CopyTo(ms);
            return ms.ToArray();
        }
    }

    private uint ReadHwpFlags()
    {
        var header = TryReadCompoundStream(_filePath, "FileHeader");
        if (header == null || header.Length < 40) return 0;
        return BitConverter.ToUInt32(header, 36);
    }

    private static bool IsHwpCompressed(uint flags)
        => (flags & 0x01) != 0;

    private static bool IsHwpDistribution(uint flags)
        => (flags & 0x04) != 0;

    private static int CharacterCount(ExtractedText text)
        => text.Paragraphs.Sum(p => p.Text.Length);

    private static byte[] DecryptViewTextSection(byte[] sectionData, bool compressed)
    {
        var first = ReadFirstHwpRecord(sectionData);
        if (first.Tag != HwpTagDistributeDocData || first.Payload.Length != 256)
            return [];

        var decryptedHeader = DecryptDistributeDocData(first.Payload);
        var aesKey = ExtractDistributionAesKey(decryptedHeader);
        var encryptedStart = first.HeaderSize + first.Size;
        if (encryptedStart >= sectionData.Length) return [];

        var encryptedBody = sectionData[encryptedStart..];
        var decryptedBody = DecryptAes128Ecb(encryptedBody, aesKey);
        return compressed ? DecompressHwpSection(decryptedBody) : decryptedBody;
    }

    private static HwpRecordSlice ReadFirstHwpRecord(byte[] data)
    {
        if (data.Length < 4) return new HwpRecordSlice(0, 0, 0, []);
        var header = BitConverter.ToUInt32(data, 0);
        var tag = (int)(header & 0x3FF);
        var size = (int)((header >> 20) & 0xFFF);
        var headerSize = 4;
        if (size == InlineRecordSizeMarker)
        {
            if (data.Length < 8) return new HwpRecordSlice(tag, 0, headerSize, []);
            size = unchecked((int)BitConverter.ToUInt32(data, 4));
            headerSize = 8;
        }
        if (size < 0 || headerSize + size > data.Length)
            return new HwpRecordSlice(tag, 0, headerSize, []);
        return new HwpRecordSlice(tag, size, headerSize, data.AsSpan(headerSize, size).ToArray());
    }

    private static byte[] DecryptDistributeDocData(byte[] data)
    {
        var result = data[..256].ToArray();
        var seed = BitConverter.ToUInt32(result, 0);
        var lcg = new MsvcLcg(seed);
        var index = 0;
        uint remaining = 0;
        byte key = 0;

        while (index < result.Length)
        {
            if (remaining == 0)
            {
                key = (byte)(lcg.Rand() & 0xFF);
                remaining = (lcg.Rand() & 0xF) + 1;
            }
            if (index >= 4)
                result[index] ^= key;
            index++;
            remaining--;
        }

        return result;
    }

    private static byte[] ExtractDistributionAesKey(byte[] decryptedHeader)
    {
        var offset = 4 + (decryptedHeader[0] & 0xF);
        if (offset + 16 > decryptedHeader.Length) return [];
        return decryptedHeader.AsSpan(offset, 16).ToArray();
    }

    private static byte[] DecryptAes128Ecb(byte[] encryptedBody, byte[] key)
    {
        if (key.Length != 16 || encryptedBody.Length < 16) return [];
        var usableLength = encryptedBody.Length - (encryptedBody.Length % 16);
        if (usableLength <= 0) return [];
        using var aes = Aes.Create();
        aes.Key = key;
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        using var decryptor = aes.CreateDecryptor();
        return decryptor.TransformFinalBlock(encryptedBody, 0, usableLength);
    }

    private sealed class MsvcLcg(uint seed)
    {
        private uint _seed = seed;

        public uint Rand()
        {
            _seed = unchecked(_seed * 214013 + 2531011);
            return (_seed >> 16) & 0x7FFF;
        }
    }

    private sealed record HwpRecordSlice(int Tag, int Size, int HeaderSize, byte[] Payload);

    private static byte[] DecompressHwpSection(byte[] bytes)
    {
        if (TryDecompress(bytes, useZLib: false, out var deflated))
            return deflated;
        if (TryDecompress(bytes, useZLib: true, out var zlib))
            return zlib;
        return bytes;
    }

    private static bool TryDecompress(byte[] bytes, bool useZLib, out byte[] decompressed)
    {
        decompressed = [];
        try
        {
            using var input = new MemoryStream(bytes);
            using var output = new MemoryStream();
            using (Stream inflater = useZLib
                ? new ZLibStream(input, CompressionMode.Decompress)
                : new DeflateStream(input, CompressionMode.Decompress))
            {
                inflater.CopyTo(output);
            }
            decompressed = output.ToArray();
            return decompressed.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static IEnumerable<string> ExtractParagraphTextRecords(byte[] bytes)
    {
        var offset = 0;
        while (offset + 4 <= bytes.Length)
        {
            var header = BitConverter.ToUInt32(bytes, offset);
            offset += 4;

            var tag = (int)(header & 0x3FF);
            var size = (int)((header >> 20) & 0xFFF);
            if (size == InlineRecordSizeMarker)
            {
                if (offset + 4 > bytes.Length) yield break;
                size = unchecked((int)BitConverter.ToUInt32(bytes, offset));
                offset += 4;
            }

            if (size < 0 || offset + size > bytes.Length)
                yield break;

            if (tag == HwpTagParaText && size > 0)
            {
                var text = DecodeHwpParagraphText(bytes, offset, size);
                if (!string.IsNullOrWhiteSpace(text))
                    yield return text;
            }

            offset += size;
        }
    }

    private static string DecodeHwpParagraphText(byte[] bytes, int offset, int size)
    {
        if (size < 2) return "";

        var end = offset + size;
        var sb = new StringBuilder(size / 2);
        for (var pos = offset; pos + 1 < end;)
        {
            var code = BitConverter.ToUInt16(bytes, pos);
            if (code == 0)
            {
                pos += 2;
            }
            else if (code == 0x0009)
            {
                sb.Append(' ');
                pos += 16;
            }
            else if (code == 0x000A)
            {
                sb.Append(' ');
                pos += 2;
            }
            else if (code == 0x000D)
            {
                break;
            }
            else if (IsHwpExtendedControl(code))
            {
                if (code == 0x0012)
                    sb.Append(' ');
                pos += 16;
            }
            else if (code < 0x0020)
            {
                AppendHwpCharacterControl(sb, code);
                pos += 2;
            }
            else if (char.IsHighSurrogate((char)code) && pos + 3 < end)
            {
                var low = BitConverter.ToUInt16(bytes, pos + 2);
                if (char.IsLowSurrogate((char)low))
                {
                    sb.Append(char.ConvertFromUtf32(char.ConvertToUtf32((char)code, (char)low)));
                    pos += 4;
                }
                else
                {
                    pos += 2;
                }
            }
            else
            {
                var ch = (char)code;
                if (ch != '\uFFFE' && ch != '\uFFFF')
                    sb.Append(ch);
                pos += 2;
            }
        }

        return NormalizeWhitespace(sb.ToString());
    }

    private static bool IsHwpExtendedControl(ushort code)
        => code is >= 0x0001 and <= 0x0008
            or >= 0x000B and <= 0x000C
            or >= 0x000E and <= 0x0017;

    private static void AppendHwpCharacterControl(StringBuilder sb, ushort code)
    {
        switch (code)
        {
            case 0x0018:
                sb.Append('\u00A0');
                break;
            case 0x0019:
                sb.Append(' ');
                break;
            case 0x001E:
                sb.Append('-');
                break;
            case 0x001F:
                sb.Append('\u2007');
                break;
        }
    }

    private List<HwpParagraph> SliceParagraphs(int? startLine, int? endLine, int? maxLines)
    {
        var start = Math.Max(1, startLine ?? 1);
        var end = Math.Min(Text.Paragraphs.Count, endLine ?? Text.Paragraphs.Count);
        if (end < start) return [];
        var items = Text.Paragraphs.Skip(start - 1).Take(end - start + 1);
        if (maxLines.HasValue)
            items = items.Take(Math.Max(0, maxLines.Value));
        return items.ToList();
    }

    private static List<HwpParagraph> SplitParagraphs(string text)
        => ToParagraphs(text.Split(["\r\n", "\n", "\r", "\u2029"], StringSplitOptions.None)
            .Select(NormalizeWhitespace)
            .Where(s => !string.IsNullOrWhiteSpace(s)));

    private static List<HwpParagraph> ToParagraphs(IEnumerable<string> paragraphs)
        => paragraphs.Select((text, idx) => new HwpParagraph($"/body/p[{idx + 1}]", text)).ToList();

    private static string NormalizeWhitespace(string value)
        => Regex.Replace(value, @"\s+", " ").Trim();

    private static DocumentNode ToNode(HwpParagraph paragraph)
        => new()
        {
            Path = paragraph.Path,
            Type = "paragraph",
            Text = paragraph.Text,
            Preview = paragraph.Text.Length <= 80 ? paragraph.Text : paragraph.Text[..77] + "..."
        };

    private static CliException Unsupported(string operation)
        => new($"HWP/HWPX {operation} is not supported. OfficeCLI supports HWP/HWPX as read-only in this release.")
        {
            Code = "unsupported_operation",
            Suggestion = "Use read-only views: view html, view text, view annotated, view outline, view stats, get, or query paragraph."
        };

    private sealed record ExtractedText(string Source, List<HwpParagraph> Paragraphs);
    private sealed record HwpParagraph(string Path, string Text);
}

internal sealed class HwpPageSelection
{
    private HwpPageSelection(List<(int Start, int End)> ranges) => Ranges = ranges;

    private List<(int Start, int End)> Ranges { get; }

    public static HwpPageSelection Parse(string? pageFilter)
    {
        if (string.IsNullOrWhiteSpace(pageFilter))
            return new HwpPageSelection([]);

        var ranges = new List<(int Start, int End)>();
        foreach (var raw in pageFilter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.Contains('-', StringComparison.Ordinal))
            {
                var parts = raw.Split('-', 2, StringSplitOptions.TrimEntries);
                if (!int.TryParse(parts[0], out var start) || !int.TryParse(parts[1], out var end))
                    throw InvalidPage(pageFilter);
                if (start <= 0 || end <= 0)
                    throw new ArgumentException($"Invalid --page value '{pageFilter}': page number must be >= 1.");
                if (end < start)
                    throw new ArgumentException($"Invalid --page value '{pageFilter}': range end must be >= range start.");
                ranges.Add((start, end));
            }
            else
            {
                if (!int.TryParse(raw, out var page))
                    throw InvalidPage(pageFilter);
                if (page <= 0)
                    throw new ArgumentException($"Invalid --page value '{pageFilter}': page number must be >= 1.");
                ranges.Add((page, page));
            }
        }

        return new HwpPageSelection(ranges);
    }

    public string ToJson()
    {
        if (Ranges.Count == 0) return "null";
        var items = Ranges.Select(r => $$"""{"start":{{r.Start}},"end":{{r.End}}}""");
        return "[" + string.Join(",", items) + "]";
    }

    private static ArgumentException InvalidPage(string pageFilter)
        => new($"Invalid --page value '{pageFilter}': expected N or M-N or comma list.");
}
