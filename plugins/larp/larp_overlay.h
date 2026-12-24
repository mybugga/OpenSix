#pragma once

#include <windows.h>

#include <cstdint>
#include <string>
#include <string_view>

struct IDXGISwapChain;

// Drawing over the game's frames. The swap chain's Present is hooked (on the shared DXGI code, found through a
// throwaway swap chain) and every call goes straight to the game's Present; only while something asks to draw does the
// hook first draw into the frame, with Direct2D through our own D3D11On12 device on the game's queue. No reference to
// the frame is kept between frames, so the game resizing its swap chain needs nothing from us. Should drawing ever
// fault, the overlay turns itself off for the rest of the session and the game carries on.

// Puts the hooks in once the game has its graphics DLLs loaded, once: later calls wait for the first and give its answer.
// False (with `problem`) when they could not go in.
bool StartOverlay(std::wstring& problem);

// Called on every frame (render thread) with the game's swap chain, before anything is drawn.
void SetPresentListener(void (*listener)(IDXGISwapChain* swapChain));

// Whether this process shows a window of game size.
bool GameWindowShown();

// Several painters share the frames, the lowest layer drawn first. `wants` is asked on every frame (render thread);
// when one says yes, every painter that said yes draws the frame through the Paint* functions below. Up to four.
void AddOverlayPainter(int layer, bool (*wants)(), void (*paint)());
void RemoveOverlayPainter(void (*paint)());

// The window the game presents to (null until its first frame).
HWND GameWindow();

// Why drawing stopped, or empty while it works.
std::wstring OverlayProblem();

// The frame's size (from the first frame on).
float FrameWidth();
float FrameHeight();

// Text in Consolas (mono) or Segoe UI, `size` px.
struct TextStyle
{
    bool mono = true;
    float size = 16;
    bool bold = false;
};

// 0xAARRGGBB colours. Text is centred in `height` and cut at `width`. TextWidth works before the first frame too.
void PaintRect(float x, float y, float width, float height, uint32_t color);
void PaintRoundRect(float x, float y, float width, float height, float radius, uint32_t color);
float TextWidth(std::wstring_view text, const TextStyle& style);
void PaintText(float x, float y, float width, float height, std::wstring_view text, uint32_t color, const TextStyle& style);
// A rectangle's outline, `thickness` wide inside its edge.
void PaintRectOutline(float x, float y, float width, float height, float thickness, float radius, uint32_t color);
void PaintLine(float x0, float y0, float x1, float y1, float thickness, uint32_t color);
// Text with its top left corner at x, y, not cut.
void PaintTextAt(float x, float y, std::wstring_view text, uint32_t color, const TextStyle& style);
// Drawing is cut to the rectangle until the matching pop (inside any clip pushed before). Clips left pushed when the
// painter returns are popped.
void PushPaintClip(float x, float y, float width, float height);
void PopPaintClip();

// An image of coverage values (one byte per pixel, row after row), drawn in a colour. Kept for the session; returns its
// number for PaintMaskImage. Any thread.
int AddMaskImage(const uint8_t* coverage, int width, int height);
void PaintMaskImage(int image, float sourceX, float sourceY, float sourceWidth, float sourceHeight, float x, float y, float width,
    float height, uint32_t color);
