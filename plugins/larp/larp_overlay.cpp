#include "larp_overlay.h"

#include <d2d1_1.h>
#include <d3d11on12.h>
#include <d3d12.h>
#include <dwrite.h>
#include <dxgi1_4.h>

#include <algorithm>
#include <atomic>
#include <vector>

#include "../opensix_asi/mods_redirect.h"
#include "MinHook.h"

namespace
{
using Present = HRESULT(STDMETHODCALLTYPE*)(IDXGISwapChain*, UINT, UINT);
using Present1 = HRESULT(STDMETHODCALLTYPE*)(IDXGISwapChain1*, UINT, UINT, const DXGI_PRESENT_PARAMETERS*);

Present g_present;
Present1 g_present1;
void* g_queueVtable;

struct Painter
{
    int layer;
    bool (*wants)();
    void (*paint)();
};

struct MaskImage
{
    std::vector<uint8_t> coverage;
    int width;
    int height;
    ID2D1Bitmap* bitmap;
};

Painter g_painters[4];
int g_painterCount;
SRWLOCK g_paintersLock = SRWLOCK_INIT;
std::vector<MaskImage>* g_masks;
SRWLOCK g_masksLock = SRWLOCK_INIT;
int g_clips;
std::atomic<void (*)(IDXGISwapChain*)> g_listener;
SRWLOCK g_startLock = SRWLOCK_INIT;
bool g_started;
bool g_startedOk;
std::wstring g_startProblem;
std::atomic<HWND> g_window;
std::atomic<bool> g_broken;
std::wstring g_problem;
CRITICAL_SECTION g_problemLock;
volatile LONG g_drawing;
thread_local bool t_inPresent;

ID3D12CommandQueue* g_queue;
ID3D11Device* g_device11;
ID3D11DeviceContext* g_context11;
ID3D11On12Device* g_on12;
ID2D1Factory1* g_d2d;
ID2D1DeviceContext* g_target;
IDWriteFactory* g_dwrite;
ID2D1SolidColorBrush* g_brush;
float g_width, g_height;

struct CachedFormat
{
    bool mono;
    bool bold;
    float size;
    IDWriteTextFormat* format;
};
std::vector<CachedFormat> g_formats;

template <class T>
void Release(T*& object)
{
    if (object)
        object->Release();
    object = nullptr;
}

void Fail(const std::wstring& why)
{
    EnterCriticalSection(&g_problemLock);
    g_problem = why;
    LeaveCriticalSection(&g_problemLock);
    g_broken = true;
    ModsLogLine(L"Console: drawing is off, %s", why.c_str());
}

bool ReadPointer(const void* at, void*& value)
{
    __try
    {
        value = *static_cast<void* const*>(at);
        return true;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return false;
    }
}

// The queue the swap chain presents on: a pointer in the swap chain object to a D3D12 direct queue of the same device
// (queues share one vtable; it sits at +0x140 under larp).
ID3D12CommandQueue* FindQueue(IDXGISwapChain* swapChain, ID3D12Device* device)
{
    for (size_t at = 0; at < 0x1000; at += sizeof(void*))
    {
        void* candidate = nullptr;
        void* vtable = nullptr;
        if (!ReadPointer(reinterpret_cast<uint8_t*>(swapChain) + at, candidate) || !candidate ||
            (reinterpret_cast<uintptr_t>(candidate) & 7) || !ReadPointer(candidate, vtable) || vtable != g_queueVtable)
            continue;
        auto* queue = static_cast<ID3D12CommandQueue*>(candidate);
        ID3D12Device* owner = nullptr;
        bool direct = queue->GetDesc().Type == D3D12_COMMAND_LIST_TYPE_DIRECT;
        if (SUCCEEDED(queue->GetDevice(IID_PPV_ARGS(&owner))))
        {
            bool same = owner == device;
            owner->Release();
            if (same && direct)
                return queue;
        }
    }
    return nullptr;
}

bool SetUp(IDXGISwapChain* swapChain)
{
    ID3D12Device* device = nullptr;
    if (FAILED(swapChain->GetDevice(IID_PPV_ARGS(&device))))
    {
        Fail(L"the game does not draw with Direct3D 12");
        return false;
    }
    g_queue = FindQueue(swapChain, device);
    if (!g_queue)
    {
        device->Release();
        Fail(L"the game's graphics queue was not found");
        return false;
    }
    IUnknown* queues[] = {g_queue};
    HRESULT result = D3D11On12CreateDevice(device, D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, queues, 1, 0, &g_device11, &g_context11, nullptr);
    device->Release();
    IDXGIDevice* dxgi = nullptr;
    ID2D1Device* d2dDevice = nullptr;
    if (SUCCEEDED(result))
        result = g_device11->QueryInterface(IID_PPV_ARGS(&g_on12));
    if (SUCCEEDED(result))
        result = D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, __uuidof(ID2D1Factory1), nullptr, reinterpret_cast<void**>(&g_d2d));
    if (SUCCEEDED(result))
        result = g_device11->QueryInterface(IID_PPV_ARGS(&dxgi));
    if (SUCCEEDED(result))
        result = g_d2d->CreateDevice(dxgi, &d2dDevice);
    if (SUCCEEDED(result))
        result = d2dDevice->CreateDeviceContext(D2D1_DEVICE_CONTEXT_OPTIONS_NONE, &g_target);
    if (SUCCEEDED(result) && !g_dwrite)
        result = DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED, __uuidof(IDWriteFactory), reinterpret_cast<IUnknown**>(&g_dwrite));
    Release(dxgi);
    Release(d2dDevice);
    if (FAILED(result))
    {
        Fail(L"Direct2D could not be set up on the game's device (error " + std::to_wstring(static_cast<unsigned long>(result)) + L")");
        return false;
    }
    g_target->SetDpi(96.0f, 96.0f);
    ModsLogLine(L"Console: drawing on the game's queue %p", static_cast<void*>(g_queue));
    return true;
}

