// Copyright 2025 OfficeCli (officecli.ai)
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using OfficeCli.Core;

namespace OfficeCli.Handlers.Hwp;

internal static class RhwpBridgeRunner
{
    public static void CreateBlank(string outputPath, string outputFormat)
    {
        var tempPath = SameDirectoryTempPath(outputPath);
        try
        {
            var request = new JsonObject
            {
                ["createBlank"] = true,
                ["outputPath"] = tempPath,
                ["outputFormat"] = outputFormat,
                ["validate"] = true,
            };
            _ = Run(request);
            AtomicReplace(tempPath, outputPath);
        }
        finally
        {
            TryDelete(tempPath);
        }
    }

    public static RhwpBridgeResponse Inspect(string inputPath)
        => Run(new JsonObject { ["inputPath"] = inputPath, ["inspect"] = true });

    public static RhwpBridgeResponse InspectTree(string inputPath)
        => Run(new JsonObject { ["inputPath"] = inputPath, ["inspectTree"] = true });

    public static RhwpBridgeResponse Validate(string inputPath)
        => Run(new JsonObject { ["inputPath"] = inputPath, ["validate"] = true });

    public static RhwpBridgeResponse Mutate(string inputPath, string outputFormat, IReadOnlyList<JsonObject> operations)
    {
        var tempPath = SameDirectoryTempPath(inputPath);
        try
        {
            var ops = new JsonArray();
            foreach (var operation in operations)
                ops.Add(operation.DeepClone());

            var request = new JsonObject
            {
                ["inputPath"] = inputPath,
                ["outputPath"] = tempPath,
                ["outputFormat"] = outputFormat,
                ["operations"] = ops,
                ["validate"] = true,
            };
            var response = Run(request);
            AtomicReplace(tempPath, inputPath);
            return response;
        }
        finally
        {
            TryDelete(tempPath);
        }
    }

    private static RhwpBridgeResponse Run(JsonObject request)
    {
        var bridgeDir = EnsureExtracted();
        var bridgePath = Path.Combine(bridgeDir, "officecli-rhwp-bridge.mjs");
        var input = request.ToJsonString();

        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = "node",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        process.StartInfo.ArgumentList.Add(bridgePath);

        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            throw new CliException("HWP/HWPX editing requires the bundled rhwp bridge runtime, but Node.js could not be started.")
            {
                Code = "unsupported_operation",
                Suggestion = "Install Node.js or use read-only HWP/HWPX view commands.",
                Help = ex.Message
            };
        }

        process.StandardInput.Write(input);
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();

        if (process.ExitCode != 0)
            throw BridgeException(stdout, stderr);

        var response = ParseResponse(stdout, stderr);

        if (response?.Ok != true)
            throw BridgeException(stdout, stderr);

        return response;
    }

    private static RhwpBridgeResponse ParseResponse(string stdout, string stderr)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(stdout);
        }
        catch (Exception ex)
        {
            throw new CliException("rhwp bridge returned invalid JSON.")
            {
                Code = "corrupt_file",
                Help = ex.Message + Environment.NewLine + stdout + Environment.NewLine + stderr
            };
        }

        var response = new RhwpBridgeResponse
        {
            Ok = root?["ok"]?.GetValue<bool>() == true,
        };

        if (root?["paragraphs"] is JsonArray paragraphs)
        {
            response.Paragraphs = [];
            foreach (var item in paragraphs)
            {
                if (item == null) continue;
                response.Paragraphs.Add(new RhwpBridgeParagraph
                {
                    SectionIndex = item["sectionIndex"]?.GetValue<int>() ?? 0,
                    ParagraphIndex = item["paragraphIndex"]?.GetValue<int>() ?? 0,
                    CharLength = item["charLength"]?.GetValue<int>() ?? 0,
                    Text = item["text"]?.GetValue<string>() ?? "",
                });
            }
        }

        if (root?["validation"] is JsonObject validation)
        {
            response.Validation = new RhwpBridgeValidation
            {
                Warnings = validation["warnings"]?.DeepClone() as JsonArray,
                ExportVerify = validation["exportVerify"]?.DeepClone() as JsonObject,
            };
        }

        response.Tree = root?["tree"]?.DeepClone() as JsonObject;

        return response;
    }

    private static CliException BridgeException(string stdout, string stderr)
    {
        string? message = null;
        try
        {
            var node = JsonNode.Parse(stdout);
            message = node?["error"]?.GetValue<string>();
        }
        catch
        {
            // fall through to raw streams
        }

        message = string.IsNullOrWhiteSpace(message)
            ? string.IsNullOrWhiteSpace(stderr) ? "rhwp bridge failed." : stderr.Trim()
            : message.Trim();

        return new CliException(message)
        {
            Code = message.Contains("password", StringComparison.OrdinalIgnoreCase)
                || message.Contains("encrypted", StringComparison.OrdinalIgnoreCase)
                || message.Contains("unsupported_operation", StringComparison.OrdinalIgnoreCase)
                    ? "unsupported_operation"
                    : "corrupt_file",
            Suggestion = "Verify the HWP/HWPX file can be opened and is not password-protected or corrupted."
        };
    }

    private static string EnsureExtracted()
    {
        var hash = Convert.ToHexString(SHA256.HashData(HwpResourceLoader.RhwpWasm))[..16].ToLowerInvariant();
        var dir = Path.Combine(Path.GetTempPath(), "officecli-rhwp-" + hash);
        Directory.CreateDirectory(dir);
        WriteIfChanged(Path.Combine(dir, "rhwp.js"), Encoding.UTF8.GetBytes(HwpResourceLoader.RhwpJavaScript));
        WriteIfChanged(Path.Combine(dir, "rhwp_bg.wasm"), HwpResourceLoader.RhwpWasm);
        WriteIfChanged(Path.Combine(dir, "officecli-rhwp-bridge.mjs"), Encoding.UTF8.GetBytes(HwpResourceLoader.RhwpBridgeJavaScript));
        return dir;
    }

    private static void WriteIfChanged(string path, byte[] bytes)
    {
        if (File.Exists(path))
        {
            var existing = File.ReadAllBytes(path);
            if (CryptographicOperations.FixedTimeEquals(SHA256.HashData(existing), SHA256.HashData(bytes)))
                return;
        }
        File.WriteAllBytes(path, bytes);
    }

    private static string SameDirectoryTempPath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
    }

    private static void AtomicReplace(string sourcePath, string destinationPath)
    {
        var fullDestination = Path.GetFullPath(destinationPath);
        if (!File.Exists(sourcePath))
            throw new CliException("rhwp bridge did not produce an output file.")
            {
                Code = "corrupt_file",
                Suggestion = "No changes were written to the original file."
            };
        File.Move(sourcePath, fullDestination, overwrite: true);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup only.
        }
    }
}

internal sealed class RhwpBridgeResponse
{
    public bool Ok { get; set; }
    public List<RhwpBridgeParagraph>? Paragraphs { get; set; }
    public JsonObject? Tree { get; set; }
    public RhwpBridgeValidation? Validation { get; set; }
}

internal sealed class RhwpBridgeParagraph
{
    public int SectionIndex { get; set; }
    public int ParagraphIndex { get; set; }
    public int CharLength { get; set; }
    public string Text { get; set; } = "";
}

internal sealed class RhwpBridgeValidation
{
    public JsonArray? Warnings { get; set; }
    public JsonObject? ExportVerify { get; set; }
}
