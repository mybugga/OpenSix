#pragma once

#include "larp_natives.h"

// A camera of the console's own that the game shows the world through (larp_camera.cpp), for scenes. On the script thread,
// inside a game script.

// What a camera sees: turned about its own right, ahead and up, in radians, up first; without a turn it looks north. The
// degrees are those from the lower edge of the picture to the upper one.
struct CameraView
{
    Vec3 at;
    Vec3 turn;
    float degrees = 50.0f;
};

// Shows the world through the camera from now on, or moves it; `jumps` says that it didn't come there on a way. False when
// the game makes no camera.
bool LookThrough(const CameraView& view, bool jumps);
// The player's own camera again. Does nothing when that is on.
void GiveCameraBack();