// One text format per style, made the first time it is drawn (Consolas for code, Segoe UI for the rest).
IDWriteTextFormat* Format(const TextStyle& style)
{
    float size = style.size < 8.0f ? 8.0f : style.size;
    if (!g_dwrite && FAILED(DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED, __uuidof(IDWriteFactory), reinterpret_cast<IUnknown**>(&g_dwrite))))
        return nullptr;
    for (const CachedFormat& cached : g_formats)
        if (cached.mono == style.mono && cached.bold == style.bold && cached.size == size)
            return cached.format;
    if (g_formats.size() >= 32)
    {
        for (CachedFormat& cached : g_formats)
            Release(cached.format);
        g_formats.clear();
    }
    IDWriteTextFormat* format = nullptr;
    if (FAILED(g_dwrite->CreateTextFormat(style.mono ? L"Consolas" : L"Segoe UI", nullptr,
            style.bold ? DWRITE_FONT_WEIGHT_SEMI_BOLD : DWRITE_FONT_WEIGHT_NORMAL, DWRITE_FONT_STYLE_NORMAL, DWRITE_FONT_STRETCH_NORMAL, size, L"",
            &format)))
        return nullptr;
    format->SetWordWrapping(DWRITE_WORD_WRAPPING_NO_WRAP);
    format->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT_CENTER);
    g_formats.push_back({style.mono, style.bold, size, format});
    return format;
}

DXGI_FORMAT TargetFormat(DXGI_FORMAT format)
{
    switch (format)
    {
    case DXGI_FORMAT_R8G8B8A8_UNORM_SRGB:
        return DXGI_FORMAT_R8G8B8A8_UNORM;
    case DXGI_FORMAT_B8G8R8A8_UNORM_SRGB:
        return DXGI_FORMAT_B8G8R8A8_UNORM;
    default:
        return format;
    }
}

// The painters that want this frame, lowest layer first.
int WantingPainters(Painter* wanting)
{
    Painter painters[4];
    AcquireSRWLockShared(&g_paintersLock);
    int count = g_painterCount;
    std::copy(g_painters, g_painters + count, painters);
    ReleaseSRWLockShared(&g_paintersLock);
    int wants = 0;
    for (int i = 0; i < count; i++)
        if (painters[i].wants())
            wanting[wants++] = painters[i];
    return wants;
}

