// Tests the console's `animwalk` (larp/larp_walk.cpp) on the made-up game.
#include "made_up_game.h"

#include <windows.h>

namespace
{
const std::wstring kPlays = L" 30 31\nplays 1 0 0 0 - 1 0.125 0.125\nmiddle 0 0 -1 0\n", kPed = L" player_story000_01 stands 0 0 0 0\n";

void Begin()
{
    g_game.things = {{kYou, {Kind::Ped, "player_story000_01", {10, 20, 5}}}};
    g_game.clips = {{"builder_stroll", {"stroll"}}, {"builder_dash", {"dash"}}, {"builder_rest", {"rest"}}, {"builder_wave", {"wave"}}};
    g_game.files = {{L"builder_stroll.txt", L"scene 2 builder_stroll" + kPlays + L"walks 1.25\nped ped1 stroll" + kPed},
        {L"builder_dash.txt", L"scene 2 builder_dash" + kPlays + L"walks 3.75\nped ped1 dash" + kPed},
        {L"builder_rest.txt", L"scene 2 builder_rest" + kPlays + L"ped ped1 rest" + kPed},
        {L"builder_wave.txt", L"scene 2 builder_wave" + kPlays + L"ped ped1 wave" + kPed},
        {L"builder_new.txt", L"scene 2 builder_new" + kPlays + L"ped ped1 new" + kPed},
        {L"builder_door.txt", L"scene 2 builder_door" + kPlays + L"ped ped1 -" + kPed}};
    g_game.lines.clear();
    g_game.calls.clear();
    g_game.phase = 0;
    g_game.speed = 0;
    g_game.secondCleared.clear();
}

// The walk goes on for longer than a clip is left alone.
void GoOn(float speed)
{
    g_game.speed = speed;
    g_game.calls.clear();
    ULONGLONG since = GetTickCount64();
    Until([&] { return GetTickCount64() - since > 350; });
}

bool Plays(const char* clip, float speed, float phase)
{
    return g_game.calls.size() == 1 && g_game.calls[0].clip == Joaat(clip) && Near(g_game.calls[0].speed, speed) && Near(g_game.calls[0].phase, phase);
}

bool Refused(const Args& args, const wchar_t* why)
{
    g_game.lines.clear();
    g_game.calls.clear();
    WalkCommand(args);
    Frames(3);
    return Said(why, Tone::Error) && g_game.calls.empty();
}
} // namespace

void TestWalk()
{
    Begin();
    Check("animwalk: one there isn't", Refused({L"hop"}, L"no animation hop") && Refused({L"stroll", L"run", L"hop"}, L"no animation hop"));
    Check("animwalk: words it doesn't know", Refused({L"stroll", L"dash"}, L"Use: animwalk") && Refused({L"stroll", L"sprint", L"dash"}, L"Use: animwalk") && Refused({L"stroll", L"run"}, L"Use: animwalk"));
    Check("animwalk: one that has nothing for you", Refused({L"door"}, L"In door you do nothing"));
    Check("animwalk: one that came after the game was started", Refused({L"new"}, L"when it starts"));

    g_game.lines.clear();
    WalkCommand({L"stroll", L"idle", L"rest", L"run", L"dash"});
    Frames(5);
    const Played rest = g_game.calls.empty() ? Played{} : g_game.calls[0];
    Check("animwalk: you stand with your own", Said(L"your own animation", Tone::Good) && Plays("rest", 1, 0));
    Check("animwalk: beside the game's own movement, over and over, the whole body but not where it goes", rest.entity == Guid{kYou} && rest.play == 1 && rest.task == 1 && !rest.limbs &&
        !rest.physics && rest.mask == Joaat("NoMover_filter") && rest.blendIn == 0.2f && rest.blendOut == 0.2f);
    g_game.phase = 0.4f;
    GoOn(1.5f);
    Check("animwalk: as fast as you walk, from its start", Plays("stroll", 1.2f, 0));
    GoOn(1.6f);
    Check("animwalk: a little faster changes nothing", g_game.calls.empty());
    GoOn(2.0f);
    Check("animwalk: more does, where it is", Plays("stroll", 1.6f, 0.4f));
    GoOn(2.6f);
    Check("animwalk: still a walk, twice as fast at most", Plays("stroll", 2, 0.4f));
    GoOn(3.0f);
    Check("animwalk: a run comes in at the walk's step", Plays("dash", 0.8f, 0.4f));
    GoOn(2.4f);
    Check("animwalk: not back and forth between the two", Plays("dash", 0.64f, 0.4f));
    GoOn(1.25f);
    Check("animwalk: back to the walk", Plays("stroll", 1, 0.4f) && g_game.secondCleared.size() == 0);

    g_game.doing = 0xFF5F4068312543A6ull;
    GoOn(1.25f);
    Check("animwalk: the game shows a jump", g_game.calls.empty() && g_game.secondCleared.size() == 1);
    g_game.doing = 0;
    GoOn(1.25f);
    Check("animwalk: and you go on after it", Plays("stroll", 1, 0));
    g_game.things[kYou].in = 50;
    GoOn(9);
    Check("animwalk: not in a vehicle", g_game.calls.empty() && g_game.secondCleared.size() == 2);
    g_game.things[kYou].in = 0;
    g_game.aims = true;
    GoOn(1.25f);
    Check("animwalk: not while you aim", g_game.calls.empty() && g_game.secondCleared.size() == 2);
    g_game.aims = false;
    GoOn(1.25f);
    g_game.loadingScreen = true;
    GoOn(1.25f);
    Check("animwalk: nothing on loading screens", g_game.calls.empty() && g_game.secondCleared.size() == 2);
    g_game.loadingScreen = false;
    GoOn(1.25f);
    Check("animwalk: goes on once a save is loaded", Plays("stroll", 1, 0));

    g_game.lines.clear();
    WalkCommand({L"off"});
    Frames(3);
    Check("animwalk: off", Said(L"as the game has it again", Tone::Good) && g_game.secondCleared.size() == 3);
    GoOn(2);
    Check("animwalk: then nothing plays", g_game.calls.empty());

    WalkCommand({L"rest"});
    GoOn(3);
    Check("animwalk: one that stays on the spot is as fast as a usual walk", Plays("rest", 2, 0));
    GoOn(0);
    Check("animwalk: the game's own where there is none", g_game.calls.empty() && g_game.secondCleared.size() == 4);
    GoOn(1.5f);
    AnimCommand({L"builder_wave", L"wave"});
    Until([] { return Printed(L"Playing builder_wave", Tone::Good); });
    GoOn(1.5f);
    Check("animwalk: ends when something else is played on you", g_game.calls.empty() && g_game.secondCleared.size() == 5 && g_game.things[kYou].clip == Joaat("wave"));

    WalkCommand({L"stroll"});
    GoOn(1.25f);
    bool walking = Plays("stroll", 1, 0);
    g_game.doing = 0x0667F0282335E6E2ull;
    GoOn(1.25f);
    Check("animwalk: the game shows a punch", walking && g_game.calls.empty() && !g_game.things[kYou].clip);
    g_game.doing = 0;
    WalkCommand({L"off"});
    Frames(3);
    g_game.speed = 0;
}
