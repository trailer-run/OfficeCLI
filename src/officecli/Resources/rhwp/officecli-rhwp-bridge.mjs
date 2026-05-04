import fs from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";
import init, { HwpDocument } from "./rhwp.js";

const here = path.dirname(fileURLToPath(import.meta.url));

function readStdin() {
  return new Promise((resolve, reject) => {
    let data = "";
    process.stdin.setEncoding("utf8");
    process.stdin.on("data", chunk => { data += chunk; });
    process.stdin.on("end", () => resolve(data));
    process.stdin.on("error", reject);
  });
}

function writeResponse(payload) {
  process.stdout.write(JSON.stringify(payload));
}

function fail(error) {
  writeResponse({
    ok: false,
    error: error && error.stack ? error.stack : String(error),
  });
  process.exitCode = 1;
}

function createBlank() {
  const doc = HwpDocument.createEmpty();
  doc.createBlankDocument();
  return doc;
}

async function loadDocument(request) {
  if (request.createBlank) return createBlank();
  if (!request.inputPath) throw new Error("inputPath is required unless createBlank is true");
  const bytes = await fs.readFile(request.inputPath);
  const doc = new HwpDocument(bytes);
  if (request.convertToEditable !== false && typeof doc.convertToEditable === "function") {
    doc.convertToEditable();
  }
  return doc;
}

function inspectParagraphs(doc) {
  const paragraphs = [];
  const sectionCount = doc.getSectionCount();
  for (let sectionIndex = 0; sectionIndex < sectionCount; sectionIndex++) {
    const paragraphCount = doc.getParagraphCount(sectionIndex);
    for (let paragraphIndex = 0; paragraphIndex < paragraphCount; paragraphIndex++) {
      const charLength = doc.getParagraphLength(sectionIndex, paragraphIndex);
      paragraphs.push({
        sectionIndex,
        paragraphIndex,
        charLength,
        text: doc.getTextRange(sectionIndex, paragraphIndex, 0, charLength),
      });
    }
  }
  return paragraphs;
}

function parseJson(value, fallback = null) {
  if (value == null || value === "") return fallback;
  try {
    return JSON.parse(value);
  } catch {
    return fallback;
  }
}

function normalizeCharFormatProps(doc, props) {
  const normalized = { ...(props || {}) };
  const fontFamily = normalized.fontFamily;
  delete normalized.fontFamily;

  if (fontFamily != null && String(fontFamily).trim() !== "") {
    if (typeof doc.findOrCreateFontId !== "function") {
      throw new Error("unsupported_operation: rhwp does not expose font creation for this document.");
    }
    const fontId = doc.findOrCreateFontId(String(fontFamily).trim());
    if (!Number.isInteger(fontId) || fontId < 0) {
      throw new Error(`invalid_argument: unable to resolve HWP/HWPX font '${fontFamily}'.`);
    }
    normalized.fontId = fontId;
  }

  return normalized;
}

function tryRead(fn, fallback = null) {
  try {
    return fn();
  } catch {
    return fallback;
  }
}

function pathJson(pathSteps) {
  return pathSteps && pathSteps.length > 0 ? JSON.stringify(pathSteps) : null;
}

function pathKey(pathSteps) {
  return pathJson(pathSteps) ?? "";
}

function clonePathSteps(pathSteps) {
  return pathSteps.map(step => ({ ...step }));
}

function cellCoordinates(cellIndex, colCount, cellInfo = null) {
  const row = Number.isInteger(cellInfo?.row) ? cellInfo.row + 1 : Math.floor(cellIndex / colCount) + 1;
  const col = Number.isInteger(cellInfo?.col) ? cellInfo.col + 1 : (cellIndex % colCount) + 1;
  return { row, col };
}

function ensureTextMeasure() {
  if (typeof globalThis.measureTextWidth !== "function") {
    globalThis.measureTextWidth = text => String(text ?? "").length * 600;
  }
}

