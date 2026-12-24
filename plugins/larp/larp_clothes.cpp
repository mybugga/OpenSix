// The console's `wear` command: clothes put on the player as the game's own wardrobe does it. An outfit is a handle: the
// player's is copied, the clothes added to the copy (which takes off what they replace), its assets loaded, and the copy
// applied. Clothes are kits of the shared kit library, by the hash of their name.
#include "larp_game_commands.h"

#include <windows.h>

#include <algorithm>
#include <cmath>
#include <memory>
#include <set>
#include <sstream>
#include <utility>
#include <vector>

#include "../opensix_asi/mods_redirect.h"
#include "larp_console.h"
#include "larp_console_text.h"
#include "larp_names.h"
#include "larp_natives.h"
#include "larp_script.h"

namespace
{
constexpr uint64_t kGetPlayerPed = 0x2DFE46C8D8A0DAA1ull;
constexpr uint64_t kCreateOutfit = 0xF3C87E2F9F2FF6B1ull, kReleaseOutfit = 0x8D7FC24751107432ull, kAddItem = 0x702229C7017811F7ull,
    kCaptureOutfit = 0xB50C7619AE6B8700ull, kPreloadOutfit = 0x7CB2C44217AD78A0ull, kApplyOutfit = 0xCB938A84ADA7AA53ull,
    kIsWearing = 0xB9548C32BD16DC09ull;
constexpr uint64_t kDoesEntityExist = 0xD1F0E9882BD42914ull, kGetEntityModel = 0x6DEF2C9A2589560Cull,
    kGetEntityCoords = 0x6C660BB25792A0F9ull, kIsLoadingScreenActive = 0x6F9A64F38E2B40A7ull;
// The class of the task object loading and applying return, a type id of the game's "native" script module.
constexpr int kOutfitTask = 2783;
constexpr ULONGLONG kLoadMs = 2500, kSettleMs = 6000, kWaitMs = 20000;
constexpr int kNone = -1;
// How many clothes `wear list` asks the game about in a frame.
constexpr size_t kAsksAFrame = 200;
// Frames this far apart are a pause, or a save being loaded when the player is further (in metres) from where they were
// after it than their speed explains.
constexpr ULONGLONG kGapMs = 5000;
constexpr float kSamePlace = 0.05f;

struct Change
{
    int stage = 0;
    int outfit = kNone;
    // Whether the ped's own clothes were remembered for this change, and the loads there had been when it started.
    bool remembered = false;
    int loads = 0;
    Guid ped;
    uint64_t model = 0;
    ULONGLONG since = 0, posted = GetTickCount64();
};

// All on the script thread, where jobs run and expire.
// What each ped the player has been wore before its first `wear`; kept until `wear off` has put it back on, the ped is
// gone, or a save is loaded (OutfitFrame): its handle can be another ped's then.
struct Before
{
    Guid ped;
    uint64_t model;
    int outfit;
};
std::vector<Before> g_before;
// How many loads were seen. Outfits from before one are neither used nor released: their handles can be others' by now.
int g_loads = 0;
bool g_asking = false;
// The last frame's time, and where the player was in it (when there was one worth watching) and how far they had come.
ULONGLONG g_frameAt = 0;
bool g_watched = false;
Vec3 g_place;
float g_moved = 0;
// The change being made: a second one would start from the same clothes and drop the first's.
Change* g_changing = nullptr;

Guid Player()
{
    return Native<Guid>(kGetPlayerPed, false);
}

bool Exists(const Guid& ped)
{
    return ped.Valid() && Native<bool>(kDoesEntityExist, ped);
}

uint64_t ModelOf(const Guid& ped)
{
    return Native<uint64_t>(kGetEntityModel, ped);
}

// Whether a handle is still the ped it was.
bool Same(const Guid& ped, uint64_t model)
{
    return Exists(ped) && ModelOf(ped) == model;
}

float Distance(const Vec3& a, const Vec3& b)
{
    return std::hypot(a.x - b.x, a.y - b.y, a.z - b.z);
}

void Release(int& outfit)
{
    if (outfit != kNone)
        Native(kReleaseOutfit, outfit);
    outfit = kNone;
}

// A copy of what a ped wears; kNone when the game doesn't give it.
int Capture(const Guid& ped)
{
    int outfit = Native<int>(kCreateOutfit);
    if (!Native<bool>(kCaptureOutfit, ped, outfit))
        Release(outfit);
    return outfit;
}

// The place in the list of what a ped wore before; the list's end for none.
std::vector<Before>::iterator BeforeOf(const Guid& ped)
{
    return std::find_if(g_before.begin(), g_before.end(), [&](const Before& before) { return before.ped == ped; });
}

// Ends a change; what the player wore before is only let go of once it is back on, or when nothing was put on.
void End(Change& change)
{
    if (g_changing != &change)
        return;
    g_changing = nullptr;
    // That the ped is gone can be all that is seen of a load.
    if (change.loads != g_loads || !Same(change.ped, change.model))
        return;
    if (change.remembered && change.stage < 2)
        ForgetOutfit(change.ped);
    if (std::none_of(g_before.begin(), g_before.end(), [&](const Before& before) { return before.outfit == change.outfit; }))
        Release(change.outfit);
}

// The outfit to put on: what the player wears with `kit`, or (zero) what they wore before. False, said why, for none.
bool Prepare(Change& change, uint32_t kit, const std::wstring& label)
{
    auto before = BeforeOf(change.ped);
    if (kit == 0)
    {
        if (before == g_before.end())
        {
            ConsolePrint(Tone::Error, L"Nothing to go back to: no clothes put on since a save was loaded.");
            return false;
        }
        change.outfit = before->outfit;
        return true;
    }
    if (before == g_before.end())
        if (int worn = Capture(change.ped); worn != kNone)
        {
            g_before.push_back({change.ped, change.model, worn});
            change.remembered = true;
        }
    change.outfit = BeforeOf(change.ped) == g_before.end() ? kNone : Capture(change.ped);
    if (change.outfit == kNone)
    {
        ConsolePrint(Tone::Error, L"The game didn't give what you wear.");
        return false;
    }
    uint64_t item = static_cast<uint64_t>(kit) | static_cast<uint64_t>(Joaat("base")) << 32;
    if (!Native<bool>(kAddItem, change.outfit, item))
    {
        ConsolePrint(Tone::Error, L"%s (0x%08X) isn't clothes the game knows.", label.c_str(), kit);
        return false;
    }
    return true;
}

void SayTooLate()
{
    ConsolePrint(Tone::Error, L"The game's scripts didn't get to changing your clothes.");
}

// One step of a change; true when it is over.
bool Step(Change& change, uint32_t kit, const std::wstring& label)
{
    ULONGLONG now = GetTickCount64();
    if (change.stage < 2 && now - change.posted > kWaitMs)
    {
        SayTooLate();
        return true;
    }
    if (change.stage == 0)
    {
        if (g_changing)
        {
            ConsolePrint(Tone::Error, L"Your clothes are still being changed: try again in a moment.");
            return true;
        }
        if (!CanBuildThings())
            return false;
        change.ped = Player();
        if (!Exists(change.ped))
            return false;
        g_changing = &change;
        change.loads = g_loads;
        change.model = ModelOf(change.ped);
        if (!Prepare(change, kit, label))
            return true;
        Native<uint64_t>(kPreloadOutfit, change.outfit, 0, kOutfitTask);
        change.since = now;
        change.stage = 1;
        return false;
    }
    // The ped can be gone: the player plays as another model, or loaded a save.
    if (change.loads != g_loads || !(Player() == change.ped) || !Same(change.ped, change.model))
    {
        ConsolePrint(Tone::Error, L"You are someone else now: your clothes were left as they are.");
        return true;
    }
    if (change.stage == 1)
    {
        if (now - change.since < kLoadMs || !CanBuildThings())
            return false;
        Native<uint64_t>(kApplyOutfit, change.ped, change.outfit, 0, kOutfitTask);
        if (kit == 0)
            if (auto before = BeforeOf(change.ped); before != g_before.end())
                g_before.erase(before);
        change.since = now;
        change.stage = 2;
        return false;
    }
    bool worn = kit != 0 && Native<bool>(kIsWearing, change.ped, kit);
    // The apply may still be reading the outfit when the clothes first count as worn.
    if (now - change.since < (worn ? kLoadMs : kSettleMs))
        return false;
    if (kit == 0)
        ConsolePrint(Tone::Good, L"Back to what you wore before.");
    else if (worn)
        ConsolePrint(Tone::Good, L"You wear %s until a save is loaded; wear off gives you back your own clothes.", label.c_str());
    else
        ConsolePrint(Tone::Error, L"The game didn't put %s (0x%08X) on you.", label.c_str(), kit);
    return true;
}

// The kit a word names, by name or as 0x...; zero for a hash that isn't one.
uint32_t KitOf(const std::wstring& word)
{
    if (word.size() < 2 || word[0] != L'0' || (word[1] != L'x' && word[1] != L'X'))
        return Joaat(ToUtf8(word));
    bool hash = word.size() > 2 && word.size() <= 10 && word.find_first_not_of(L"0123456789abcdefABCDEF", 2) == std::wstring::npos;
    return hash ? static_cast<uint32_t>(wcstoul(word.c_str() + 2, nullptr, 16)) : 0;
}

// Puts `kit` on the player, or (zero) what they wore before.
void Wear(uint32_t kit, const std::wstring& label)
{
    auto change = std::make_shared<Change>();
    PostJob([=]
    {
        if (!Step(*change, kit, label))
            return false;
        End(*change);
        return true;
    }, 2 * kWaitMs, [=]
    {
        End(*change);
        SayTooLate();
    });
}

struct Kit
{
    uint32_t hash;
    std::wstring name;
};

// The clothes `wear list` asks about: the addon ones, and those of kits.txt in the console folder ("1DF5D547 name" lines).
std::vector<Kit> KitsToAsk()
{
    std::vector<Kit> kits;
    std::set<uint32_t> known;
    auto add = [&](uint32_t hash, const std::wstring& name)
    {
        if (hash && known.insert(hash).second)
            kits.push_back({hash, name});
    };
    for (const std::wstring& name : NamesOf(NameKind::Clothes))
        add(Joaat(ToUtf8(name)), name);
    std::wistringstream lines(ReadText(ConsoleFolder() + L"\\kits.txt"));
    for (std::wstring line; std::getline(lines, line);)
    {
        line.erase(line.find_last_not_of(L"\r ") + 1);
        std::vector<std::wstring> words = SplitWords(line);
        if (!words.empty())
            add(static_cast<uint32_t>(wcstoul(words[0].c_str(), nullptr, 16)), words.size() > 1 ? words[1] : L"");
    }
    return kits;
}

struct Asking
{
    std::vector<Kit> kits;
    size_t next = 0;
    int worn = 0, loads = 0;
    Guid ped;
    uint64_t model = 0;
};

// Asks about some of the clothes; true when there are none left or the ped isn't the one the list started with.
bool Ask(Asking& asking)
{
    Guid ped = Player();
    if (asking.next == 0)
    {
        if (g_changing || g_asking)
        {
            ConsolePrint(Tone::Error, L"Your clothes are still being changed or listed: try again in a moment.");
            return true;
        }
        if (!Exists(ped))
        {
            ConsolePrint(Tone::Error, L"There is no player to ask about yet.");
            return true;
        }
        g_asking = true;
        asking.ped = ped;
        asking.model = ModelOf(ped);
        asking.loads = g_loads;
    }
    else if (g_changing || asking.loads != g_loads || !(ped == asking.ped) || !Same(ped, asking.model))
    {
        g_asking = false;
        ConsolePrint(Tone::Error, L"You or your clothes changed: the list isn't complete.");
        return true;
    }
    size_t end = std::min(asking.next + kAsksAFrame, asking.kits.size());
    for (; asking.next < end; asking.next++)
    {
        const Kit& kit = asking.kits[asking.next];
        if (!Native<bool>(kIsWearing, ped, kit.hash))
            continue;
        ConsolePrint(Tone::Text, L"0x%08X %s", kit.hash, kit.name.c_str());
        asking.worn++;
    }
    if (end < asking.kits.size())
        return false;
    g_asking = false;
    ConsolePrint(Tone::Good, L"You wear %d of the %d clothes asked about.", asking.worn, static_cast<int>(end));
    return true;
}

// Says which clothes the player wears, asking the game about some of them each frame. Changes nothing.
void ListWorn()
{
    auto asking = std::make_shared<Asking>();
    asking->kits = KitsToAsk();
    PostJob([=] { return Ask(*asking); }, 60000, [=]
    {
        if (asking->next)
            g_asking = false;
        ConsolePrint(Tone::Error, L"The game's scripts stopped: the list isn't complete.");
    });
}

// Whether a save was loaded since the last frame.
bool Loaded(ULONGLONG gap)
{
    if (Native<bool>(kIsLoadingScreenActive))
        return true;
    if (gap < kGapMs)
        return false;
    Guid player = Player();
    if (!g_watched || !Exists(player))
        return true;
    return Distance(Native<Vec3>(kGetEntityCoords, player, false), g_place) > kSamePlace + 2 * g_moved;
}
} // namespace

