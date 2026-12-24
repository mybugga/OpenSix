// ScriptHookVI's menu bridge (see larp_shv_ui.h), as ScriptHookVI 1.0 gives it: every frame each UI callback is
// handed a draw API and the input, in the frame's pixels. Here the callbacks run when the overlay asks whether we want
// to draw (render thread): what they draw is recorded and then painted with the overlay's Direct2D in its turn, under
// the console. A frame they draw nothing on is left alone. Text is Segoe UI semibold, as ScriptHookVI's; the icons are
// ScriptHookVI's own shapes, drawn once with GDI into a mask the overlay tints.
//
// Input is polled, as larp leaves no window messages: the toggle keys (Insert, numpad *, or the key the menu asks for;
// ScriptHookVI's F4 and F8 are NENYOD's and VODKA's here), and while the menu is open the mouse, arrows (repeating),
// Enter/Space, Backspace/Esc, Tab, Shift and Page Up/Down. The mouse wheel comes from a low-level mouse hook that is in
// only while the menu is open. While the menu is open we draw a pointer of our own, as the game shows none. A callback
// that faults is dropped and logged; the game carries on.
#include "larp_shv_ui.h"

#include <atomic>
#include <cmath>
#include <string>
#include <vector>

#include "larp_asi.h"
#include "larp_overlay.h"