function canonicalTablePath(cellPath) {
  const canonical = clonePathSteps(cellPath);
  const last = canonical.at(-1);
  if (last) {
    last.cellIndex = 0;
    last.cellParaIndex = 0;
  }
  return canonical;
}

function collectNestedTablePaths(doc) {
  const byParent = new Map();
  ensureTextMeasure();
  const pageCount = tryRead(() => doc.pageCount(), 0);
  for (let pageIndex = 0; pageIndex < pageCount; pageIndex++) {
    const layout = parseJson(tryRead(() => doc.getPageTextLayout(pageIndex), null), null);
    const runs = Array.isArray(layout?.runs) ? layout.runs : [];
    for (const run of runs) {
      const cellPath = Array.isArray(run.cellPath) ? run.cellPath : [];
      if (cellPath.length < 2) continue;
      const tablePath = canonicalTablePath(cellPath);
      const parentPath = tablePath.slice(0, -1);
      const parentKey = pathKey(parentPath);
      const tableKey = pathKey(tablePath);
      if (!byParent.has(parentKey)) byParent.set(parentKey, new Map());
      byParent.get(parentKey).set(tableKey, tablePath);
    }
  }
  return byParent;
}

function readCellParagraph(doc, sectionIndex, paragraphIndex, table, cell, cellParagraphIndex, cellPathSteps, naturalPath, advancedPath) {
  const cellPathJson = pathJson(cellPathSteps);
  const charLength = table.pathSteps
    ? tryRead(() => doc.getCellParagraphLengthByPath(sectionIndex, paragraphIndex, cellPathJson), 0)
    : tryRead(() => doc.getCellParagraphLength(sectionIndex, paragraphIndex, table.controlIndex, cell.cellIndex, cellParagraphIndex), 0);
  const text = table.pathSteps
    ? tryRead(() => doc.getTextInCellByPath(sectionIndex, paragraphIndex, cellPathJson, 0, charLength), "")
    : tryRead(() => doc.getTextInCell(sectionIndex, paragraphIndex, table.controlIndex, cell.cellIndex, cellParagraphIndex, 0, charLength), "");
  return {
    cellParagraphIndex,
    charLength,
    text,
    path: naturalPath,
    advancedPath,
    pathSteps: cellPathSteps,
    pathJson: cellPathJson,
    charFormat: table.pathSteps ? null : parseJson(tryRead(() => doc.getCellCharPropertiesAt(sectionIndex, paragraphIndex, table.controlIndex, cell.cellIndex, cellParagraphIndex, 0), null)),
    paraFormat: table.pathSteps ? null : parseJson(tryRead(() => doc.getCellParaPropertiesAt(sectionIndex, paragraphIndex, table.controlIndex, cell.cellIndex, cellParagraphIndex), null)),
    tables: [],
  };
}

