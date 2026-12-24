#pragma once

#include <cstdint>
#include <string>

// The objects of the game's scripts live in memory the game tidies up: an object nobody holds is freed, or moved
// elsewhere, and its old place given to another one. The game's own code holds an object by a handle, and gets its
// place from the handle table, which the tidying up keeps right. A native's result is only its place at that moment.

// Finds the game's handle functions. Call after NativesInit; false with a reason when they aren't where they're known.
bool ObjectsInit(std::wstring& problem);

// Holds one script object for as long as it exists.
class HeldObject
{
public:
    HeldObject() {}
    ~HeldObject();
    HeldObject(const HeldObject&) = delete;
    HeldObject& operator=(const HeldObject&) = delete;

    // Holds `object`, right after the native that returned it and inside the same ScriptCaller.
    void Hold(uint64_t object);
    // Where the object is now; 0 when nothing is held.
    uint64_t Place() const;
    // For the log: by which handle it is held and whether it was moved since.
    std::wstring State() const;

private:
    uint64_t m_object = 0;
    void* m_table = nullptr;
    int m_handle = -1;
};
