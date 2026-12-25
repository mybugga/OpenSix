// The console's `particle` command: plays the game's particle effects and the ones addons bring. Natives and their
// arguments as the game's code reads them (game_scarlett_master 930.048.020). An effect lives in a dictionary (.zpt),
// which has to be asked for from inside a game script: the dictionary is noted among the calling script's resources, and
// the game crashes (+0x446BBB8) when there is no such script.
#include "larp_particles.h"

#include <windows.h>

#include <memory>

#include "larp_console.h"
#include "larp_console_text.h"
#include "larp_game_commands.h"
#include "larp_names.h"
#include "larp_script.h"

namespace
{
constexpr uint64_t kGetPlayerPed = 0x2DFE46C8D8A0DAA1ull, kGetEntityCoords = 0x6C660BB25792A0F9ull,
    kGetForwardVector = 0xA44F6468DBED263Full, kGetGroundZ = 0xE1CEBD1DD4CBAE05ull, kIsLoadingScreenActive = 0x6F9A64F38E2B40A7ull;
constexpr uint64_t kRequestDictionary = 0x43F2B1700D4DCAC4ull, kHasDictionaryLoaded = 0x6EC70A299A448D0Dull,
    kUseDictionary = 0x3DCB22ED5EF24F80ull;
// The first two (effect, position, rotation, scale, 0, 0, 0, 1, 0), the others (effect, entity, bone, offset, rotation,
// scale, 0, 0, 0, 1, 0). Those that play give nothing back, whether it started or not.
constexpr uint64_t kPlayAt = 0xAEF262DAD70A4BA1ull, kLoopAt = 0x98DF1D7AC33CD18Cull, kPlayOn = 0x57CE79C1E5D77DA6ull, kLoopOn = 0x4F8D9BFB6F7973B3ull;
constexpr uint64_t kDoesLoopExist = 0x9E1770D5622A500Aull, kStopLoop = 0xF774ECC4DD68F0C5ull;

constexpr unsigned kLoadMs = 10000;
constexpr float kInFront = 2.0f, kPlayerHeight = 1.0f, kLargestScale = 50.0f;
constexpr size_t kListed = 40;

// Script thread only.
std::vector<int> g_loops;
// Counts stops: a loop whose dictionary was still loading at one doesn't start after it.
int g_stops = 0;

struct Request
{
    std::wstring dictionary;
    std::wstring effect;
    float scale = 1.0f;
    bool loop = false;
};

// On the ground in front of the player; at the height of their feet where no ground is found.
Vec3 PlaceInFront()
{
    Guid player = Native<Guid>(kGetPlayerPed, false);
    Vec3 at = Native<Vec3>(kGetEntityCoords, player, false), forward = Native<Vec3>(kGetForwardVector, player);
    at.x += forward.x * kInFront;
    at.y += forward.y * kInFront;
    alignas(16) float ground[4] = {};
    at.z = Native<int>(kGetGroundZ, at, 1, reinterpret_cast<uint64_t>(ground)) == 1 ? ground[0] : at.z - kPlayerHeight;
    return at;
}

void StopLoops()
{
    for (int loop : g_loops)
        StopEffect(loop);
    g_loops.clear();
    g_stops++;
}

void Start(const Request& request)
{
    int loop = StartEffect(static_cast<int>(Joaat(ToUtf8(request.dictionary))), static_cast<int>(Joaat(ToUtf8(request.effect))), {PlaceInFront(), {}, request.scale},
        request.loop);
    const wchar_t *dictionary = request.dictionary.c_str(), *name = request.effect.c_str();
    if (!request.loop)
        ConsolePrint(Tone::Good, L"Played %s / %s in front of you.", dictionary, name);
    else if (!loop)
        ConsolePrint(Tone::Error, L"The game doesn't loop %s / %s. Try it without loop.", dictionary, name);
    else
    {
        g_loops.push_back(loop);
        ConsolePrint(Tone::Good, L"%s / %s runs in front of you until particle stop.", dictionary, name);
    }
}

void Load(const Request& request)
{
    struct State
    {
        bool asked = false;
        int stops = 0;
    };
    auto state = std::make_shared<State>();
    PostJob([request, state]
    {
        if (!state->asked)
            *state = {true, g_stops};
        else if (request.loop && state->stops != g_stops)
            return true;
        if (!EffectsReady(static_cast<int>(Joaat(ToUtf8(request.dictionary)))))
            return false;
        Start(request);
        return true;
    }, kLoadMs, [request, state]
    {
        if (state->asked)
            ConsolePrint(Tone::Error, L"The particle dictionary %s didn't load (is it in the game?).", request.dictionary.c_str());
        else
            ConsolePrint(Tone::Error, L"The game's scripts can't play effects yet.");
    });
}

void List(const std::wstring& text)
{
    size_t found = 0;
    std::wstring wanted = Lower(text);
    for (const Name& name : KnownNames())
    {
        if (name.kind != NameKind::Particle || Lower(name.name + L" " + name.extra).find(wanted) == std::wstring::npos)
            continue;
        if (found++ < kListed)
            ConsolePrint(Tone::Text, L"%s %s%s", name.name.c_str(), name.extra.c_str(), name.source.empty() ? L"" : L"  (addon)");
    }
    if (found > kListed)
        ConsolePrint(Tone::Text, L"%zu effects in all. particle list <text> shows fewer.", found);
    else if (!found)
        ConsolePrint(Tone::Text, L"No effect known here is named like that. The game may still have it.");
}

// The effect the words ask for; false (saying why) when they don't.
bool Read(const Args& args, Request& request)
{
    size_t first = request.loop ? 1 : 0;
    if (args.size() < first + 2)
    {
        ConsolePrint(Tone::Error, L"Use: particle %s<dictionary> <effect> [scale]", request.loop ? L"loop " : L"");
        return false;
    }
    request.dictionary = args[first];
    request.effect = args[first + 1];
    if (args.size() == first + 2)
        return true;
    if (ParseFloat(args[first + 2], request.scale) && request.scale > 0 && request.scale <= kLargestScale)
        return true;
    ConsolePrint(Tone::Error, L"The scale is a number up to %.0f (1 is the effect's own size).", kLargestScale);
    return false;
}
} // namespace

