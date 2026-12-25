// Tests the console's `anim`, `stopanim` and `near` commands (larp/larp_animations.cpp) on a made-up game; scene_test.cpp
// has those of `animscene`, walk_test.cpp those of `animwalk`.
#include "made_up_game.h"

#include <windows.h>

#include <algorithm>
#include <cstdio>

namespace
{
constexpr uint64_t kPed = 11, kCar = 50;
constexpr uint32_t kDictionary = Joaat("builder_open"), kClip = Joaat("open");
const Played kNone{};

void Forget()
{
    g_game.lines.clear();
    g_game.calls.clear();
    g_game.copied.clear();
}

void Anim(const Args& words)
{
    Args args{L"builder_open", L"open"};
    args.insert(args.end(), words.begin(), words.end());
    Forget();
    AnimCommand(args);
    Frames(1000);
}

bool Refused(const Args& words, const wchar_t* why)
{
    Anim(words);
    return Said(why, Tone::Error) && g_game.calls.empty();
}

const Played& Call()
{
    return g_game.calls.size() == 1 ? g_game.calls[0] : kNone;
}

void NearYou(const Args& args)
{
    Forget();
    NearCommand(args);
    Frames(1);
}
} // namespace

int main()
{
    g_game.models = {{"player_one", Kind::Ped}, {"somebody", Kind::Ped}, {"prop_chest", Kind::Object}, {"prop_far", Kind::Object}, {"bison", Kind::Vehicle}};
    g_game.clips["builder_open"] = {"open", "open_chest"};
    g_game.things = {{kYou, {Kind::Ped, "player_one", {10, 20, 5}, {0, 0, kQuarter}}}, {kPed, {Kind::Ped, "somebody", {10, 23, 5}}},
        {kCar, {Kind::Vehicle, "bison", {10, 26, 4.5f}}}, {60, {Kind::Object, "prop_far", {10, 100, 4}}}};
    const std::wstring file = L"builder_open.txt";

    g_game.framesToLoad = 5;
    Anim({});
    Check("anim: plays on you once its dictionary has loaded", Said(L"Playing builder_open / open.", Tone::Good) && Call().entity == Guid{kYou} && Call().dictionary == kDictionary && Call().clip == kClip);
    Check("anim: from its start, whole, once, with the whole body", Call().phase == 0 && Call().speed == 1 && Call().weight == 1 && Call().duration == -1 && Call().unknown48 == -1 &&
        Call().blendIn == 0.125f && Call().blendOut == 0.125f && !Call().mask && !Call().play && !Call().task && !Call().limbs && !Call().physics);

    Anim({L"LOOP", L"keep", L"untilmove", L"speed", L"1.5", L"blend", L"0.5"});
    Check("anim: loop, keep, untilmove, speed and blend", Said(L"(looping)", Tone::Good) && Call().play == 3 && Call().task == 2 && !Call().limbs && Call().speed == 1.5f &&
        Call().blendIn == 0.5f && Call().blendOut == 0.5f);
    Anim({L"walk"});
    Check("anim: walk leaves you the legs", Call().mask == 0xD89921AE && Call().task == 1 && Call().limbs == 0x8000 && !Call().play);
    Anim({L"rightarm", L"loop"});
    Check("anim: an arm alone", Call().mask == 0xE0D61CDC && Call().task == 1 && Call().play == 1);
    Anim({L"mask", L"NoMover_filter"});
    Check("anim: one of the game's masks by name", Call().mask == 0x30DFE311 && Call().task == 1);
    Anim({L"loop", L"flags", L"0x200000004", L"8", L"0x10", L"33"});
    Check("anim: flags are set besides", Call().play == 0x200000005 && Call().task == 8 && Call().limbs == 16 && Call().physics == 33);

    g_game.files[file] = L"scene 2 builder_open 30 61\nplays 1 1 32768 2 BONEMASK_HEADONLY 0.5 0.25 1\nped ped1 open player_story000_01 stands 0 0 0 0\n";
    Anim({});
    Check("anim: without words as it was made to be played", Call().play == 1 && Call().task == 1 && Call().limbs == 0x8000 && Call().physics == 2 && Call().mask == 0x2992A656 &&
        Call().speed == 0.5f && Call().blendIn == 0.25f && Call().blendOut == 1);
    Check("anim: aim at something first", Refused({L"on", L"aimed"}, L"Aim at something"));
    g_game.aimed = kPed;
    Anim({L"on", L"aimed"});
    Check("anim: who plays it changes nothing of how", Call().entity == Guid{kPed} && Call().play == 1 && Call().mask == 0x2992A656);
    Anim({L"keep"});
    Check("anim: words replace what it was made with", Call().play == 2 && !Call().mask && Call().speed == 1);
    g_game.files[file] = L"scene 2 builder_open 30 61\nplays 1 1 x 2 - 0.5 0.25 1\n";
    Anim({});
    Check("anim: a damaged file is no help", Call().play == 0 && Call().speed == 1);
    g_game.files.clear();

    Check("anim: nothing spawned is left", Refused({L"on", L"last"}, L"Nothing spawned from here is left."));
    Guid chest;
    Spawn(Kind::Object, L"prop_chest", [](Kind, uint64_t) { return Place{{8, 20, 4}, 0}; }, [&](const Guid& entity, Kind) { chest = entity; }, [] {}, true);
    Frames(10);
    g_game.things[chest.low].turn.z = kQuarter + 0.5f;
    Forget();
    AnimCommand({L"builder_open", L"open_chest", L"on", L"last"});
    Frames(100);
    Check("anim: an object plays its clip where it is", Said(L"Playing builder_open / open_chest.", Tone::Good) && Call().entity == chest && !Call().play);

    g_game.cleared.clear();
    g_game.secondCleared.clear();
    StopAnimCommand({});
    Frames(2);
    Check("stopanim: ends what you, the ped and the object play, and nothing else that the ped does", g_game.cleared == std::vector<uint64_t>{kYou} &&
        g_game.secondCleared == std::vector<uint64_t>{kPed} && g_game.stopped == std::vector<uint64_t>{chest.low});

    Check("anim: unknown words", Refused({L"lop"}, L"doesn't know \"lop\""));
    Check("anim: on nobody", Refused({L"on"}, L"on last") && Refused({L"on", L"me"}, L"on last"));
    Check("anim: speeds that are none", Refused({L"speed"}, L"speed") && Refused({L"speed", L"0"}, L"speed") && Refused({L"speed", L"nan"}, L"speed") && Refused({L"speed", L"11"}, L"speed"));
    Check("anim: blends that are none", Refused({L"blend", L"-1"}, L"blend") && Refused({L"blend", L"walk"}, L"blend"));
    Check("anim: flags that are none", Refused({L"flags", L"1", L"2", L"3"}, L"four numbers") && Refused({L"flags", L"1", L"-2", L"3", L"4"}, L"four numbers"));
    Check("anim: a mask without a name", Refused({L"mask"}, L"body masks"));

    Forget();
    AnimCommand({L"builder_shut", L"open"});
    Frames(3);
    Check("anim: a dictionary the game doesn't have", Said(L"has no animation dictionary builder_shut", Tone::Error));
    Forget();
    AnimCommand({L"builder_open", L"shut"});
    Until([] { return !g_game.lines.empty(); });
    Check("anim: a clip the dictionary doesn't have", Said(L"has builder_open a clip shut?", Tone::Error));
    g_game.framesToLoad = 100000;
    Check("anim: a dictionary that doesn't load", Refused({}, L"builder_open didn't load"));
    g_game.framesToLoad = 0;
    g_game.scriptsRun = false;
    Check("anim: scripts that don't run aren't a missing dictionary", Refused({}, L"can't play animations yet"));
    g_game.scriptsRun = true;

    std::vector<std::wstring> words = AnimWords(L"open");
    Check("anim: Tab knows the words", std::count(words.begin(), words.end(), L"rightarm") == 1 && AnimWords(L"on") == std::vector<std::wstring>{L"last", L"aimed"});

    auto line = [](size_t index) { return index < g_game.lines.size() ? g_game.lines[index].second : std::wstring(); };
    NearYou({});
    Check("near: what is around, the nearest first, not what is far", g_game.lines.size() == 4 && line(0).starts_with(L"prop_chest  object, 2.2 m") && line(1).starts_with(L"0x") &&
        line(2).starts_with(L"bison  vehicle, 6.0 m") && g_game.copied == L"prop_chest");
    // You look to -X: the chest is ahead, the ped to the right.
    Check("near: where it is from you", line(0).find(L"0.00 right, 2.00 ahead, -1.00 up, turned 29") != std::wstring::npos && line(1).find(L"ped, 3.0 m: 3.00 right") != std::wstring::npos);
    NearYou({L"Vehicle", L"bis"});
    Check("near: by words of its name or kind", g_game.lines.size() == 2 && g_game.copied == L"bison");
    NearYou({L"windmill"});
    Check("near: nothing like it", Said(L"Nothing like that within 50 m", Tone::Text) && g_game.copied.empty());
    g_game.things[kCar].known = g_game.things[kPed].known = false;
    NearYou({L"bison"});
    Check("near: only what is shown is given a handle", line(0).find(L" up, turned ") != std::wstring::npos && g_game.things[kCar].known && !g_game.things[kPed].known);
    g_game.handles = false;
    NearYou({L"ped"});
    Check("near: without one left it says how far that is still", line(0).find(L"ped, 3.0 m: 3.00 right") != std::wstring::npos && line(0).ends_with(L" up") && !g_game.things[kPed].known);
    g_game.handles = g_game.things[kPed].known = true;

    g_game.ready = false;
    Check("anim: not without the game", Refused({}, L"isn't ready: no game"));
    g_game.ready = true;

    TestScenes();
    TestWalk();
    std::printf("%s\n", Failures() ? "FAILED" : "all animation tests passed");
    return Failures() ? 1 : 0;
}
