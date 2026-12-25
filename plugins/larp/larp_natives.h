#pragma once

#include <cstdint>
#include <cstring>
#include <string>
#include <string_view>
#include <type_traits>

// GTA VI's script natives (the game functions its scripts call), called by their 64-bit hashes. The handlers are found
// in the game image itself: each native's entry stub loads its hash into a register before it checks its arguments.
//
// Natives only run inside one of the game's scripts, on the thread that runs it (larp_script runs our work from
// there): a native that registers what it creates with "the calling script" has nothing to register it with
// otherwise. Called anywhere else, Native() does nothing and returns zero. Another thread's script is never borrowed,
// so the scripts other mods rely on are left alone.

// An entity handle as the script VM passes it (16 bytes, two argument slots).
struct alignas(16) Guid
{
    uint64_t low = 0;
    uint64_t high = 0;

    bool Valid() const { return low != 0 || high != 0; }
    bool operator==(const Guid&) const = default;
};

// A vector as the script VM passes it (16 bytes, two argument slots).
struct alignas(16) Vec3
{
    float x = 0;
    float y = 0;
    float z = 0;
    float pad = 0;
};

// Finds the game image, its natives and the script thread data. Call once larp has mapped the image; false (with
// `problem` saying what is missing) when this build has no natives where they are looked for.
bool NativesInit(std::wstring& problem);

// The game image (null before NativesInit) and its size.
uint8_t* GameBase();
// The game's own data of the thread this runs on, or null.
uint8_t* GameThreadData();
size_t GameSize();

// The first match of `pattern` ("48 8B 05 ? ? ? ? 48 85 C0", ? any byte) in the image's code, or null.
uint8_t* ScanImage(const char* pattern);
// The target of the rip-relative operand at `at` (a 32-bit offset counted from the end of the instruction, which is
// `instructionEnd` bytes past `at`).
uint8_t* RipTarget(const uint8_t* at, int instructionEnd);

// Whether `address` lies in the image's code.
bool InGameCode(const void* address);
// Whether `value` can be the address of something that is aligned to `alignment` bytes.
inline bool PlausiblePointer(uint64_t value, uint64_t alignment)
{
    return value >= 0x10000 && value < 0x7FFFFFFFFFFF && (value & (alignment - 1)) == 0;
}
// Whether the bytes at `at` match `pattern` (as ScanImage takes it); false where they can't be read.
bool MatchesAt(const void* at, const char* pattern);

// The function that runs a native (its entry stub), or null when the game has no native with that hash.
void* NativeHandler(uint64_t hash);
// How many natives were found.
size_t NativeCount();

// Whether this thread is inside one of the game's scripts now.
bool InGameScript();

// While one lives, natives run as one of the game's C++ script threads, from a call frame of the game's "native"
// script module: what natives that build things (CREATE_PED, give item, play anim) need. Only inside a game script. It is
// the same thread each time, until that one ends.
class ScriptCaller
{
public:
    ScriptCaller();
    ~ScriptCaller();
    ScriptCaller(const ScriptCaller&) = delete;
    ScriptCaller& operator=(const ScriptCaller&) = delete;

private:
    void* m_context = nullptr;
    void* m_savedThread = nullptr;
    uintptr_t m_savedTop = 0;
    uintptr_t m_savedCurrent = 0;
    uint8_t m_savedFrame[0x38] = {};
    bool m_framed = false;
    bool m_rethreaded = false;
};

// Whether a ScriptCaller can make natives build things now: the "native" module is loaded and a C++ script thread
// runs. Natives that build things resolve their class ids through that module, and get a wrong class without it.
bool CanBuildThings();

// A new, zeroed script object of class `typeIndex` of the "native" module (inside a ScriptCaller), or null. Field f_N
// is at +0x18 + N; natives take it as ScriptObjectArg.
void* NewScriptObject(int typeIndex);
inline void* ScriptObjectArg(void* object) { return static_cast<uint8_t*>(object) + 0x10; }
template <class T>
void SetScriptField(void* object, size_t field, const T& value)
{
    std::memcpy(static_cast<uint8_t*>(object) + 0x18 + field, &value, sizeof(T));
}

