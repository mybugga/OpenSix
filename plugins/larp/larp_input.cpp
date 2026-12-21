#include "larp_input.h"

#include <atomic>

namespace
{
constexpr ULONGLONG kRepeatDelay = 400;
constexpr ULONGLONG kRepeatEvery = 35;

HWND g_window;
std::atomic<void (*)(UINT, const std::wstring&, bool)> g_onKey;
std::atomic<bool> g_typing;

bool Down(int vk)
{
    return (GetAsyncKeyState(vk) & 0x8000) != 0;
}

// Keys that are only held with others, or are mouse buttons: they never fire on their own.
bool Ignored(UINT vk)
{
    return vk <= VK_XBUTTON2 || (vk >= VK_SHIFT && vk <= VK_MENU) || vk == VK_CAPITAL || (vk >= VK_LSHIFT && vk <= VK_RMENU) ||
        vk == VK_LWIN || vk == VK_RWIN;
}

// The text a key types with the modifiers held now, under the game window's keyboard layout (flag 4: a pending dead key
// is left as it is).
std::wstring TypedText(UINT vk)
{
    BYTE state[256] = {};
    for (int modifier : {VK_SHIFT, VK_LSHIFT, VK_RSHIFT, VK_CONTROL, VK_LCONTROL, VK_RCONTROL, VK_MENU, VK_LMENU, VK_RMENU})
        state[modifier] = Down(modifier) ? 0x80 : 0;
    state[VK_CAPITAL] = (GetKeyState(VK_CAPITAL) & 1) ? 1 : 0;
    state[vk] = 0x80;
    HKL layout = GetKeyboardLayout(GetWindowThreadProcessId(g_window, nullptr));
    wchar_t text[8];
    int length = ToUnicodeEx(vk, MapVirtualKeyExW(vk, MAPVK_VK_TO_VSC, layout), state, text, ARRAYSIZE(text), 4, layout);
    if (length <= 0 || text[0] < L' ' || text[0] == 0x7F)
        return {};
    return std::wstring(text, static_cast<size_t>(length));
}

DWORD WINAPI InputWorker(LPVOID)
{
    bool down[256] = {};
    ULONGLONG repeatAt[256] = {};
    for (;;)
    {
        Sleep(5);
        bool focused = GetForegroundWindow() == g_window;
        ULONGLONG now = GetTickCount64();
        auto onKey = g_onKey.load();
        for (UINT vk = 1; vk < 256; vk++)
        {
            if (Ignored(vk))
                continue;
            bool held = Down(vk);
            bool typing = g_typing.load();
            if (focused && onKey && held && !down[vk])
            {
                repeatAt[vk] = now + kRepeatDelay;
                onKey(vk, typing ? TypedText(vk) : std::wstring(), false);
            }
            else if (focused && onKey && held && typing && now >= repeatAt[vk])
            {
                repeatAt[vk] = now + kRepeatEvery;
                onKey(vk, TypedText(vk), true);
            }
            down[vk] = held;
        }
    }
}
} // namespace

bool StartInput(HWND window, std::wstring& problem)
{
    g_window = window;
    HANDLE thread = CreateThread(nullptr, 0, InputWorker, nullptr, 0, nullptr);
    if (!thread)
    {
        problem = L"the keyboard could not be watched (error " + std::to_wstring(GetLastError()) + L")";
        return false;
    }
    CloseHandle(thread);
    return true;
}

void SetKeyHandler(void (*onKey)(UINT vk, const std::wstring& text, bool repeat))
{
    g_onKey = onKey;
}

void SetTyping(bool typing)
{
    g_typing = typing;
}
