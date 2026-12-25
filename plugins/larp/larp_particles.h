#pragma once

#include "larp_natives.h"

// Playing particle effects (larp_particles.cpp), for the console's `particle` and for scenes. On the script thread, inside
// a game script.

// Where an effect plays: at a place of the world; with `on`, from a bone of that entity (-1: from the whole of it), and it
// goes with it. Turned about its own right, ahead and up, in radians, up first.
struct EffectPlace
{
    Vec3 at;
    Vec3 turn;
    float scale = 1.0f;
    Guid on;
    int bone = -1;
};

// Asks for a dictionary of effects, by its name's hash. True once it is there; ask every frame until then. One the game
// doesn't have never is.
bool EffectsReady(int dictionary);
// Starts an effect. With `loop` it goes on until it is stopped, and this gives its handle: 0 when the dictionary has no
// such effect or it ends by itself. Without, whether it plays isn't told, and nothing can stop it.
int StartEffect(int dictionary, int effect, const EffectPlace& place, bool loop);
// Stops one. The particles that are there live on.
void StopEffect(int loop);
