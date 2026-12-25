// Another mod for script_test: it hooks a native on top of the plugin's own hook, and calls it from its own code.
#include <windows.h>

using Handler = void (*)(void* context);

namespace
{
Handler g_before;
bool g_asksItself;
volatile int g_after;

// Neither may end in a jump to what it calls: a mod's own function would be missing on the way then.
__declspec(noinline) void Ask(void* context)
{
    g_before(context);
    g_after = g_after + 1;
}

void OnTop(void* context)
{
    if (g_asksItself)
        Ask(context);
    else
        g_before(context);
    g_after = g_after + 1;
}

DWORD WINAPI Thread(void* context)
{
    OnTop(context);
    return 0;
}
} // namespace

extern "C" __declspec(dllexport) void HookOnTop(Handler* native)
{
    g_before = *native;
    *native = OnTop;
}

extern "C" __declspec(dllexport) void AskItself(bool asks)
{
    g_asksItself = asks;
}

extern "C" __declspec(dllexport) void AskFromOwnThread(void* context)
{
    HANDLE thread = CreateThread(nullptr, 0, Thread, context, 0, nullptr);
    WaitForSingleObject(thread, INFINITE);
    CloseHandle(thread);
}
