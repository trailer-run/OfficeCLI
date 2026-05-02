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
    case "createTable": {
      const sectionIndex = op.sectionIndex ?? 0;
      const paragraphIndex = op.paragraphIndex ?? 0;
      const charOffset = op.charOffset ?? doc.getParagraphLength(sectionIndex, paragraphIndex);
      doc.createTable(sectionIndex, paragraphIndex, charOffset, op.rows, op.cols);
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
    validation: request.validate ? validation(doc) : undefined,
    export: await exportDocument(doc, request),
  };
  writeResponse(result);
}

main().catch(fail);
