// The console's `animwalk`: the player walks, runs and stands with animations of OpenSix's builder. The game moves them as
// ever, by keys or pad, up stairs and along walls; the clips only replace how they look meanwhile. They play beside that
// movement, with the whole body, without their own way and as fast as the player goes.
#include "larp_animations.h"

#include <windows.h>

#include <algorithm>
#include <cmath>
#include <iterator>
#include <memory>
#include <utility>

#include "larp_console.h"
#include "larp_console_text.h"
#include "larp_game_commands.h"
#include "larp_script.h"

namespace
{
constexpr uint64_t kGetEntitySpeed = 0x5ACC207E04945AEFull, kIsPedOnFoot = 0x4C80A64DFE011982ull, kIsPlayerFreeAiming = 0xB41E31626C906982ull,
    kClearSecondaryTask = 0x06DF28F8E8931309ull, kIsLoadingScreenActive = 0x6F9A64F38E2B40A7ull;
// Whether a ped jumps, falls, climbs, vaults, swims, tumbles or gets up, and whether it fights (ped, in which ways, with
// which move: -1 and 0 for any): the game's own clips show these.
constexpr uint64_t kDoesOther[] = {0xFF5F4068312543A6ull, 0x0E3B205C046D5EFDull, 0xB74019DCAC1734B0ull, 0x0A8CF4A1EE838F2Eull, 0xED6A4B3D621CD89Cull,
    0xA7E3A4AAB81B1688ull, 0x0D0FF113D58B1E2Aull};
constexpr uint64_t kFights = 0x0667F0282335E6E2ull;

// The game's body mask of everything but a clip's own way.
constexpr char kNoMover[] = "NoMover_filter";

// Metres per second: below the first the player stands; the others are for clips that stay on the spot.
constexpr float kStands = 0.3f, kWalks = 1.5f, kRuns = 4.0f;
constexpr float kSlowest = 0.5f, kFastest = 2.0f, kSameSpeed = 0.15f, kMargin = 0.1f, kBlend = 0.2f;
constexpr unsigned kLongestMs = 24 * 60 * 60 * 1000, kLeastMs = 300;

// A clip, and the speed at which it is right; 0 when it isn't one to go with.
struct Gait
{
    Playing playing;
    float speed = 0;
};

struct Walk
{
    Gait walk, run, idle;       // no clip (0): the game's own
    const Gait* now = nullptr;  // what plays, how fast, and since when
    float rate = 1;
    ULONGLONG since = 0;
};

// The walk that is on, if any. Script thread only.
std::shared_ptr<Walk> g_walk;

bool ReadGait(const std::wstring& name, float usual, Gait& gait)
{
    std::optional<Scene> scene = SceneNamed(name);
    if (!scene)
        return false;
    gait.playing = {{}, NameHash(scene->dictionary), NameHash(scene->peds[0].clip)};
    gait.speed = usual > 0 && scene->walks > 0 ? scene->walks : usual;
    if (!gait.playing.clip)
        ConsolePrint(Tone::Error, L"In %s you do nothing.", name.c_str());
    return gait.playing.clip != 0;
}

// The clip for what the player does now; null where the game's own is to be seen.
const Gait* GaitFor(const Walk& walk, const Guid& player, float speed)
{
    if (!Native<bool>(kIsPedOnFoot, player) || Native<bool>(kIsPlayerFreeAiming, PlayerIndex()) ||
        std::any_of(std::begin(kDoesOther), std::end(kDoesOther), [&](uint64_t does) { return Native<bool>(does, player); }) || Native<bool>(kFights, player, -1, 0))
        return nullptr;
    if (speed < kStands)
        return walk.idle.playing.clip ? &walk.idle : nullptr;
    // (Half way between the two, and not back and forth there.)
    float runs = (walk.walk.speed + walk.run.speed) / 2 * (walk.now == &walk.run ? 1 - kMargin : 1 + kMargin);
    return walk.run.playing.clip && speed > runs ? &walk.run : &walk.walk;
}

void Stop(Walk& walk)
{
    if (walk.now)
        Native(kClearSecondaryTask, Player());
    walk.now = nullptr;
}

// One frame of a walk. True when it is over.
bool Step(const std::shared_ptr<Walk>& walk)
{
    if (g_walk != walk)
        return true;
    if (Native<bool>(kIsLoadingScreenActive))
    {
        walk->now = nullptr;
        return false;
    }
    Guid player = Player();
    float speed = Native<float>(kGetEntitySpeed, player);
    const Gait* gait = GaitFor(*walk, player, speed);
    if (!gait)
    {
        Stop(*walk);
        return false;
    }
    auto played = [&](const Gait& by) { return Playing{player, by.playing.dictionary, by.playing.clip}; };
    float rate = gait->speed > 0 ? std::clamp(speed / gait->speed, kSlowest, kFastest) : 1.0f;
    if (gait == walk->now && (GetTickCount64() - walk->since < kLeastMs || (IsPlaying(played(*gait)) && std::abs(rate - walk->rate) <= kSameSpeed * walk->rate)))
        return false;
    if (!DictionaryReady(gait->playing.dictionary))
        return false;
    PlaySettings settings;
    settings.play = kPlayLoop;
    settings.task = kTaskBesideMovement;
    settings.mask = Joaat(kNoMover);
    settings.speed = rate;
    settings.blendIn = settings.blendOut = kBlend;
    // A clip's speed can't be changed while it plays: it starts again where it is. A run comes in at the walk's step too.
    float phase = walk->now && walk->now->speed > 0 && gait->speed > 0 ? ClipPhase(played(*walk->now)) : 0.0f;
    if (!StartClip(played(*gait), settings, nullptr, phase))
        return false;
    walk->now = gait;
    walk->rate = rate;
    walk->since = GetTickCount64();
    return false;
}
} // namespace

bool EndWalk()
{
    std::shared_ptr<Walk> walk = std::exchange(g_walk, nullptr);
    if (walk)
        Stop(*walk);
    return walk != nullptr;
}

void WalkCommand(const Args& args)
{
    if (!GameNow())
        return;
    if (args.size() == 1 && SameText(args[0], L"off"))
    {
        PostJob([]
        {
            ConsolePrint(Tone::Good, EndWalk() ? L"You walk as the game has it again." : L"You walk as the game has it.");
            return true;
        });
        return;
    }
    auto walk = std::make_shared<Walk>();
    if (!ReadGait(args[0], kWalks, walk->walk))
        return;
    for (size_t i = 1; i < args.size(); i += 2)
    {
        bool run = SameText(args[i], L"run");
        if (i + 1 == args.size() || (!run && !SameText(args[i], L"idle")))
        {
            ConsolePrint(Tone::Error, L"Use: animwalk <walk> [run <run>] [idle <idle>], or animwalk off");
            return;
        }
        if (!ReadGait(args[i + 1], run ? kRuns : 0, run ? walk->run : walk->idle))
            return;
    }
    PostJob([walk]
    {
        for (const Gait* gait : {&walk->walk, &walk->run, &walk->idle})
            if (gait->playing.clip && !DictionaryExists(gait->playing.dictionary))
            {
                ConsolePrint(Tone::Error, L"The game doesn't have all of these yet: it takes in new animations when it starts.");
                return true;
            }
        EndScene();
        EndWalk();
        g_walk = walk;
        PostJob([walk] { return Step(walk); }, kLongestMs);
        ConsolePrint(Tone::Good, L"Now you walk with your own animation. animwalk off ends it.");
        return true;
    });
}