void ForgetOutfit(const Guid& ped)
{
    auto before = BeforeOf(ped);
    if (before == g_before.end())
        return;
    // A change putting it back on still holds it, and lets go of it when it ends.
    int outfit = before->outfit;
    g_before.erase(before);
    if (!g_changing || g_changing->outfit != outfit)
        Release(outfit);
}

void OutfitFrame()
{
    ULONGLONG now = GetTickCount64(), gap = now - g_frameAt;
    g_frameAt = now;
    if (g_before.empty() && !g_changing && !g_asking)
    {
        g_watched = false;
        return;
    }
    if (Loaded(gap))
    {
        g_loads++;
        ModsLogLine(L"Console: a save was loaded (%s), the clothes worn before are forgotten",
            gap < kGapMs ? L"loading screen" : (L"no frames for " + std::to_wstring(gap) + L" ms").c_str());
        g_before.clear();
        g_watched = false;
        return;
    }
    // Not released, as in End.
    std::erase_if(g_before, [](const Before& before) { return !Same(before.ped, before.model); });
    Guid player = Player();
    bool watched = std::exchange(g_watched, Exists(player));
    if (!g_watched)
        return;
    Vec3 at = Native<Vec3>(kGetEntityCoords, player, false);
    g_moved = watched && gap < kGapMs ? Distance(at, g_place) : 0;
    g_place = at;
}

void WearCommand(const Args& args)
{
    std::wstring why;
    if (!GameReady(why))
    {
        ConsolePrint(Tone::Error, L"That needs the game, which isn't ready: %s.", why.c_str());
        return;
    }
    const std::wstring& word = args[0];
    if (SameText(word, L"off"))
        Wear(0, word);
    else if (SameText(word, L"list"))
        ListWorn();
    else if (uint32_t kit = KitOf(word))
        Wear(kit, word);
    else
        ConsolePrint(Tone::Error, L"%s is no kit: write its name, or its hash as 0x and up to eight digits.", word.c_str());
}
