using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace Sia.Vulkan.Generators;

[DataContract]
internal sealed class HeaderInputs
{
    [DataMember(IsRequired = true)] public string Version { get; set; } = "";
    [DataMember(IsRequired = true)] public string[] Extensions { get; set; } = [];

    private const string k_Prelude = """
        #define VK_NO_STDINT_H
        #define VK_NO_STDDEF_H
        typedef __SIZE_TYPE__ size_t;
        typedef __INT32_TYPE__ int32_t;
        typedef __INT64_TYPE__ int64_t;
        typedef __UINT8_TYPE__ uint8_t;
        typedef __UINT16_TYPE__ uint16_t;
        typedef __UINT32_TYPE__ uint32_t;
        typedef __UINT64_TYPE__ uint64_t;
        typedef void* HWND;
        typedef void* HINSTANCE;
        typedef struct _XDisplay Display;
        typedef __SIZE_TYPE__ Window;
        typedef __SIZE_TYPE__ VisualID;
        struct wl_display;
        struct wl_surface;
        """;

    internal static string Compose(Dictionary<string, string?> files, bool win32)
    {
        string Require(string name) => files.TryGetValue(name, out var text) && !string.IsNullOrEmpty(text)
            ? text!.Replace("\r\n", "\n") : throw new InvalidDataException($"Missing Vulkan input {name}.");

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Require("Bindings.json")));
        var input = new DataContractJsonSerializer(typeof(HeaderInputs)).ReadObject(stream) as HeaderInputs;
        if (input?.Extensions == null || !System.Version.TryParse(input.Version, out var version) ||
            version.Major != 1 || version.Minor != 4 || version.Build < 0)
            throw new InvalidDataException("Expected a Vulkan 1.4 version and extension list in Bindings.json.");

        var source = new StringBuilder(k_Prelude).AppendLine();
        var core = Require("vulkan_core.h");
        foreach (var name in Enumerable.Range(0, version.Minor + 1).Select(i => $"VK_VERSION_1_{i}").Concat(input.Extensions))
            AppendSection(core, name);
        if (win32) AppendSection(Require("vulkan_win32.h"), "VK_KHR_win32_surface");
        AppendSection(Require("vulkan_xlib.h"), "VK_KHR_xlib_surface");
        AppendSection(Require("vulkan_wayland.h"), "VK_KHR_wayland_surface");
        source.AppendLine($"#if VK_HEADER_VERSION != {version.Build}")
            .AppendLine("#error Vulkan header version does not match Bindings.json")
            .AppendLine("#endif");
        return source.Replace("#include \"vk_platform.h\"", Require("vk_platform.h")).ToString();

        // Khronos generates a guard for each feature. Isolate those blocks before Clang
        // runs so unrelated extensions do not require platform SDKs or codec headers.
        void AppendSection(string header, string name)
        {
            const string marker = " is a preprocessor guard.";
            var guard = "// " + name + marker;
            var start = header.IndexOf(guard, StringComparison.Ordinal);
            if (start < 0 || !name.StartsWith("VK_", StringComparison.Ordinal) ||
                name.Any(c => c != '_' && !char.IsLetterOrDigit(c)))
                throw new InvalidDataException($"Unknown Vulkan header section: {name}");
            var next = header.IndexOf(marker, start + guard.Length, StringComparison.Ordinal);
            var end = next < 0 ? header.LastIndexOf("#ifdef __cplusplus", StringComparison.Ordinal)
                : header.LastIndexOf('\n', next);
            if (end < start) end = header.Length;
            source.AppendLine($"#line 1 \"{name}\"").Append(header, start, end - start).AppendLine();
        }
    }
}
