// Copyright 2025 OfficeCli (officecli.ai)
// SPDX-License-Identifier: Apache-2.0

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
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

        var match = Regex.Match(path, @"^/body/p\[(\d+)\]$", RegexOptions.IgnoreCase);
        if (match.Success)
        {
            var idx = int.Parse(match.Groups[1].Value);
            var para = Text.Paragraphs.ElementAtOrDefault(idx - 1)
                ?? throw new CliException($"Path not found: {path}")
                {
                    Code = "not_found",
                    Suggestion = $"Use a paragraph path between /body/p[1] and /body/p[{Text.Paragraphs.Count}]."
                };
            return ToNode(para);
        }

        throw new CliException($"Path not found: {path}")
        {
            Code = "not_found",
            Suggestion = "HWP/HWPX read paths currently support / and /body/p[N]."
        };
    }

    public List<DocumentNode> Query(string selector)
    {
        var normalized = selector.Trim().ToLowerInvariant();
        var bracket = normalized.IndexOf('[');
        if (bracket >= 0) normalized = normalized[..bracket];
        if (normalized is "paragraph" or "p")
            return Text.Paragraphs.Select(ToNode).ToList();
        throw new CliException($"Unsupported HWP/HWPX selector: {selector}")
        {
            Code = "unsupported_selector",
            Suggestion = "Use selector 'paragraph'."
        };
    }

    public List<string> Set(string path, Dictionary<string, string> properties)
    {
        var paraIndex = ParseParagraphPath(path);
        var unsupported = properties.Keys
            .Where(k => !k.Equals("text", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (!properties.TryGetValue("text", out var text))
            return unsupported.Count > 0 ? unsupported : ["text (required)"];

        var paragraphs = ParagraphTexts();
        EnsureParagraphIndex(paraIndex, paragraphs.Count, path);
        paragraphs[paraIndex] = text;
        SaveParagraphs(paragraphs);
        return unsupported;
    }

    public string Add(string parentPath, string type, InsertPosition? position, Dictionary<string, string> properties)
    {
        var normalizedType = type.Trim().ToLowerInvariant();
        if (normalizedType is "paragraph") normalizedType = "p";
        if (normalizedType == "p")
            return AddParagraph(parentPath, position, properties);
        if (normalizedType == "table")
            return AddTable(parentPath, properties);
        throw Unsupported($"add {type}");
    }

    public string? Remove(string path)
    {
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
    public string Raw(string partPath, int? startRow = null, int? endRow = null, HashSet<string>? cols = null) => throw Unsupported("raw");
    public void RawSet(string partPath, string xpath, string action, string? xml) => throw Unsupported("raw-set");
    public (string RelId, string PartPath) AddPart(string parentPartPath, string partType, Dictionary<string, string>? properties = null) => throw Unsupported("add-part");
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

    private void InvalidateTextCache() => _text = null;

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
        var paraIndex = ParseParagraphPath(parentPath);
        var paragraphs = ParagraphTexts();
        if (paragraphs.Count == 0) paragraphs.Add("");
        EnsureParagraphIndex(paraIndex, paragraphs.Count, parentPath);

        var rows = ParsePositiveInt(properties, "rows");
        var cols = ParsePositiveInt(properties, "cols");
        var operations = new List<JsonObject>
        {
            RebuildParagraphsOperation(paragraphs),
            new()
            {
                ["kind"] = "createTable",
                ["sectionIndex"] = 0,
                ["paragraphIndex"] = paraIndex,
                ["rows"] = rows,
                ["cols"] = cols,
            }
        };
        RhwpBridgeRunner.Mutate(_filePath, _format.ToLowerInvariant(), operations);
        InvalidateTextCache();
        return $"{parentPath}/table[1]";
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

    private ExtractedText ExtractText()
        => _format == "HWPX" ? ExtractHwpxText() : ExtractHwpText();

    private ExtractedText ExtractHwpText()
    {
        var bodyText = ExtractHwpBodyText();
        var previewText = ExtractHwpPreviewText();
        return CharacterCount(bodyText) >= CharacterCount(previewText) ? bodyText : previewText;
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