function readTableCells(doc, sectionIndex, paragraphIndex, table, naturalPath, advancedPath, depthRemaining, nestedTablePaths) {
  const cells = [];
  const colCount = table.colCount || 1;
  for (let cellIndex = 0; cellIndex < table.cellCount; cellIndex++) {
    const cellPathStepsBase = table.pathSteps
      ? table.pathSteps.map((step, index) => index === table.pathSteps.length - 1
        ? { ...step, cellIndex, cellParaIndex: 0 }
        : { ...step })
      : [{ controlIndex: table.controlIndex, cellIndex, cellParaIndex: 0 }];
    const cellPathJsonBase = pathJson(cellPathStepsBase);
    const info = table.pathSteps
      ? parseJson(tryRead(() => doc.getCellInfoByPath(sectionIndex, paragraphIndex, cellPathJsonBase), null))
      : null;
    const { row, col } = cellCoordinates(cellIndex, colCount, info);
    const cellPath = `${naturalPath}/cell[${row},${col}]`;
    const cellAdvancedPath = `${advancedPath}/cell[${cellIndex}]`;
    const cellParagraphCount = table.pathSteps
      ? tryRead(() => doc.getCellParagraphCountByPath(sectionIndex, paragraphIndex, cellPathJsonBase), 0)
      : tryRead(() => doc.getCellParagraphCount(sectionIndex, paragraphIndex, table.controlIndex, cellIndex), 0);
    const paragraphs = [];
    for (let cellParagraphIndex = 0; cellParagraphIndex < cellParagraphCount; cellParagraphIndex++) {
      const cellPathSteps = table.pathSteps
        ? table.pathSteps.map((step, index) => index === table.pathSteps.length - 1
          ? { ...step, cellIndex, cellParaIndex: cellParagraphIndex }
          : { ...step })
        : [{ controlIndex: table.controlIndex, cellIndex, cellParaIndex: cellParagraphIndex }];
      const cellPara = readCellParagraph(
        doc,
        sectionIndex,
        paragraphIndex,
        table,
        { cellIndex },
        cellParagraphIndex,
        cellPathSteps,
        `${cellPath}/p[${cellParagraphIndex + 1}]`,
        `${cellAdvancedPath}/p[${cellParagraphIndex}]`);
      if (depthRemaining > 0 && nestedTablePaths) {
        const nestedPaths = Array.from(nestedTablePaths.get(pathKey(cellPathSteps))?.values() ?? []);
        nestedPaths.forEach((nestedPath, index) => {
          const nested = readNestedTable(doc, sectionIndex, paragraphIndex, cellPara, nestedPath, index + 1, depthRemaining - 1, nestedTablePaths);
          if (nested) cellPara.tables.push(nested);
        });
      }
      paragraphs.push(cellPara);
    }
    cells.push({
      cellIndex,
      row,
      col,
      path: cellPath,
      advancedPath: cellAdvancedPath,
      pathSteps: cellPathStepsBase,
      pathJson: cellPathJsonBase,
      properties: table.pathSteps ? info : parseJson(tryRead(() => doc.getCellProperties(sectionIndex, paragraphIndex, table.controlIndex, cellIndex), null)),
      paragraphs,
    });
  }
  return cells;
}

function readNestedTable(doc, sectionIndex, paragraphIndex, cellPara, tablePathSteps, tableOrdinal, depthRemaining, nestedTablePaths) {
  const tablePathJson = pathJson(tablePathSteps);
  const dimensions = tryRead(() => parseJson(doc.getTableDimensionsByPath(sectionIndex, paragraphIndex, tablePathJson)));
  if (!dimensions || !Number.isInteger(dimensions.cellCount)) return null;
  const table = {
    controlIndex: tablePathSteps.at(-1)?.controlIndex ?? 0,
    textOffset: null,
    rowCount: dimensions.rowCount,
    colCount: dimensions.colCount,
    cellCount: dimensions.cellCount,
    path: `${cellPara.path}/table[${tableOrdinal}]`,
    advancedPath: `${cellPara.advancedPath}/control[${tablePathSteps.at(-1)?.controlIndex ?? 0}]`,
    pathSteps: tablePathSteps,
    pathJson: tablePathJson,
    properties: null,
    cells: [],
  };
  table.cells = readTableCells(doc, sectionIndex, paragraphIndex, table, table.path, table.advancedPath, depthRemaining, nestedTablePaths);
  return table;
}