// One native call's arguments and result (32 slots of 8 bytes; 16-byte values take two).
class NativeCall
{
public:
    template <class T>
    void Push(const T& value)
    {
        static_assert(sizeof(T) <= 8 || sizeof(T) == 16);
        int slots = sizeof(T) == 16 ? 2 : 1;
        if (m_count + slots > 32)
            return;
        m_args[m_count] = 0;
        if constexpr (std::is_same_v<T, bool>)
            m_args[m_count] = value ? 1 : 0;
        else
        {
            if (slots == 2)
                m_args[m_count + 1] = 0;
            std::memcpy(&m_args[m_count], &value, sizeof(T));
        }
        m_count += slots;
    }

    bool Invoke(uint64_t hash);

    template <class R>
    R Result() const
    {
        if constexpr (std::is_same_v<R, bool>)
            return (m_result[0] & 0xFF) != 0;
        else
        {
            R out{};
            std::memcpy(&out, m_result, sizeof(R));
            return out;
        }
    }

private:
    // The game's call context: argument pointer, result pointer, argument count.
    uint64_t* m_argPointer = m_args;
    void* m_resultPointer = m_result;
    int32_t m_count = 0;
    uint32_t m_reserved = 0;
    alignas(16) uint64_t m_args[32] = {};
    alignas(16) uint64_t m_result[4] = {};
};

template <class R = void, class... A>
R Native(uint64_t hash, const A&... args)
{
    NativeCall call;
    (call.Push(args), ...);
    bool ran = call.Invoke(hash);
    if constexpr (!std::is_void_v<R>)
        return ran ? call.template Result<R>() : R{};
}

// The game's 32-bit name hash (anim dictionaries and clips, sounds, controls, weapons, script modules).
constexpr uint32_t Joaat(std::string_view text)
{
    uint32_t hash = 0;
    for (char c : text)
    {
        hash += static_cast<uint8_t>(c >= 'A' && c <= 'Z' ? c + ('a' - 'A') : c);
        hash += hash << 10;
        hash ^= hash >> 6;
    }
    hash += hash << 3;
    hash ^= hash >> 11;
    hash += hash << 15;
    return hash;
}
// The game's 64-bit model hash: the first half of MurmurHash3 x64-128 (seed 0) of the lower-case name.
constexpr uint64_t ModelHash(std::string_view name)
{
    auto rotl = [](uint64_t x, int r) { return (x << r) | (x >> (64 - r)); };
    auto fmix = [](uint64_t k)
    {
        k ^= k >> 33;
        k *= 0xff51afd7ed558ccdull;
        k ^= k >> 33;
        k *= 0xc4ceb9fe1a85ec53ull;
        k ^= k >> 33;
        return k;
    };
    auto load = [&](size_t at, size_t count)
    {
        uint64_t value = 0;
        for (size_t i = 0; i < count; i++)
        {
            char c = name[at + i];
            value |= static_cast<uint64_t>(static_cast<uint8_t>(c >= 'A' && c <= 'Z' ? c + ('a' - 'A') : c)) << (8 * i);
        }
        return value;
    };
    constexpr uint64_t c1 = 0x87c37b91114253d5ull, c2 = 0x4cf5ad432745937full;
    uint64_t h1 = 0, h2 = 0;
    size_t length = name.size(), blocks = length / 16;
    for (size_t i = 0; i < blocks; i++)
    {
        uint64_t k1 = load(i * 16, 8) * c1, k2 = load(i * 16 + 8, 8) * c2;
        h1 ^= rotl(k1, 31) * c2;
        h1 = (rotl(h1, 27) + h2) * 5 + 0x52dce729;
        h2 ^= rotl(k2, 33) * c1;
        h2 = (rotl(h2, 31) + h1) * 5 + 0x38495ab5;
    }
    size_t tail = blocks * 16, rest = length - tail;
    if (rest > 8)
        h2 ^= rotl(load(tail + 8, rest - 8) * c2, 33) * c1;
    if (rest > 0)
        h1 ^= rotl(load(tail, rest < 8 ? rest : 8) * c1, 31) * c2;
    h1 ^= length;
    h2 ^= length;
    h1 += h2;
    h2 += h1;
    h1 = fmix(h1);
    h2 = fmix(h2);
    return h1 + h2;
}

// Values the game uses itself: the crop-dusting script's ped, and one from metapeds.psin.
static_assert(ModelHash("cs_kyle") == 0xF096E6B4AAD30EC3ull);
static_assert(ModelHash("cs_kyle_monster") == 0x4C602B0FD4B9212Bull);
