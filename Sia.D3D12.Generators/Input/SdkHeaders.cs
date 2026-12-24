namespace Sia.D3D12.Generators;

internal static class SdkHeaders
{
    internal static HeaderSet Parse(Selection selection, string directory, Dictionary<string, string> headers)
    {
        // Use the Windows x86 ABI so Clang keeps __stdcall distinct from cdecl.
        // Generated pointers stay native-sized and COM slots are indices, never byte offsets.
        foreach (var name in new[] { "rpc.h", "rpcndr.h", "oaidl.h", "ocidl.h", "wtypes.h", "winapifamily.h" })
            headers.Add(Path.Combine(directory, name), "\n");
        return ClangParser.Parse(Path.Combine(directory, "Bindings.c"), k_Source,
            ["-x", "c", "-std=c11", "-target", "i686-pc-windows-msvc", "-nostdinc", "-I", directory],
            unit => new HeaderReader(selection, unit.Cursor).Read(), headers);
    }

    // Supply the Win32 primitives needed by the SDK headers without relying on a host Windows installation.
    // Keep GUID arguments in the AST and let the preprocessor select the C vtables.
    private const string k_Source = """
        #define CINTERFACE
        #define COM_NO_WINDOWS_H
        #define D3D12_IGNORE_SDK_LAYERS
        #define __RPCNDR_H_VERSION__ 501
        #define WINAPI_FAMILY_PARTITION(...) 1
        #define EXTERN_C extern
        #define interface struct
        #define BEGIN_INTERFACE
        #define END_INTERFACE
        #define CONST_VTBL const
        #define STDMETHODCALLTYPE __stdcall
        #define WINAPI __stdcall
        #define DEFINE_GUID(name, ...) static const unsigned long Sia_##name[] = { __VA_ARGS__ }
        #define DEFINE_ENUM_FLAG_OPERATORS(...)
        #include "sal.h"
        #define DECLARE_HANDLE(name) typedef HANDLE name
        #define DECLARE_INTERFACE(name) struct name
        #define STDMETHOD(name) HRESULT (STDMETHODCALLTYPE *name)
        #define THIS_ INTERFACE *This,
        #define PURE
        #define __RPC__deref_out_opt
        #define __RPC_STUB __stdcall
        #define __RPC__deref_out
        #define __RPC__in
        #define __RPC__in_opt
        #define __RPC__out
        #define __RPC__inout
        #define __RPC_unique_pointer

        typedef void IRpcStubBuffer, IRpcChannelBuffer, *PRPC_MESSAGE;
        typedef void *HDC;
        typedef const void *LPCVOID;
        typedef signed char INT8;
        typedef __INTPTR_TYPE__ LONG_PTR;
        typedef struct SECURITY_ATTRIBUTES SECURITY_ATTRIBUTES;
        typedef unsigned short wchar_t;
        typedef void *RPC_IF_HANDLE, *HANDLE, *HWND, *HMODULE, *LPVOID;
        typedef unsigned char BYTE, UINT8;
        typedef unsigned short UINT16, WCHAR;
        typedef unsigned int UINT, UINT32;
        typedef unsigned long DWORD, ULONG;
        typedef signed int INT, INT32, BOOL;
        typedef signed long LONG, HRESULT;
        typedef unsigned long long UINT64;
        typedef signed long long INT64;
        typedef float FLOAT;
        typedef __SIZE_TYPE__ SIZE_T;
        typedef const char *LPCSTR;
        typedef const WCHAR *LPCWSTR;
        typedef struct { DWORD Data1; UINT16 Data2, Data3; BYTE Data4[8]; } GUID, IID, UUID;
        typedef const IID *REFIID;
        typedef const GUID *REFGUID, *REFCLSID;
        typedef struct D3D12_RECT { LONG left, top, right, bottom; } RECT;
        typedef struct { LONG x, y; } POINT;
        typedef struct { DWORD LowPart; LONG HighPart; } LUID;
        typedef struct { long long QuadPart; } LARGE_INTEGER;

        #include "Unknwn.h"
        #include "dxgi1_4.h"
        #include "d3d12.h"
        enum SiaSdk { SiaSdkVersion = D3D12_SDK_VERSION };
        """;
}
