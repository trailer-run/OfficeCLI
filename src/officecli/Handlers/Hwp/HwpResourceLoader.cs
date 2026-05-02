// Copyright 2025 OfficeCli (officecli.ai)
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text;

namespace OfficeCli.Handlers.Hwp;

internal static class HwpResourceLoader
{
    private const string Prefix = "OfficeCli.Resources.rhwp.";

    public static string RhwpJavaScript => LoadText("rhwp.js");
    public static byte[] RhwpWasm => LoadBytes("rhwp_bg.wasm");
    public static string RhwpBridgeJavaScript => LoadText("officecli-rhwp-bridge.mjs");
    public static string License => LoadText("LICENSE");
    public static string Manifest => LoadText("manifest.json");

    private static string LoadText(string name) => Encoding.UTF8.GetString(LoadBytes(name));

    private static byte[] LoadBytes(string name)
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resourceName = Prefix + name;
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded rhwp resource not found: {resourceName}");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }
}