void DrawFrame(IDXGISwapChain* swapChain)
{
    DXGI_SWAP_CHAIN_DESC frame = {};
    if (SUCCEEDED(swapChain->GetDesc(&frame)))
    {
        g_width = static_cast<float>(frame.BufferDesc.Width);
        g_height = static_cast<float>(frame.BufferDesc.Height);
        if (!g_window.load())
        {
            g_window = frame.OutputWindow;
            ModsLogLine(L"Console: the game presents %ux%u frames (format %u) to window %p", frame.BufferDesc.Width, frame.BufferDesc.Height,
                frame.BufferDesc.Format, static_cast<void*>(frame.OutputWindow));
        }
    }
    Painter wanting[4];
    int wants = WantingPainters(wanting);
    if (!wants)
        return;
    if (!g_target && !SetUp(swapChain))
        return;
    IDXGISwapChain3* swapChain3 = nullptr;
    if (FAILED(swapChain->QueryInterface(IID_PPV_ARGS(&swapChain3))))
        return;
    DXGI_SWAP_CHAIN_DESC1 desc = {};
    swapChain3->GetDesc1(&desc);
    ID3D12Resource* buffer = nullptr;
    HRESULT result = swapChain3->GetBuffer(swapChain3->GetCurrentBackBufferIndex(), IID_PPV_ARGS(&buffer));
    swapChain3->Release();
    if (FAILED(result))
        return;
    D3D11_RESOURCE_FLAGS flags = {D3D11_BIND_RENDER_TARGET};
    ID3D11Resource* wrapped = nullptr;
    result = g_on12->CreateWrappedResource(buffer, &flags, D3D12_RESOURCE_STATE_PRESENT, D3D12_RESOURCE_STATE_PRESENT, IID_PPV_ARGS(&wrapped));
    buffer->Release();
    if (FAILED(result))
        return;
    IDXGISurface* surface = nullptr;
    ID2D1Bitmap1* bitmap = nullptr;
    D2D1_BITMAP_PROPERTIES1 properties = D2D1::BitmapProperties1(D2D1_BITMAP_OPTIONS_TARGET | D2D1_BITMAP_OPTIONS_CANNOT_DRAW,
        D2D1::PixelFormat(TargetFormat(desc.Format), D2D1_ALPHA_MODE_PREMULTIPLIED));
    if (SUCCEEDED(wrapped->QueryInterface(IID_PPV_ARGS(&surface))))
        g_target->CreateBitmapFromDxgiSurface(surface, &properties, &bitmap);
    Release(surface);
    if (!bitmap)
    {
        Release(wrapped);
        Fail(L"the game's frames are in a format Direct2D can't draw on (" + std::to_wstring(desc.Format) + L")");
        return;
    }
    g_on12->AcquireWrappedResources(&wrapped, 1);
    g_target->SetTarget(bitmap);
    g_target->BeginDraw();
    if (!g_brush)
        g_target->CreateSolidColorBrush(D2D1::ColorF(1, 1, 1, 1), &g_brush);
    for (int i = 0; i < wants && g_brush; i++)
    {
        wanting[i].paint();
        for (; g_clips > 0; g_clips--)
            g_target->PopAxisAlignedClip();
    }
    g_target->EndDraw();
    g_target->SetTarget(nullptr);
    g_on12->ReleaseWrappedResources(&wrapped, 1);
    g_context11->Flush();
    Release(bitmap);
    Release(wrapped);
    // Flushed again so the wrapper lets go of the frame now: the game can resize its swap chain only when nothing else
    // holds one of its frames.
    g_context11->Flush();
}

void DrawFrameGuarded(IDXGISwapChain* swapChain)
{
    __try
    {
        DrawFrame(swapChain);
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        g_broken = true;
        ModsLogLine(L"Console: drawing faulted (exception 0x%08lX) and is off", GetExceptionCode());
    }
}

