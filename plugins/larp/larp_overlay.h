#pragma once

#include <windows.h>

#include <cstdint>
#include <string>
#include <string_view>

// Drawing over the game's frames. The swap chain's Present is hooked (on the shared DXGI code, found through a
// throwaway swap chain) and every call goes straight to the game's Present; only while something asks to draw does the
// hook first draw into the frame, with Direct2D through our own D3D11On12 device on the game's queue. No reference to
// the frame is kept between frames, so the game resizing its swap chain needs nothing from us. Should drawing ever
// fault, the overlay turns itself off for the rest of the session and the game carries on.

// Puts the hooks in once the game has its graphics DLLs loaded. False (with `problem`) when they could not go in.
bool StartOverlay(std::wstring& problem);

// `wants` is asked on every frame (render thread); when it says yes, `paint` draws the frame through the Draw*
// functions below.
void SetOverlayPainter(bool (*wants)(), void (*paint)());

// The window the game presents to (null until its first frame).
HWND GameWindow();

// Why drawing stopped, or empty while it works.
std::wstring OverlayProblem();

// While painting: the frame's size.
float FrameWidth();
float FrameHeight();

// Text in Consolas (mono) or Segoe UI, `size` px.
struct TextStyle
{
    bool mono = true;
    float size = 16;
    bool bold = false;
};

// 0xAARRGGBB colours. Text is centred in `height` and cut at `width`.
void PaintRect(float x, float y, float width, float height, uint32_t color);
void PaintRoundRect(float x, float y, float width, float height, float radius, uint32_t color);
float TextWidth(std::wstring_view text, const TextStyle& style);
void PaintText(float x, float y, float width, float height, std::wstring_view text, uint32_t color, const TextStyle& style);
