using System.Reflection;
using System.Runtime.InteropServices;

using ClangSharp.Interop;
using Microsoft.CodeAnalysis;

namespace Sia.Vulkan.Generators;

internal static class ClangParser
{
    internal static IncrementalValueProvider<string> PackageRoot(IncrementalGeneratorInitializationContext context)
        => context.AnalyzerConfigOptionsProvider.Select(static (options, _) =>
            options.GlobalOptions.TryGetValue("build_property.NuGetPackageRoot", out var path) ? path : "");

    internal static TResult Parse<TResult>(
        string fileName,
        string source,
        string[] arguments,
        Func<CXTranslationUnit, TResult> read,
        IReadOnlyDictionary<string, string>? headers = null,
        CXTranslationUnit_Flags flags = CXTranslationUnit_Flags.CXTranslationUnit_None)
    {
        using var index = CXIndex.Create(excludeDeclarationsFromPch: false, displayDiagnostics: false);
        var files = new CXUnsavedFile[1 + (headers?.Count ?? 0)];
        var count = 0;
        try {
            files[0] = CXUnsavedFile.Create(fileName, source);
            count = 1;
            if (headers != null) {
                foreach (var header in headers) {
                    files[count] = CXUnsavedFile.Create(header.Key, header.Value);
                    count++;
                }
            }

            using var unit = CXTranslationUnit.Parse(index, fileName, arguments, files, flags);
            using var diagnostics = unit.DiagnosticSet;
            foreach (var diagnostic in diagnostics) {
                if (diagnostic.Severity < CXDiagnosticSeverity.CXDiagnostic_Error) continue;
                using var message = diagnostic.Format(CXDiagnostic.DefaultDisplayOptions);
                throw new InvalidDataException(message.CString);
            }
            return read(unit);
        }
        finally {
            for (var i = 0; i < count; i++) files[i].Dispose();
        }
    }

    internal static string GetSpelling(this CXCursor cursor)
    {
        using var spelling = cursor.Spelling;
        return spelling.CString;
    }

    internal static string GetSpelling(this CXType type)
    {
        using var spelling = type.Spelling;
        return spelling.CString;
    }

    internal static unsafe IReadOnlyList<CXCursor> Children(this CXCursor cursor)
    {
        var children = new List<CXCursor>();
        var handle = GCHandle.Alloc(children);
        try {
            cursor.VisitChildren(VisitChild, new CXClientData(GCHandle.ToIntPtr(handle)));
            return children;
        }
        finally {
            handle.Free();
        }
    }

    private static unsafe CXChildVisitResult VisitChild(CXCursor child, CXCursor parent, void* data)
    {
        var children = (List<CXCursor>)GCHandle.FromIntPtr(new IntPtr(data)).Target!;
        children.Add(child);
        return CXChildVisitResult.CXChildVisit_Continue;
    }

    // Load native libraries for the compiler host, regardless of the application's target RID.
    private static readonly Type? s_NativeLibrary = typeof(Marshal).Assembly.GetType("System.Runtime.InteropServices.NativeLibrary");
    private static Libraries? s_Libraries;

    internal static void Initialize(string root)
    {
        var interop = typeof(CXIndex).Assembly;
        lock (interop) {
            if (s_Libraries != null) return;
            var runtime = new Libraries(root);
            if (s_NativeLibrary == null) {
                // Visual Studio's .NET Framework host resolves previously loaded DLLs by name.
                _ = runtime._clang.Value;
                _ = runtime._clangSharp.Value;
            }
            else {
                // NativeLibrary is available on .NET Core, outside the netstandard2.0 API surface.
                var set = s_NativeLibrary.GetMethod("SetDllImportResolver")!;
                var resolver = Delegate.CreateDelegate(set.GetParameters()[1].ParameterType, runtime,
                    typeof(Libraries).GetMethod(nameof(Libraries.Resolve))!);
                try {
                    set.Invoke(null, new object[] { interop, resolver });
                }
                catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException) {
                    // Another generator in the same Roslyn host already registered this shared interop assembly.
                }
            }
            s_Libraries = runtime;
        }
    }

    private sealed class Libraries
    {
        internal readonly Lazy<IntPtr> _clang;
        internal readonly Lazy<IntPtr> _clangSharp;

        internal Libraries(string root)
        {
            if (string.IsNullOrWhiteSpace(root) || !Path.IsPathRooted(root))
                throw new InvalidOperationException("Expose NuGetPackageRoot to the binding generator.");

            var (os, extension) = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ("win", ".dll")
                : RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? ("linux", ".so")
                : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? ("osx", ".dylib")
                : throw new PlatformNotSupportedException(RuntimeInformation.OSDescription);
            var rid = os + "-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
            var version = typeof(ClangParser).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(attribute => attribute.Key == "ClangRuntimeVersion").Value;
            _clang = Library("libclang");
            _clangSharp = Library("libClangSharp");

            Lazy<IntPtr> Library(string name)
            {
                var path = Path.Combine(root, $"{name.ToLowerInvariant()}.runtime.{rid}", version,
                    "runtimes", rid, "native", name + extension);
                return new Lazy<IntPtr>(() => Load(path));
            }
        }

        public IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
            => name switch {
                "libclang" => _clang.Value,
                "libClangSharp" => _clangSharp.Value,
                _ => IntPtr.Zero
            };
    }

    private static IntPtr Load(string path)
    {
        if (s_NativeLibrary != null) {
            var load = (Func<string, IntPtr>)s_NativeLibrary.GetMethod("Load", new[] { typeof(string) })!
                .CreateDelegate(typeof(Func<string, IntPtr>));
            return load(path);
        }
        var handle = LoadLibraryExW(path, IntPtr.Zero, 0x1100);
        return handle != IntPtr.Zero ? handle : throw new DllNotFoundException(path);
    }

    [DllImport("kernel32", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibraryExW(string file, IntPtr reserved, uint flags);
}