// Frame generation can call Present from its own thread: one caller draws, the others just present.
void OnPresent(IDXGISwapChain* swapChain, UINT flags)
{
    if ((flags & DXGI_PRESENT_TEST) || t_inPresent || InterlockedCompareExchange(&g_drawing, 1, 0) != 0)
        return;
    t_inPresent = true;
    if (auto listener = g_listener.load())
        listener(swapChain);
    if (!g_broken.load())
        DrawFrameGuarded(swapChain);
    t_inPresent = false;
    InterlockedExchange(&g_drawing, 0);
}

HRESULT STDMETHODCALLTYPE HookedPresent(IDXGISwapChain* swapChain, UINT interval, UINT flags)
{
    OnPresent(swapChain, flags);
    return g_present(swapChain, interval, flags);
}

HRESULT STDMETHODCALLTYPE HookedPresent1(IDXGISwapChain1* swapChain, UINT interval, UINT flags, const DXGI_PRESENT_PARAMETERS* parameters)
{
    OnPresent(swapChain, flags);
    return g_present1(swapChain, interval, flags, parameters);
}

D2D1_COLOR_F Color(uint32_t argb)
{
    return D2D1::ColorF(((argb >> 16) & 0xFF) / 255.0f, ((argb >> 8) & 0xFF) / 255.0f, (argb & 0xFF) / 255.0f, (argb >> 24) / 255.0f);
}

bool HookPresent(std::wstring& problem)
{
    InitializeCriticalSection(&g_problemLock);
    auto ready = [] { return GetModuleHandleW(L"d3d12.dll") && GetModuleHandleW(L"dxgi.dll") && GameWindowShown(); };
    for (int attempt = 0; attempt < 6000 && !ready(); attempt++)
        Sleep(100);
    if (!ready())
    {
        problem = L"the game did not show a Direct3D 12 window within ten minutes";
        return false;
    }
    Sleep(3000);
    HWND window = CreateWindowExW(0, L"STATIC", L"", WS_OVERLAPPEDWINDOW, 0, 0, 64, 64, nullptr, nullptr, nullptr, nullptr);
    ID3D12Device* device = nullptr;
    ID3D12CommandQueue* queue = nullptr;
    IDXGIFactory2* factory = nullptr;
    IDXGISwapChain1* swapChain = nullptr;
    D3D12_COMMAND_QUEUE_DESC queueDesc = {D3D12_COMMAND_LIST_TYPE_DIRECT};
    DXGI_SWAP_CHAIN_DESC1 desc = {};
    desc.Width = 64;
    desc.Height = 64;
    desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    desc.SampleDesc.Count = 1;
    desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    desc.BufferCount = 2;
    desc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
    bool made = window && SUCCEEDED(D3D12CreateDevice(nullptr, D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device))) &&
        SUCCEEDED(device->CreateCommandQueue(&queueDesc, IID_PPV_ARGS(&queue))) &&
        SUCCEEDED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))) &&
        SUCCEEDED(factory->CreateSwapChainForHwnd(queue, window, &desc, nullptr, nullptr, &swapChain));
    bool hooked = false;
    if (made)
    {
        void** swapChainVtable = *reinterpret_cast<void***>(swapChain);
        g_queueVtable = *reinterpret_cast<void**>(queue);
        MH_STATUS status = MH_Initialize();
        hooked = (status == MH_OK || status == MH_ERROR_ALREADY_INITIALIZED) &&
            MH_CreateHook(swapChainVtable[8], reinterpret_cast<void*>(&HookedPresent), reinterpret_cast<void**>(&g_present)) == MH_OK &&
            MH_CreateHook(swapChainVtable[22], reinterpret_cast<void*>(&HookedPresent1), reinterpret_cast<void**>(&g_present1)) == MH_OK &&
            MH_EnableHook(swapChainVtable[8]) == MH_OK && MH_EnableHook(swapChainVtable[22]) == MH_OK;
    }
    Release(swapChain);
    Release(factory);
    Release(queue);
    Release(device);
    if (window)
        DestroyWindow(window);
    if (!made)
        problem = L"a test swap chain could not be made";
    else if (!hooked)
        problem = L"the game's Present could not be hooked";
    return made && hooked;
}
} // namespace

