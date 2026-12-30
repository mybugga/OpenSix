#include "larp_input.h"

#include <intrin.h>

#include <atomic>
#include <vector>

#include "larp_console.h"

namespace
{
constexpr ULONGLONG kRepeatDelay = 400;
constexpr ULONGLONG kRepeatEvery = 35;
// A listener that didn't look for so long isn't told of a press any more.
constexpr ULONGLONG kOldPress = 1000;

// What all looks at one key found so far.
struct Key
{
    bool down;
    uint32_t presses;
    uint32_t repeats;
    ULONGLONG pressedAt;
};

// Who asks GetAsyncKeyState for keys, a plugin or larp's program, by where it is loaded.
struct Asker
{
    const BYTE* begin;
    const BYTE* end;
    KeyListener keys;
};

HWND g_window;
std::atomic<void (*)(UINT, const std::wstring&, bool)> g_onKey;
std::atomic<bool> g_typing;

SRWLOCK g_keyLock = SRWLOCK_INIT;
Key g_keys[256];
SRWLOCK g_askersLock = SRWLOCK_INIT;
std::vector<Asker*>* g_askers;
KeyListener g_otherKeys;

class KeyLock
{
public:
    KeyLock() { AcquireSRWLockExclusive(&g_keyLock); }
    ~KeyLock() { ReleaseSRWLockExclusive(&g_keyLock); }
    KeyLock(const KeyLock&) = delete;
    KeyLock& operator=(const KeyLock&) = delete;
};

// Looks at a key, under g_keyLock. The low bit says that it was pressed since anybody's last look. A held key's repeats
// set it as well, so it is a press only for a key that was up.
const Key& LookAt(int vk)
{
    SHORT state = GetAsyncKeyState(vk);
    bool down = (state & 0x8000) != 0;
    Key& key = g_keys[vk];
    bool pressed = !key.down && (down || (state & 1)), repeated = key.down && down && (state & 1);
    if ((pressed || repeated) && GameFocused() && !ConsoleHasKeys())
    {
        key.presses += pressed;
        key.repeats += repeated;
        if (pressed)
            key.pressedAt = GetTickCount64();
    }
    key.down = down;
    return key;
}

bool IsKey(int vk)
{
    return vk >= 0 && vk < static_cast<int>(ARRAYSIZE(g_keys));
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
        state[modifier] = KeyDown(modifier) ? 0x80 : 0;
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
            bool held = KeyDown(vk);
            if (Ignored(vk))
                continue;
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

// GetAsyncKeyState for the askers: Windows' answer, except that the low bit (pressed since the last call) is each asker's
// own, whoever else looked at the key meanwhile. As with Windows, a held key's repeats set it too.
SHORT WINAPI AnswerKeyState(int vk)
{
    auto caller = static_cast<const BYTE*>(_ReturnAddress());
    KeyListener* keys = &g_otherKeys;
    AcquireSRWLockShared(&g_askersLock);
    for (Asker* asker : *g_askers)
        if (caller >= asker->begin && caller < asker->end)
            keys = &asker->keys;
    ReleaseSRWLockShared(&g_askersLock);
    KeyLook key = keys->Look(vk);
    return static_cast<SHORT>((key.down ? 0x8000 : 0) | (key.pressed || key.repeated ? 1 : 0));
}

// Puts AnswerKeyState in the place of the GetAsyncKeyState a module imports. Returns the module's size, or 0 when there
// was nothing to replace. A plugin that hides itself can have wiped the headers this reads.
DWORD ReplaceKeyState(BYTE* base)
{
    DWORD size = 0;
    __try
    {
        auto nt = reinterpret_cast<IMAGE_NT_HEADERS*>(base + reinterpret_cast<IMAGE_DOS_HEADER*>(base)->e_lfanew);
        auto& directory = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
        if (nt->Signature != IMAGE_NT_SIGNATURE || !directory.VirtualAddress)
            return 0;
        FARPROC windows = GetProcAddress(GetModuleHandleW(L"user32.dll"), "GetAsyncKeyState");
        for (auto import = reinterpret_cast<IMAGE_IMPORT_DESCRIPTOR*>(base + directory.VirtualAddress); import->Name; import++)
            for (auto slot = reinterpret_cast<FARPROC*>(base + import->FirstThunk); *slot; slot++)
            {
                DWORD protection;
                if (*slot != windows || !VirtualProtect(slot, sizeof(*slot), PAGE_READWRITE, &protection))
                    continue;
                *slot = reinterpret_cast<FARPROC>(&AnswerKeyState);
                VirtualProtect(slot, sizeof(*slot), protection, &protection);
                size = nt->OptionalHeader.SizeOfImage;
            }
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
    return size;
}
} // namespace

bool KeyDown(int vk)
{
    KeyLock lock;
    return IsKey(vk) && LookAt(vk).down;
}

bool GameFocused()
{
    DWORD process = 0;
    HWND focus = GetForegroundWindow();
    return focus && GetWindowThreadProcessId(focus, &process) && process == GetCurrentProcessId();
}

KeyLook KeyListener::Look(int vk)
{
    if (!IsKey(vk))
        return {};
    KeyLock lock;
    const Key& key = LookAt(vk);
    bool pressed = key.presses != m_presses[vk] && GetTickCount64() - key.pressedAt < kOldPress;
    bool repeated = key.down && key.repeats != m_repeats[vk];
    m_presses[vk] = key.presses;
    m_repeats[vk] = key.repeats;
    return {key.down, pressed, repeated};
}

void KeyListener::Forget()
{
    KeyLock lock;
    for (size_t i = 0; i < ARRAYSIZE(g_keys); i++)
    {
        m_presses[i] = g_keys[i].presses;
        m_repeats[i] = g_keys[i].repeats;
    }
}

void AnswerForKeys(HMODULE module)
{
    AcquireSRWLockExclusive(&g_askersLock);
    if (!g_askers)
        g_askers = new std::vector<Asker*>();
    auto base = reinterpret_cast<BYTE*>(module);
    if (DWORD size = ReplaceKeyState(base))
    {
        auto* added = new Asker{base, base + size};
        added->keys.Forget();
        // A plugin that was loaded there before is gone.
        std::erase_if(*g_askers, [&](Asker* old) { return old->begin < added->end && added->begin < old->end; });
        g_askers->push_back(added);
    }
    ReleaseSRWLockExclusive(&g_askersLock);
}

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