function inspectTree(doc) {
  const paragraphs = [];
  let bodyIndex = 1;
  const sectionCount = doc.getSectionCount();
  const nestedTablePaths = collectNestedTablePaths(doc);
  for (let sectionIndex = 0; sectionIndex < sectionCount; sectionIndex++) {
    const paragraphCount = doc.getParagraphCount(sectionIndex);
    for (let paragraphIndex = 0; paragraphIndex < paragraphCount; paragraphIndex++) {
      const charLength = doc.getParagraphLength(sectionIndex, paragraphIndex);
      const text = doc.getTextRange(sectionIndex, paragraphIndex, 0, charLength);
      const controlPositions = parseJson(doc.getControlTextPositions(sectionIndex, paragraphIndex), []);
      const tables = [];
      const footnotes = [];

      for (let controlIndex = 0; controlIndex < controlPositions.length; controlIndex++) {
        const dimensions = tryRead(() => parseJson(doc.getTableDimensions(sectionIndex, paragraphIndex, controlIndex)));
        if (dimensions && Number.isInteger(dimensions.cellCount)) {
          const tableOrdinal = tables.length + 1;
          const tablePath = `/body/p[${bodyIndex}]/table[${tableOrdinal}]`;
          const tableAdvancedPath = `/section[${sectionIndex}]/p[${paragraphIndex}]/control[${controlIndex}]`;
          const table = {
            controlIndex,
            textOffset: controlPositions[controlIndex],
            rowCount: dimensions.rowCount,
            colCount: dimensions.colCount,
            cellCount: dimensions.cellCount,
            path: tablePath,
            advancedPath: tableAdvancedPath,
            pathSteps: null,
            pathJson: null,
            properties: parseJson(tryRead(() => doc.getTableProperties(sectionIndex, paragraphIndex, controlIndex), null)),
            cells: [],
          };
          table.cells = readTableCells(doc, sectionIndex, paragraphIndex, table, tablePath, tableAdvancedPath, 8, nestedTablePaths);
          tables.push({
            ...table,
          });
          continue;
        }

        const footnote = tryRead(() => parseJson(doc.getFootnoteInfo(sectionIndex, paragraphIndex, controlIndex)));
        if (footnote && footnote.ok) {
          const texts = Array.isArray(footnote.texts) ? footnote.texts : [];
          footnotes.push({
            controlIndex,
            textOffset: controlPositions[controlIndex],
            number: footnote.number ?? footnotes.length + 1,
            paraCount: footnote.paraCount ?? texts.length,
            totalTextLen: footnote.totalTextLen ?? texts.join("").length,
            paragraphs: texts.map((value, index) => ({
              footnoteParagraphIndex: index,
              charLength: value.length,
              text: value,
            })),
          });
        }
      }

      paragraphs.push({
        bodyIndex,
        sectionIndex,
        paragraphIndex,
        charLength,
        text,
        charFormat: parseJson(tryRead(() => doc.getCharPropertiesAt(sectionIndex, paragraphIndex, 0), null)),
        paraFormat: parseJson(tryRead(() => doc.getParaPropertiesAt(sectionIndex, paragraphIndex), null)),
        controls: controlPositions.map((textOffset, controlIndex) => ({ controlIndex, textOffset })),
        tables,
        footnotes,
      });
      bodyIndex++;
    }
  }
  return { sectionCount, paragraphCount: bodyIndex - 1, paragraphs };
}

function rebuildParagraphs(doc, paragraphs) {
  const next = createBlank();
  const values = Array.isArray(paragraphs) && paragraphs.length > 0 ? paragraphs : [""];
  next.replaceText(0, 0, 0, next.getParagraphLength(0, 0), values[0] ?? "");
  for (let i = 1; i < values.length; i++) {
    const prev = i - 1;
    const prevLength = next.getParagraphLength(0, prev);
    next.splitParagraph(0, prev, prevLength);
    next.replaceText(0, i, 0, next.getParagraphLength(0, i), values[i] ?? "");
  }
  return next;
}