namespace
{
constexpr float kIconCell = 32;

enum class Op
{
    Fill,
    Outline,
    Text,
    Clip,
    Unclip,
    Icon,
    Line,
};

struct Command
{
    Op op;
    float x, y, width, height, size, thickness;
    uint32_t color;
    std::wstring text;
};

struct Callback
{
    NodFrameCallback callback;
    void* user;
};

struct Repeat
{
    bool down;
    ULONGLONG next;
};

SRWLOCK g_lock = SRWLOCK_INIT;
std::vector<Callback>* g_callbacks;
std::atomic<int> g_inCallbacks;
std::atomic<bool> g_painting;

// Render thread only.
std::vector<Command>* g_commands;
int g_icons = -1;
bool g_toggleWasDown, g_acceptWasDown, g_backWasDown, g_tabPrevWasDown, g_tabNextWasDown, g_mouseWasDown;
Repeat g_up, g_down, g_left, g_right;
POINT g_lastCursor;
bool g_pointer;
float g_mouseX, g_mouseY;
LARGE_INTEGER g_lastPoll;

std::atomic<int> g_menuMode;
std::atomic<uint32_t> g_toggleVk;
std::atomic<int> g_wheel;
std::atomic<DWORD> g_wheelThread;
std::atomic<float> g_paintMs;
char g_configDir[MAX_PATH];

uint32_t Argb(NodColor color)
{
    auto channel = [](float value) { return static_cast<uint32_t>((value < 0 ? 0 : value > 1 ? 1 : value) * 255.0f + 0.5f); };
    return channel(color.a) << 24 | channel(color.r) << 16 | channel(color.g) << 8 | channel(color.b);
}

std::wstring Wide(const char* text)
{
    int length = text ? MultiByteToWideChar(CP_UTF8, 0, text, -1, nullptr, 0) : 0;
    if (length <= 1)
        return {};
    std::wstring wide(length - 1, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, text, -1, wide.data(), length);
    return wide;
}

TextStyle Style(float size)
{
    return {false, size, true};
}

void Record(Command command)
{
    g_commands->push_back(std::move(command));
}

void ApiFillRect(void*, float x, float y, float w, float h, NodColor color, float rounding)
{
    if (w > 0 && h > 0)
        Record({Op::Fill, x, y, w, h, rounding, 0, Argb(color)});
}

void ApiStrokeRect(void*, float x, float y, float w, float h, NodColor color, float thickness, float rounding)
{
    if (w > 0 && h > 0 && thickness > 0)
        Record({Op::Outline, x, y, w, h, rounding, thickness, Argb(color)});
}

void ApiDrawText(void*, float x, float y, float sizePx, NodColor color, const char* text)
{
    if (text && *text && color.a > 0.001f)
        Record({Op::Text, x, y, 0, 0, sizePx, 0, Argb(color), Wide(text)});
}

float ApiMeasureText(void*, float sizePx, const char* text)
{
    return text && *text ? TextWidth(Wide(text), Style(sizePx)) : 0;
}

void ApiPushClip(void*, float x, float y, float w, float h)
{
    Record({Op::Clip, x, y, w, h});
}

void ApiPopClip(void*)
{
    Record({Op::Unclip});
}

void ApiDrawIcon(void*, NodSprite sprite, float x, float y, float sizePx, NodColor color)
{
    if (sprite.iconId > NOD_ICON_NONE && sprite.iconId < NOD_ICON_COUNT && sizePx > 0)
        Record({Op::Icon, std::floor(x + 0.5f), std::floor(y + 0.5f), sizePx, sizePx, static_cast<float>(sprite.iconId), 0, Argb(color)});
}

void ApiDrawLine(void*, float x0, float y0, float x1, float y1, float thickness, NodColor color)
{
    if (thickness > 0 && color.a > 0.001f)
        Record({Op::Line, x0, y0, x1, y1, 0, thickness, Argb(color)});
}

const NodDrawApi kDrawApi = {nullptr, &ApiFillRect, &ApiStrokeRect, &ApiDrawText, &ApiMeasureText, &ApiPushClip, &ApiPopClip,
    &ApiDrawIcon, &ApiDrawLine};

// ScriptHookVI's icons, white on black in 32-pixel cells (cell n is icon n), as coverage.
std::vector<uint8_t> BakeIcons(int& width, int& height)
{
    width = static_cast<int>(kIconCell) * NOD_ICON_COUNT;
    height = static_cast<int>(kIconCell);
    BITMAPINFO info = {};
    info.bmiHeader = {sizeof(BITMAPINFOHEADER), width, -height, 1, 32, BI_RGB};
    void* bits = nullptr;
    HDC dc = CreateCompatibleDC(nullptr);
    HBITMAP bitmap = CreateDIBSection(dc, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
    std::vector<uint8_t> coverage(size_t(width) * height);
    if (!dc || !bitmap)
    {
        if (dc)
            DeleteDC(dc);
        return coverage;
    }
    HGDIOBJ oldBitmap = SelectObject(dc, bitmap);
    HBRUSH white = CreateSolidBrush(RGB(255, 255, 255));
    HBRUSH black = CreateSolidBrush(RGB(0, 0, 0));
    HPEN outline = CreatePen(PS_SOLID, 2, RGB(255, 255, 255));
    HGDIOBJ oldBrush = SelectObject(dc, white);
    HGDIOBJ oldPen = SelectObject(dc, GetStockObject(NULL_PEN));
    for (int id = 1; id < NOD_ICON_COUNT; id++)
    {
        int ox = id * static_cast<int>(kIconCell), oy = 0;
        SelectObject(dc, white);
        SelectObject(dc, GetStockObject(NULL_PEN));
        auto pt = [&](int dx, int dy) { return POINT{ox + dx, oy + dy}; };
        auto outlined = [&] {
            SelectObject(dc, outline);
            SelectObject(dc, GetStockObject(NULL_BRUSH));
        };
        switch (id)
        {
        case NOD_ICON_HEART:
        {
            Ellipse(dc, ox + 4, oy + 6, ox + 17, oy + 19);
            Ellipse(dc, ox + 15, oy + 6, ox + 28, oy + 19);
            POINT tri[] = {pt(5, 14), pt(27, 14), pt(16, 28)};
            Polygon(dc, tri, 3);
            break;
        }
        case NOD_ICON_WAYPOINT:
        {
            Ellipse(dc, ox + 7, oy + 3, ox + 25, oy + 21);
            POINT tip[] = {pt(8, 15), pt(24, 15), pt(16, 30)};
            Polygon(dc, tip, 3);
            SelectObject(dc, black);
            Ellipse(dc, ox + 12, oy + 8, ox + 20, oy + 16);
            break;
        }
        case NOD_ICON_GUN:
        {
            POINT body[] = {pt(4, 9), pt(27, 9), pt(27, 14), pt(29, 14), pt(29, 16), pt(16, 16), pt(13, 27), pt(6, 27), pt(9, 16), pt(4, 15)};
            Polygon(dc, body, 10);
            outlined();
            Rectangle(dc, ox + 13, oy + 15, ox + 20, oy + 21);
            break;
        }
        case NOD_ICON_CAR:
        {
            POINT cabin[] = {pt(8, 14), pt(11, 8), pt(21, 8), pt(24, 14)};
            Polygon(dc, cabin, 4);
            RoundRect(dc, ox + 4, oy + 13, ox + 28, oy + 22, 4, 4);
            Ellipse(dc, ox + 6, oy + 19, ox + 13, oy + 26);
            Ellipse(dc, ox + 19, oy + 19, ox + 26, oy + 26);
            SelectObject(dc, black);
            Rectangle(dc, ox + 11, oy + 10, ox + 21, oy + 14);
            break;
        }
        case NOD_ICON_WORLD:
            outlined();
            Ellipse(dc, ox + 4, oy + 4, ox + 28, oy + 28);
            Ellipse(dc, ox + 11, oy + 4, ox + 21, oy + 28);
            for (int line : {10, 16, 22})
            {
                int inset = line == 16 ? 5 : 7;
                MoveToEx(dc, ox + inset, oy + line, nullptr);
                LineTo(dc, ox + 32 - inset, oy + line);
            }
            break;
        case NOD_ICON_WEATHER:
            Ellipse(dc, ox + 6, oy + 13, ox + 18, oy + 25);
            Ellipse(dc, ox + 12, oy + 8, ox + 24, oy + 21);
            Ellipse(dc, ox + 18, oy + 13, ox + 28, oy + 24);
            Rectangle(dc, ox + 10, oy + 18, ox + 24, oy + 25);
            break;
        case NOD_ICON_RADIO:
        {
            Ellipse(dc, ox + 6, oy + 20, ox + 14, oy + 27);
            Ellipse(dc, ox + 18, oy + 18, ox + 26, oy + 25);
            Rectangle(dc, ox + 12, oy + 7, ox + 15, oy + 23);
            Rectangle(dc, ox + 24, oy + 5, ox + 27, oy + 21);
            POINT beam[] = {pt(12, 7), pt(27, 5), pt(27, 10), pt(12, 12)};
            Polygon(dc, beam, 4);
            break;
        }
        case NOD_ICON_SETTINGS:
        {
            Ellipse(dc, ox + 7, oy + 7, ox + 25, oy + 25);
            Rectangle(dc, ox + 14, oy + 3, ox + 18, oy + 29);
            Rectangle(dc, ox + 3, oy + 14, ox + 29, oy + 18);
            POINT d1[] = {pt(6, 9), pt(9, 6), pt(26, 23), pt(23, 26)};
            POINT d2[] = {pt(23, 6), pt(26, 9), pt(9, 26), pt(6, 23)};
            Polygon(dc, d1, 4);
            Polygon(dc, d2, 4);
            SelectObject(dc, black);
            Ellipse(dc, ox + 12, oy + 12, ox + 20, oy + 20);
            break;
        }
        case NOD_ICON_STAR:
        {
            POINT star[10];
            for (int k = 0; k < 10; k++)
            {
                double angle = -1.57079632679 + k * 0.62831853071, radius = k % 2 == 0 ? 12.5 : 5.2;
                star[k] = pt(static_cast<int>(16.0 + std::cos(angle) * radius), static_cast<int>(16.0 + std::sin(angle) * radius));
            }
            Polygon(dc, star, 10);
            break;
        }
        case NOD_ICON_HOUSE:
        {
            POINT roof[] = {pt(3, 15), pt(16, 4), pt(29, 15)};
            Polygon(dc, roof, 3);
            Rectangle(dc, ox + 7, oy + 15, ox + 25, oy + 28);
            SelectObject(dc, black);
            Rectangle(dc, ox + 13, oy + 19, ox + 19, oy + 28);
            break;
        }
        case NOD_ICON_WRENCH:
        {
            POINT shaft[] = {pt(7, 23), pt(21, 9), pt(25, 13), pt(11, 27)};
            Polygon(dc, shaft, 4);
            Ellipse(dc, ox + 17, oy + 4, ox + 29, oy + 16);
            SelectObject(dc, black);
            POINT notch[] = {pt(22, 4), pt(29, 4), pt(29, 11), pt(23, 11)};
            Polygon(dc, notch, 4);
            break;
        }
        case NOD_ICON_BOLT:
        {
            POINT bolt[] = {pt(18, 3), pt(7, 17), pt(15, 17), pt(13, 29), pt(25, 14), pt(17, 14)};
            Polygon(dc, bolt, 6);
            break;
        }
        default:
            break;
        }
    }
    GdiFlush();
    auto* pixels = static_cast<const uint8_t*>(bits);
    for (size_t i = 0; i < coverage.size(); i++)
        coverage[i] = pixels[i * 4 + 1];
    SelectObject(dc, oldBrush);
    SelectObject(dc, oldPen);
    SelectObject(dc, oldBitmap);
    DeleteObject(white);
    DeleteObject(black);
    DeleteObject(outline);
    DeleteObject(bitmap);
    DeleteDC(dc);
    return coverage;
}

bool KeyDown(int vk)
{
    return (GetAsyncKeyState(vk) & 0x8000) != 0;
}

bool Pressed(bool down, bool& wasDown)
{
    bool pressed = down && !wasDown;
    wasDown = down;
    return pressed;
}

bool Repeated(bool down, Repeat& repeat, ULONGLONG now)
{
    if (!down)
    {
        repeat = {};
        return false;
    }
    if (!repeat.down || now >= repeat.next)
    {
        repeat.next = now + (repeat.down ? 75 : 300);
        repeat.down = true;
        return true;
    }
    return false;
}

bool GameFocused()
{
    DWORD process = 0;
    HWND focus = GetForegroundWindow();
    return focus && GetWindowThreadProcessId(focus, &process) && process == GetCurrentProcessId();
}

LRESULT CALLBACK WheelHook(int code, WPARAM message, LPARAM data)
{
    if (code == HC_ACTION && message == WM_MOUSEWHEEL && GameFocused())
        g_wheel += GET_WHEEL_DELTA_WPARAM(reinterpret_cast<const MSLLHOOKSTRUCT*>(data)->mouseData);
    return CallNextHookEx(nullptr, code, message, data);
}

DWORD WINAPI WheelWorker(LPVOID)
{
    HMODULE self = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
        reinterpret_cast<LPCWSTR>(&WheelHook), &self);
    HHOOK hook = SetWindowsHookExW(WH_MOUSE_LL, &WheelHook, self, 0);
    MSG message;
    while (GetMessageW(&message, nullptr, 0, 0) > 0)
        DispatchMessageW(&message);
    if (hook)
        UnhookWindowsHookEx(hook);
    return 0;
}

// The wheel hook is in only while the menu is open.
void WatchWheel(bool open)
{
    if (open && !g_wheelThread)
    {
        DWORD id = 0;
        if (HANDLE thread = CreateThread(nullptr, 0, &WheelWorker, nullptr, 0, &id))
        {
            CloseHandle(thread);
            g_wheelThread = id;
        }
    }
    else if (!open)
        if (DWORD id = g_wheelThread.exchange(0))
            PostThreadMessageW(id, WM_QUIT, 0, 0);
}

void PollInput(NodInput& input)
{
    LARGE_INTEGER now, frequency;
    QueryPerformanceCounter(&now);
    QueryPerformanceFrequency(&frequency);
    float dt = g_lastPoll.QuadPart ? static_cast<float>(double(now.QuadPart - g_lastPoll.QuadPart) / double(frequency.QuadPart)) : 1 / 60.0f;
    g_lastPoll = now;
    input.screenW = FrameWidth();
    input.screenH = FrameHeight();
    input.dt = dt < 0.0001f ? 0.0001f : dt > 0.1f ? 0.1f : dt;
    float scale = input.screenH / 1080.0f;
    input.dpiScale = scale < 0.85f ? 0.85f : scale > 2.25f ? 2.25f : scale;
    input.hostName = "OpenSix";
    if (!GameFocused())
        return;
    uint32_t custom = g_toggleVk;
    input.toggleMenu = Pressed(KeyDown(VK_INSERT) || KeyDown(VK_MULTIPLY) || (custom && KeyDown(static_cast<int>(custom))), g_toggleWasDown);
    if (!g_menuMode && !input.toggleMenu)
        return;
    POINT cursor = {};
    RECT client = {};
    HWND window = GameWindow();
    if (window && GetCursorPos(&cursor) && GetClientRect(window, &client))
    {
        g_pointer |= g_lastCursor.x != cursor.x || g_lastCursor.y != cursor.y;
        g_lastCursor = cursor;
        ScreenToClient(window, &cursor);
        float width = static_cast<float>(client.right > 0 ? client.right : 1), height = static_cast<float>(client.bottom > 0 ? client.bottom : 1);
        g_mouseX = input.mouseX = cursor.x * (input.screenW / width);
        g_mouseY = input.mouseY = cursor.y * (input.screenH / height);
    }
    bool mouse = KeyDown(VK_LBUTTON);
    input.mousePressed = mouse && !g_mouseWasDown;
    input.mouseReleased = !mouse && g_mouseWasDown;
    input.mouseDown = mouse;
    g_mouseWasDown = mouse;
    input.hasPointer = g_pointer;
    input.mouseWheel = g_wheel.exchange(0) / 120.0f + (KeyDown(VK_PRIOR) ? 0.35f : 0) - (KeyDown(VK_NEXT) ? 0.35f : 0);
    ULONGLONG tick = GetTickCount64();
    bool shift = KeyDown(VK_SHIFT), tab = KeyDown(VK_TAB);
    input.navUp = Repeated(KeyDown(VK_UP) || KeyDown(VK_NUMPAD8), g_up, tick);
    input.navDown = Repeated(KeyDown(VK_DOWN) || KeyDown(VK_NUMPAD2), g_down, tick);
    input.navLeft = Repeated(KeyDown(VK_LEFT) || KeyDown(VK_NUMPAD4), g_left, tick);
    input.navRight = Repeated(KeyDown(VK_RIGHT) || KeyDown(VK_NUMPAD6), g_right, tick);
    input.navAccept = Pressed(KeyDown(VK_RETURN) || KeyDown(VK_SPACE) || KeyDown(VK_NUMPAD5), g_acceptWasDown);
    input.navBack = Pressed(KeyDown(VK_BACK) || KeyDown(VK_ESCAPE) || KeyDown(VK_NUMPAD0), g_backWasDown);
    input.tabPrev = Pressed((shift && tab) || KeyDown(VK_NUMPAD7), g_tabPrevWasDown);
    input.tabNext = Pressed((!shift && tab) || KeyDown(VK_NUMPAD9), g_tabNextWasDown);
    input.navFast = shift;
    if (g_menuMode == 1)
        ClipCursor(nullptr);
}

DWORD CallGuarded(const Callback& callback, const NodInput* input)
{
    __try
    {
        callback.callback(&kDrawApi, input, callback.user);
        return 0;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return GetExceptionCode();
    }
}

void Remove(NodFrameCallback callback)
{
    AcquireSRWLockExclusive(&g_lock);
    if (g_callbacks)
        for (size_t i = 0; i < g_callbacks->size(); i++)
            if ((*g_callbacks)[i].callback == callback)
            {
                g_callbacks->erase(g_callbacks->begin() + i);
                break;
            }
    ReleaseSRWLockExclusive(&g_lock);
}

void PaintPointer()
{
    PaintRoundRect(g_mouseX - 6, g_mouseY - 6, 12, 12, 6, 0xC0000000);
    PaintRoundRect(g_mouseX - 4, g_mouseY - 4, 8, 8, 4, 0xFFFFFFFF);
}

// The callbacks run here, before the frame is drawn, so a frame nobody draws on stays untouched.
bool WantsPaint()
{
    if (!g_commands)
        g_commands = new std::vector<Command>();
    g_commands->clear();
    g_inCallbacks++;
    std::vector<Callback> callbacks;
    AcquireSRWLockShared(&g_lock);
    if (g_callbacks)
        callbacks = *g_callbacks;
    ReleaseSRWLockShared(&g_lock);
    NodInput input = {};
    if (!callbacks.empty())
        PollInput(input);
    for (const Callback& callback : callbacks)
        if (DWORD fault = CallGuarded(callback, &input))
        {
            Remove(callback.callback);
            AsiLog(L"ScriptHookVI: a menu callback faulted (exception 0x%08lX) and was removed", fault);
        }
    g_inCallbacks--;
    return !g_commands->empty() || (g_menuMode && g_pointer);
}

void Paint()
{
    LARGE_INTEGER start, end, frequency;
    QueryPerformanceCounter(&start);
    if (g_icons < 0)
    {
        int width = 0, height = 0;
        std::vector<uint8_t> icons = BakeIcons(width, height);
        g_icons = AddMaskImage(icons.data(), width, height);
    }
    for (const Command& command : *g_commands)
        switch (command.op)
        {
        case Op::Fill:
            if (command.size > 0)
                PaintRoundRect(command.x, command.y, command.width, command.height, command.size, command.color);
            else
                PaintRect(command.x, command.y, command.width, command.height, command.color);
            break;
        case Op::Outline:
            PaintRectOutline(command.x, command.y, command.width, command.height, command.thickness, command.size, command.color);
            break;
        case Op::Text:
            PaintTextAt(command.x, command.y, command.text, command.color, Style(command.size));
            break;
        case Op::Clip:
            PushPaintClip(command.x, command.y, command.width, command.height);
            break;
        case Op::Unclip:
            PopPaintClip();
            break;
        case Op::Icon:
            PaintMaskImage(g_icons, command.size * kIconCell, 0, kIconCell, kIconCell, command.x, command.y, command.width, command.height,
                command.color);
            break;
        case Op::Line:
            PaintLine(command.x, command.y, command.width, command.height, command.thickness, command.color);
            break;
        }
    if (g_menuMode && g_pointer)
        PaintPointer();
    QueryPerformanceCounter(&end);
    QueryPerformanceFrequency(&frequency);
    g_paintMs = static_cast<float>(double(end.QuadPart - start.QuadPart) * 1000.0 / double(frequency.QuadPart));
}

void StartPainting()
{
    if (g_painting.exchange(true))
        return;
    HANDLE thread = CreateThread(nullptr, 0, [](LPVOID) -> DWORD
    {
        std::wstring problem;
        if (StartOverlay(problem))
            AddOverlayPainter(0, &WantsPaint, &Paint);
        else
            AsiLog(L"ScriptHookVI: the menu bridge will not draw: %s", problem.c_str());
        return 0;
    }, nullptr, 0, nullptr);
    if (thread)
        CloseHandle(thread);
}

void BridgeRegister(NodFrameCallback callback, void* user)
{
    if (!callback)
        return;
    AcquireSRWLockExclusive(&g_lock);
    if (!g_callbacks)
        g_callbacks = new std::vector<Callback>();
    bool known = false;
    for (const Callback& existing : *g_callbacks)
        known |= existing.callback == callback;
    if (!known)
        g_callbacks->push_back({callback, user});
    ReleaseSRWLockExclusive(&g_lock);
    StartPainting();
}

void BridgeUnregister(NodFrameCallback callback)
{
    Remove(callback);
}

// 0 closed, 1 open with the game's controls locked (by the menu, through shviDisableAllControls), 2 open.
void BridgeSetMenuOpen(int mode)
{
    if (g_menuMode.exchange(mode) == mode)
        return;
    WatchWheel(mode != 0);
    if (!mode)
        g_pointer = false;
}

void BridgeSetToggleKey(uint32_t vk)
{
    g_toggleVk = vk;
}

void BridgeGetPerf(float* overlayMs, uint32_t* width, uint32_t* height)
{
    if (overlayMs)
        *overlayMs = g_paintMs;
    if (width)
        *width = static_cast<uint32_t>(FrameWidth());
    if (height)
        *height = static_cast<uint32_t>(FrameHeight());
}

// %LOCALAPPDATA%\ScriptHookVI, as ScriptHookVI keeps its menu's settings.
const char* BridgeConfigDir()
{
    if (g_configDir[0])
        return g_configDir;
    wchar_t local[MAX_PATH];
    DWORD length = GetEnvironmentVariableW(L"LOCALAPPDATA", local, ARRAYSIZE(local));
    if (!length || length >= ARRAYSIZE(local))
        return g_configDir;
    std::wstring folder = std::wstring(local) + L"\\ScriptHookVI";
    CreateDirectoryW(folder.c_str(), nullptr);
    WideCharToMultiByte(CP_UTF8, 0, folder.c_str(), -1, g_configDir, sizeof(g_configDir), nullptr, nullptr);
    return g_configDir;
}

const NodHostBridge kBridge = {1, &BridgeRegister, &BridgeUnregister, &BridgeSetMenuOpen, &BridgeSetToggleKey, &BridgeGetPerf,
    &BridgeConfigDir};

HMODULE Owner(const void* code)
{
    HMODULE owner = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, static_cast<LPCWSTR>(code), &owner);
    return owner;
}
} // namespace

const NodHostBridge* ShvUiBridge()
{
    return &kBridge;
}

void ShvUiRemoveOwnedBy(HMODULE module)
{
    AcquireSRWLockExclusive(&g_lock);
    if (g_callbacks)
        for (size_t i = 0; i < g_callbacks->size();)
            if (Owner(reinterpret_cast<const void*>((*g_callbacks)[i].callback)) == module)
                g_callbacks->erase(g_callbacks->begin() + i);
            else
                i++;
    ReleaseSRWLockExclusive(&g_lock);
    for (int waited = 0; g_inCallbacks > 0 && waited < 1000; waited++)
        Sleep(1);
}

std::vector<HMODULE> ShvUiOwners()
{
    std::vector<HMODULE> owners;
    AcquireSRWLockShared(&g_lock);
    if (g_callbacks)
        for (const Callback& callback : *g_callbacks)
            owners.push_back(Owner(reinterpret_cast<const void*>(callback.callback)));
    ReleaseSRWLockShared(&g_lock);
    return owners;
}

void ShvUiClose()
{
    BridgeSetMenuOpen(0);
}
