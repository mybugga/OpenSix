/*
 * Stand-in for the Xbox GDK's xmem.dll, so that a GTA VI install's own Bink2Scarlett.dll (the Xbox build of RAD's
 * Bink 2 library) loads on Windows: it imports only XMemAlloc and XMemFree from xmem.dll, besides standard Windows
 * API sets. The memory comes from VirtualAlloc (64 KB aligned, zeroed); the attributes are ignored.
 *
 * Built without the C runtime by plugins/CMakeLists.txt (target xmem, MSVC), or with LLVM clang:
 *   clang -shared -O2 -nostdlib -fuse-ld=lld -Wl,/entry:DllMain -o xmem.dll xmem.c "<Windows SDK>\um\x64\kernel32.Lib"
 * The result lands in artifacts/native. OpenSix embeds it (OpenSix.Core.csproj) and writes it next to its other
 * native helpers at run time.
 */
typedef unsigned long long u64;
__declspec(dllimport) void* __stdcall VirtualAlloc(void* address, u64 size, unsigned long type, unsigned long protect);
__declspec(dllimport) int __stdcall VirtualFree(void* address, u64 size, unsigned long type);

__declspec(dllexport) void* XMemAlloc(u64 size, u64 attributes)
{
    (void)attributes;
    return VirtualAlloc(0, size ? size : 1, 0x3000 /* MEM_COMMIT | MEM_RESERVE */, 0x04 /* PAGE_READWRITE */);
}

__declspec(dllexport) void XMemFree(void* p, u64 attributes)
{
    (void)attributes;
    if (p)
        VirtualFree(p, 0, 0x8000 /* MEM_RELEASE */);
}

int __stdcall DllMain(void* instance, unsigned long reason, void* reserved)
{
    return 1;
}