function applyOperation(doc, op) {
  switch (op.kind) {
    case "rebuildParagraphs":
      return rebuildParagraphs(doc, op.paragraphs);
    case "replaceText": {
      const sectionIndex = op.sectionIndex ?? 0;
      const paragraphIndex = op.paragraphIndex ?? 0;
      const start = op.start ?? 0;
      const length = op.length ?? doc.getParagraphLength(sectionIndex, paragraphIndex);
      doc.replaceText(sectionIndex, paragraphIndex, start, length, op.text ?? "");
      return doc;
    }
    case "insertText": {
      doc.insertText(op.sectionIndex ?? 0, op.paragraphIndex ?? 0, op.charOffset ?? 0, op.text ?? "");
      return doc;
    }
    case "deleteText": {
      doc.deleteText(op.sectionIndex ?? 0, op.paragraphIndex ?? 0, op.charOffset ?? 0, op.count ?? 0);
      return doc;
    }
    case "splitParagraph": {
      doc.splitParagraph(op.sectionIndex ?? 0, op.paragraphIndex ?? 0, op.charOffset ?? 0);
      return doc;
    }
    case "mergeParagraph": {
      doc.mergeParagraph(op.sectionIndex ?? 0, op.paragraphIndex ?? 0);
      return doc;
    }
    case "applyCharFormat": {
      const sectionIndex = op.sectionIndex ?? 0;
      const paragraphIndex = op.paragraphIndex ?? 0;
      const end = op.end ?? doc.getParagraphLength(sectionIndex, paragraphIndex);
      const props = normalizeCharFormatProps(doc, op.props);
      doc.applyCharFormat(sectionIndex, paragraphIndex, op.start ?? 0, end, JSON.stringify(props));
      return doc;
    }
    case "applyParaFormat": {
      doc.applyParaFormat(op.sectionIndex ?? 0, op.paragraphIndex ?? 0, JSON.stringify(op.props || {}));
      return doc;
    }
    case "createTable": {
      const sectionIndex = op.sectionIndex ?? 0;
      const paragraphIndex = op.paragraphIndex ?? 0;
      const charOffset = op.charOffset ?? doc.getParagraphLength(sectionIndex, paragraphIndex);
      doc.createTable(sectionIndex, paragraphIndex, charOffset, op.rows, op.cols);
      return doc;
    }
    case "replaceCellText": {
      const sectionIndex = op.sectionIndex ?? 0;
      const paragraphIndex = op.paragraphIndex ?? 0;
      const controlIndex = op.controlIndex ?? 0;
      const cellIndex = op.cellIndex ?? 0;
      const cellParagraphIndex = op.cellParagraphIndex ?? 0;
      const length = op.length ?? doc.getCellParagraphLength(sectionIndex, paragraphIndex, controlIndex, cellIndex, cellParagraphIndex);
      if (length > 0) doc.deleteTextInCell(sectionIndex, paragraphIndex, controlIndex, cellIndex, cellParagraphIndex, 0, length);
      doc.insertTextInCell(sectionIndex, paragraphIndex, controlIndex, cellIndex, cellParagraphIndex, 0, op.text ?? "");
      return doc;
    }
    case "replaceCellTextByPath": {
      const sectionIndex = op.sectionIndex ?? 0;
      const paragraphIndex = op.paragraphIndex ?? 0;
      const pathJson = op.pathJson ?? "[]";
      const length = op.length ?? doc.getCellParagraphLengthByPath(sectionIndex, paragraphIndex, pathJson);
      if (length > 0) doc.deleteTextInCellByPath(sectionIndex, paragraphIndex, pathJson, 0, length);
      doc.insertTextInCellByPath(sectionIndex, paragraphIndex, pathJson, 0, op.text ?? "");
      return doc;
    }
    case "pasteHtmlInCell": {
      const sectionIndex = op.sectionIndex ?? 0;
      const paragraphIndex = op.paragraphIndex ?? 0;
      const controlIndex = op.controlIndex ?? 0;
      const cellIndex = op.cellIndex ?? 0;
      const cellParagraphIndex = op.cellParagraphIndex ?? 0;
      const charOffset = op.charOffset ?? doc.getCellParagraphLength(sectionIndex, paragraphIndex, controlIndex, cellIndex, cellParagraphIndex);
      doc.pasteHtmlInCell(sectionIndex, paragraphIndex, controlIndex, cellIndex, cellParagraphIndex, charOffset, op.html ?? "");
      if (op.expectedRows && op.expectedCols) {
        const nestedPath = JSON.stringify([{ controlIndex, cellIndex, cellParaIndex: cellParagraphIndex }]);
        const dimensions = parseJson(doc.getTableDimensionsByPath(sectionIndex, paragraphIndex, nestedPath), {});
        if (dimensions.rowCount !== op.expectedRows || dimensions.colCount !== op.expectedCols) {
          throw new Error("unsupported_operation: rhwp pasteHtmlInCell did not create a nested table for this document.");
        }
      }
      return doc;
    }
    case "insertCellParagraph": {
      const sectionIndex = op.sectionIndex ?? 0;
      const paragraphIndex = op.paragraphIndex ?? 0;
      const controlIndex = op.controlIndex ?? 0;
      const cellIndex = op.cellIndex ?? 0;
      const cellParagraphIndex = op.cellParagraphIndex ?? 0;
      const length = doc.getCellParagraphLength(sectionIndex, paragraphIndex, controlIndex, cellIndex, cellParagraphIndex);
      doc.splitParagraphInCell(sectionIndex, paragraphIndex, controlIndex, cellIndex, cellParagraphIndex, length);
      if (op.text) doc.insertTextInCell(sectionIndex, paragraphIndex, controlIndex, cellIndex, cellParagraphIndex + 1, 0, op.text);
      return doc;
    }
    case "removeCellParagraph": {
      const sectionIndex = op.sectionIndex ?? 0;
      const paragraphIndex = op.paragraphIndex ?? 0;
      const controlIndex = op.controlIndex ?? 0;
      const cellIndex = op.cellIndex ?? 0;
      const cellParagraphIndex = op.cellParagraphIndex ?? 0;
      const count = doc.getCellParagraphCount(sectionIndex, paragraphIndex, controlIndex, cellIndex);
      if (count <= 1) {
        const length = doc.getCellParagraphLength(sectionIndex, paragraphIndex, controlIndex, cellIndex, cellParagraphIndex);
        if (length > 0) doc.deleteTextInCell(sectionIndex, paragraphIndex, controlIndex, cellIndex, cellParagraphIndex, 0, length);
      } else {
        doc.mergeParagraphInCell(sectionIndex, paragraphIndex, controlIndex, cellIndex, cellParagraphIndex);
      }
      return doc;
    }
    case "setCellProperties": {
      doc.setCellProperties(op.sectionIndex ?? 0, op.paragraphIndex ?? 0, op.controlIndex ?? 0, op.cellIndex ?? 0, JSON.stringify(op.props || {}));
      return doc;
    }
    case "applyCellCharFormat": {
      const sectionIndex = op.sectionIndex ?? 0;
      const paragraphIndex = op.paragraphIndex ?? 0;
      const controlIndex = op.controlIndex ?? 0;
      const cellIndex = op.cellIndex ?? 0;
      const cellParagraphIndex = op.cellParagraphIndex ?? 0;
      const end = op.end ?? doc.getCellParagraphLength(sectionIndex, paragraphIndex, controlIndex, cellIndex, cellParagraphIndex);
      const props = normalizeCharFormatProps(doc, op.props);
      doc.applyCharFormatInCell(sectionIndex, paragraphIndex, controlIndex, cellIndex, cellParagraphIndex, op.start ?? 0, end, JSON.stringify(props));
      return doc;
    }
    case "applyCellParaFormat": {
      doc.applyParaFormatInCell(op.sectionIndex ?? 0, op.paragraphIndex ?? 0, op.controlIndex ?? 0, op.cellIndex ?? 0, op.cellParagraphIndex ?? 0, JSON.stringify(op.props || {}));
      return doc;
    }
    case "insertFootnote": {
      const sectionIndex = op.sectionIndex ?? 0;
      const paragraphIndex = op.paragraphIndex ?? 0;
      const result = parseJson(doc.insertFootnote(sectionIndex, paragraphIndex, op.charOffset ?? doc.getParagraphLength(sectionIndex, paragraphIndex)), {});
      if (op.text) {
        doc.insertTextInFootnote(sectionIndex, paragraphIndex, result.controlIdx ?? result.controlIndex ?? 0, 0, 0, op.text);
      }
      return doc;
    }
    case "replaceFootnoteText": {
      const sectionIndex = op.sectionIndex ?? 0;
      const paragraphIndex = op.paragraphIndex ?? 0;
      const controlIndex = op.controlIndex ?? 0;
      const footnoteParagraphIndex = op.footnoteParagraphIndex ?? 0;
      const length = op.length ?? (op.currentTextLength ?? 0);
      if (length > 0) doc.deleteTextInFootnote(sectionIndex, paragraphIndex, controlIndex, footnoteParagraphIndex, 0, length);
      doc.insertTextInFootnote(sectionIndex, paragraphIndex, controlIndex, footnoteParagraphIndex, 0, op.text ?? "");
      return doc;
    }
    case "insertFootnoteParagraph": {
      const sectionIndex = op.sectionIndex ?? 0;
      const paragraphIndex = op.paragraphIndex ?? 0;
      const controlIndex = op.controlIndex ?? 0;
      const footnoteParagraphIndex = op.footnoteParagraphIndex ?? 0;
      const info = parseJson(doc.getFootnoteInfo(sectionIndex, paragraphIndex, controlIndex), { texts: [""] });
      const current = (info.texts || [""])[footnoteParagraphIndex] || "";
      doc.splitParagraphInFootnote(sectionIndex, paragraphIndex, controlIndex, footnoteParagraphIndex, current.length);
      if (op.text) doc.insertTextInFootnote(sectionIndex, paragraphIndex, controlIndex, footnoteParagraphIndex + 1, 0, op.text);
      return doc;
    }
    case "removeFootnoteParagraph": {
      const sectionIndex = op.sectionIndex ?? 0;
      const paragraphIndex = op.paragraphIndex ?? 0;
      const controlIndex = op.controlIndex ?? 0;
      const footnoteParagraphIndex = op.footnoteParagraphIndex ?? 0;
      const info = parseJson(doc.getFootnoteInfo(sectionIndex, paragraphIndex, controlIndex), { paraCount: 1, texts: [""] });
      if ((info.paraCount || 1) <= 1) {
        const current = (info.texts || [""])[footnoteParagraphIndex] || "";
        if (current.length > 0) doc.deleteTextInFootnote(sectionIndex, paragraphIndex, controlIndex, footnoteParagraphIndex, 0, current.length);
      } else {
        doc.mergeParagraphInFootnote(sectionIndex, paragraphIndex, controlIndex, footnoteParagraphIndex);
      }
      return doc;
    }
    default:
      throw new Error(`Unsupported rhwp bridge operation: ${op.kind}`);
  }
}

