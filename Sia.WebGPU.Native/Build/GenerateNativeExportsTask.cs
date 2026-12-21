using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

using Microsoft.Build.Framework;

public sealed class GenerateNativeExportsTask : Microsoft.Build.Utilities.Task
{
    [Required]
    public string Header { get; set; }

    public string D3D12Header { get; set; }

    [Required]
    public string OutputDirectory { get; set; }

    public override bool Execute()
    {
        try {
            var exports = ReadWebgpuExports(Header);
            var source = RenderWebgpuExports(exports);
            if (!string.IsNullOrEmpty(D3D12Header)) {
                source += RenderD3D12Exports(D3D12Header, exports);
            }

            Directory.CreateDirectory(OutputDirectory);
            WriteIfChanged("Native.def", "EXPORTS\n" + string.Join("\n", exports) + "\n");
            WriteIfChanged("NativeExports.cpp", source);
            return true;
        }
        catch (Exception error) {
            Log.LogErrorFromException(error, true);
            return false;
        }
    }

    private static List<string> ReadWebgpuExports(string path)
    {
        var exports = Regex.Matches(File.ReadAllText(path), @"(?m)^WGPU_EXPORT[^;\r\n]*\b(wgpu[A-Z]\w*)\(")
            .Cast<Match>()
            .Select(match => match.Groups[1].Value)
            .ToList();
        if (exports.Count < 200) throw new InvalidDataException("Incomplete native C API.");
        return exports;
    }

    private static string RenderWebgpuExports(IEnumerable<string> exports)
    {
        var references = exports.Select(name => $"reinterpret_cast<void(*)()>(&{name}),");
        return $$"""
            #include <dawn/webgpu.h>
            extern "C" {
            void (*sia_webgpu_exports[])() = {
            {{string.Join("\n", references)}}
            };
            }

            """;
    }

    private static string RenderD3D12Exports(string path, List<string> exports)
    {
        var header = File.ReadAllText(path);
        var declarations = Regex.Matches(header,
            @"(?m)^[ \t]*SIA_WGPU_(?<operation>\w+)\((?<api>\w+)\)\s+" +
            @"(?<result>[\w *]+?)\s+(?<name>siaWgpu\w+)(?<parameters>\s*\([^;]*\));");
        if (declarations.Count == 0 || declarations.Count != Regex.Matches(header, @"\bsiaWgpu\w+\s*\(").Count) {
            throw new InvalidDataException($"Missing or invalid D3D12 export in {path}.");
        }

        var source = new StringBuilder();
        source.AppendLine();
        source.AppendLine("#define NOMINMAX");
        source.AppendLine("#define WIN32_LEAN_AND_MEAN");
        source.AppendLine("#include <dawn/native/D3D12Backend.h>");
        foreach (Match declaration in declarations) {
            var groups = declaration.Groups;
            var name = groups["name"].Value;
            var result = groups["result"].Value;
            var parameters = groups["parameters"].Value;
            var body = RenderD3D12Body(groups["operation"].Value, groups["api"].Value);

            exports.Add(name);
            source.AppendLine();
            source.AppendLine($"extern \"C\" {result} __cdecl {name}{parameters} {{");
            source.AppendLine(body);
            source.AppendLine("}");
        }
        return source.ToString();
    }

    private static string RenderD3D12Body(string operation, string api) =>
        operation switch {
            "BORROW_DEVICE" => $$"""
                    wgpu::AdapterInfo info;
                    if (wgpu::Device(device).GetAdapterInfo(&info) != wgpu::Status::Success ||
                        info.backendType != wgpu::BackendType::D3D12) {
                        return nullptr;
                    }
                    return dawn::native::d3d12::{{api}}(device).Get();
                """,
            "IMPORT_BUFFER" => $$"""
                    dawn::native::d3d12::{{api}} extension;
                    extension.resource = resource;

                    wgpu::SharedBufferMemoryDescriptor descriptor;
                    descriptor.nextInChain = &extension;
                    return wgpu::Device(device).ImportSharedBufferMemory(&descriptor).MoveToCHandle();
                """,
            _ => throw new InvalidDataException($"Unknown D3D12 operation '{operation}'."),
        };

    private void WriteIfChanged(string fileName, string contents)
    {
        var path = Path.Combine(OutputDirectory, fileName);
        if (File.Exists(path) && File.ReadAllText(path) == contents) return;
        File.WriteAllText(path, contents);
    }
}