// By the time the game shows its window it has its own Direct3D 12 device, so our throwaway one (HookPresent) can't come
// before larp's own Direct3D 12 set-up (which must happen before any device is made).
bool GameWindowShown()
{
    struct Search
    {
        DWORD process;
        bool found;
    } search = {GetCurrentProcessId(), false};
    EnumWindows([](HWND window, LPARAM parameter) -> BOOL
    {
        auto* search = reinterpret_cast<Search*>(parameter);
        DWORD process = 0;
        RECT rect = {};
        GetWindowThreadProcessId(window, &process);
        if (process == search->process && IsWindowVisible(window) && GetClientRect(window, &rect) && rect.right >= 640 && rect.bottom >= 360)
            search->found = true;
        return !search->found;
    }, reinterpret_cast<LPARAM>(&search));
    return search.found;
}

bool StartOverlay(std::wstring& problem)
{
    AcquireSRWLockExclusive(&g_startLock);
    if (!g_started)
    {
        g_startedOk = HookPresent(g_startProblem);
        g_started = true;
    }
    bool ok = g_startedOk;
    problem = g_startProblem;
    ReleaseSRWLockExclusive(&g_startLock);
    return ok;
}

void SetPresentListener(void (*listener)(IDXGISwapChain* swapChain))
{
    g_listener = listener;
}

void AddOverlayPainter(int layer, bool (*wants)(), void (*paint)())
{
    AcquireSRWLockExclusive(&g_paintersLock);
    if (g_painterCount < 4)
    {
        int at = g_painterCount++;
        for (; at > 0 && g_painters[at - 1].layer > layer; at--)
            g_painters[at] = g_painters[at - 1];
        g_painters[at] = {layer, wants, paint};
    }
    ReleaseSRWLockExclusive(&g_paintersLock);
}

void RemoveOverlayPainter(void (*paint)())
{
    AcquireSRWLockExclusive(&g_paintersLock);
    for (int i = 0; i < g_painterCount; i++)
        if (g_painters[i].paint == paint)
        {
            std::copy(g_painters + i + 1, g_painters + g_painterCount, g_painters + i);
            g_painterCount--;
            break;
        }
    ReleaseSRWLockExclusive(&g_paintersLock);
}

HWND GameWindow()
{
    return g_window.load();
}

std::wstring OverlayProblem()
{
    if (!g_broken.load())
        return {};
    EnterCriticalSection(&g_problemLock);
    std::wstring problem = g_problem.empty() ? L"drawing faulted and was turned off" : g_problem;
    LeaveCriticalSection(&g_problemLock);
    return problem;
}

float FrameWidth()
{
    return g_width;
}

float FrameHeight()
{
    return g_height;
}

void PaintRect(float x, float y, float width, float height, uint32_t color)
{
    g_brush->SetColor(Color(color));
    g_target->FillRectangle(D2D1::RectF(x, y, x + width, y + height), g_brush);
}

void PaintRoundRect(float x, float y, float width, float height, float radius, uint32_t color)
{
    g_brush->SetColor(Color(color));
    g_target->FillRoundedRectangle(D2D1::RoundedRect(D2D1::RectF(x, y, x + width, y + height), radius, radius), g_brush);
}

float TextWidth(std::wstring_view text, const TextStyle& style)
{
    IDWriteTextFormat* format = Format(style);
    IDWriteTextLayout* layout = nullptr;
    DWRITE_TEXT_METRICS metrics = {};
    if (!format || FAILED(g_dwrite->CreateTextLayout(text.data(), static_cast<UINT32>(text.size()), format, 100000.0f, 1000.0f, &layout)))
        return 0;
    layout->GetMetrics(&metrics);
    layout->Release();
    return metrics.widthIncludingTrailingWhitespace;
}

void PaintText(float x, float y, float width, float height, std::wstring_view text, uint32_t color, const TextStyle& style)
{
    IDWriteTextFormat* format = Format(style);
    if (!format || width <= 0)
        return;
    g_brush->SetColor(Color(color));
    g_target->PushAxisAlignedClip(D2D1::RectF(x, y, x + width, y + height), D2D1_ANTIALIAS_MODE_ALIASED);
    g_target->DrawText(text.data(), static_cast<UINT32>(text.size()), format, D2D1::RectF(x, y, x + 100000.0f, y + height), g_brush,
        D2D1_DRAW_TEXT_OPTIONS_NONE);
    g_target->PopAxisAlignedClip();
}