async function exportDocument(doc, request) {
  if (!request.outputPath) return null;
  const format = (request.outputFormat || "hwp").toLowerCase();
  const bytes = format === "hwpx" ? doc.exportHwpx() : doc.exportHwp();
  await fs.writeFile(request.outputPath, bytes);
  return { outputPath: request.outputPath, bytes: bytes.length, format };
}

function validation(doc) {
  const warningsJson = doc.getValidationWarnings();
  const warnings = warningsJson ? JSON.parse(warningsJson) : [];
  let exportVerify = null;
  try {
    const verifyJson = doc.exportHwpVerify();
    exportVerify = verifyJson ? JSON.parse(verifyJson) : null;
  } catch (error) {
    warnings.push({
      type: "export_verify_failed",
      message: error && error.message ? error.message : String(error),
    });
  }
  return { warnings, exportVerify };
}

async function main() {
  const request = JSON.parse(await readStdin());
  const wasm = await fs.readFile(path.join(here, "rhwp_bg.wasm"));
  await init({ module_or_path: wasm });

  let doc = await loadDocument(request);
  for (const op of request.operations || []) {
    doc = applyOperation(doc, op);
  }

  const result = {
    ok: true,
    paragraphs: request.inspect ? inspectParagraphs(doc) : undefined,
    tree: request.inspectTree ? inspectTree(doc) : undefined,
    validation: request.validate ? validation(doc) : undefined,
    export: await exportDocument(doc, request),
  };
  writeResponse(result);
}

main().catch(fail);
