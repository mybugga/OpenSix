// The game's scripted cameras. One belongs to the script thread that made it, and so does having the world shown through it:
// only that thread takes them back, and the game does when it ends. The calls here come as the same thread for as long as
// it runs (larp_threads.h).
#include "larp_camera.h"

namespace
{
// (kind, place, turn, degrees, 0, 2) gives the camera, or -1.
constexpr uint64_t kCreateCamera = 0xD81D29F467466460ull;
constexpr uint64_t kDoesCameraExist = 0x89B028FBEAC52BA8ull, kSetCameraActive = 0x9EC7FF3778D6A435ull, kDestroyCamera = 0x2802AEBAB1981F49ull;
// (camera, place, jumps), (camera, turn, order, jumps), (camera, degrees).
constexpr uint64_t kSetCameraPlace = 0x611B6219061182BEull, kSetCameraTurn = 0xF52878E69C20597Eull, kSetCameraDegrees = 0x77262BD6D89991A6ull;
// (on, ease, milliseconds, true, false, 0): whether the world is shown through the scripts' active camera.
constexpr uint64_t kShowScriptCameras = 0x1B6BD1B0CCD7EE98ull;

constexpr int kScriptedCamera = 0x019286A9;     // DEFAULT_SCRIPTED_CAMERA
constexpr int kZThenXThenY = 2, kNone = -1;

// Script thread only.
int g_camera = kNone;

void ShowScriptCameras(bool on)
{
    Native(kShowScriptCameras, on, false, 0, true, false, 0);
}
} // namespace

bool LookThrough(const CameraView& view, bool jumps)
{
    if (g_camera != kNone && Native<bool>(kDoesCameraExist, g_camera))
    {
        Native(kSetCameraPlace, g_camera, view.at, jumps);
        Native(kSetCameraTurn, g_camera, view.turn, kZThenXThenY, jumps);
        Native(kSetCameraDegrees, g_camera, view.degrees);
        return true;
    }
    g_camera = Native<int>(kCreateCamera, kScriptedCamera, view.at, view.turn, view.degrees, 0, kZThenXThenY);
    if (g_camera == kNone)
        return false;
    Native(kSetCameraActive, g_camera, true);
    ShowScriptCameras(true);
    return true;
}

void GiveCameraBack()
{
    if (g_camera == kNone)
        return;
    ShowScriptCameras(false);
    if (Native<bool>(kDoesCameraExist, g_camera))
    {
        Native(kSetCameraActive, g_camera, false);
        Native(kDestroyCamera, g_camera, false);
    }
    g_camera = kNone;
}