void PaintRectOutline(float x, float y, float width, float height, float thickness, float radius, uint32_t color)
{
    if (width <= 0 || height <= 0 || thickness <= 0)
        return;
    float half = thickness / 2;
    D2D1_RECT_F rect = D2D1::RectF(x + half, y + half, x + width - half, y + height - half);
    g_brush->SetColor(Color(color));
    if (radius > 0)
        g_target->DrawRoundedRectangle(D2D1::RoundedRect(rect, radius, radius), g_brush, thickness);
    else
        g_target->DrawRectangle(rect, g_brush, thickness);
}

void PaintLine(float x0, float y0, float x1, float y1, float thickness, uint32_t color)
{
    g_brush->SetColor(Color(color));
    g_target->DrawLine(D2D1::Point2F(x0, y0), D2D1::Point2F(x1, y1), g_brush, thickness);
}

void PaintTextAt(float x, float y, std::wstring_view text, uint32_t color, const TextStyle& style)
{
    IDWriteTextFormat* format = Format(style);
    IDWriteTextLayout* layout = nullptr;
    if (!format || FAILED(g_dwrite->CreateTextLayout(text.data(), static_cast<UINT32>(text.size()), format, 100000.0f, 10000.0f, &layout)))
        return;
    layout->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT_NEAR);
    g_brush->SetColor(Color(color));
    g_target->DrawTextLayout(D2D1::Point2F(x, y), layout, g_brush);
    layout->Release();
}

void PushPaintClip(float x, float y, float width, float height)
{
    g_target->PushAxisAlignedClip(D2D1::RectF(x, y, x + (width > 0 ? width : 0), y + (height > 0 ? height : 0)), D2D1_ANTIALIAS_MODE_ALIASED);
    g_clips++;
}

void PopPaintClip()
{
    if (g_clips <= 0)
        return;
    g_target->PopAxisAlignedClip();
    g_clips--;
}

int AddMaskImage(const uint8_t* coverage, int width, int height)
{
    AcquireSRWLockExclusive(&g_masksLock);
    if (!g_masks)
        g_masks = new std::vector<MaskImage>();
    g_masks->push_back({std::vector<uint8_t>(coverage, coverage + size_t(width) * height), width, height, nullptr});
    int image = static_cast<int>(g_masks->size()) - 1;
    ReleaseSRWLockExclusive(&g_masksLock);
    return image;
}

// The image's bitmap is made on the device the first time it is drawn.
void PaintMaskImage(int image, float sourceX, float sourceY, float sourceWidth, float sourceHeight, float x, float y, float width,
    float height, uint32_t color)
{
    AcquireSRWLockShared(&g_masksLock);
    MaskImage* mask = g_masks && image >= 0 && image < static_cast<int>(g_masks->size()) ? &(*g_masks)[image] : nullptr;
    ReleaseSRWLockShared(&g_masksLock);
    if (!mask)
        return;
    if (!mask->bitmap)
    {
        D2D1_BITMAP_PROPERTIES properties = D2D1::BitmapProperties(D2D1::PixelFormat(DXGI_FORMAT_A8_UNORM, D2D1_ALPHA_MODE_PREMULTIPLIED));
        if (FAILED(g_target->CreateBitmap(D2D1::SizeU(mask->width, mask->height), mask->coverage.data(), mask->width, &properties, &mask->bitmap)))
            return;
    }
    D2D1_RECT_F destination = D2D1::RectF(x, y, x + width, y + height);
    D2D1_RECT_F source = D2D1::RectF(sourceX, sourceY, sourceX + sourceWidth, sourceY + sourceHeight);
    g_brush->SetColor(Color(color));
    g_target->SetAntialiasMode(D2D1_ANTIALIAS_MODE_ALIASED);
    g_target->FillOpacityMask(mask->bitmap, g_brush, &destination, &source);
    g_target->SetAntialiasMode(D2D1_ANTIALIAS_MODE_PER_PRIMITIVE);
}