bool EffectsReady(int dictionary)
{
    Native(kRequestDictionary, dictionary);
    return Native<bool>(kHasDictionaryLoaded, dictionary);
}

int StartEffect(int dictionary, int effect, const EffectPlace& place, bool loop)
{
    // Holds for the next start only.
    Native(kUseDictionary, dictionary);
    if (place.on.Valid())
        return Native<int>(loop ? kLoopOn : kPlayOn, effect, place.on, place.bone, place.at, place.turn, place.scale, 0, 0, 0, 1, 0);
    return Native<int>(loop ? kLoopAt : kPlayAt, effect, place.at, place.turn, place.scale, 0, 0, 0, 1, 0);
}

void StopEffect(int loop)
{
    if (Native<bool>(kDoesLoopExist, loop))
        Native(kStopLoop, loop, 0);
}

void ParticleCommand(const Args& args)
{
    if (SameText(args[0], L"list"))
    {
        List(args.size() > 1 ? args[1] : L"");
        return;
    }
    if (!GameNow())
        return;
    if (SameText(args[0], L"stop"))
    {
        PostJob([]
        {
            size_t count = g_loops.size();
            StopLoops();
            ConsolePrint(Tone::Good, count ? L"Stopped %zu." : L"No effect from here is running.", count);
            return true;
        });
        return;
    }
    Request request;
    request.loop = SameText(args[0], L"loop");
    if (Read(args, request))
        Load(request);
}

void ParticleFrame()
{
    if (!g_loops.empty() && Native<bool>(kIsLoadingScreenActive))
        StopLoops();
}
