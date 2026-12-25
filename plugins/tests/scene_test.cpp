// Tests reading the builder's scene files (larp/larp_scene_file.cpp) and the console's `animscene` (larp/larp_scene.cpp),
// on the made-up game.
#include "made_up_game.h"

#include <algorithm>
#include <cmath>

#include "../larp/larp_scene_file.h"
#include "../larp/larp_script.h"

namespace
{
constexpr float kHalf = 3.14159265f, kDegree = kHalf / 180;
constexpr uint64_t kFarMill = 20, kMill = 21, kStranger = 30, kBall = 40, kCar = 50, kOtherCar = 51;

// Two peds and a ball that goes from his hand to hers. She stands two metres before him and looks at him.
const std::wstring kThrow = L"scene 2 builder_throw 30 61\nplays 0 0 0 0 - 1 0.25 0.125\nmiddle 0 1 -1 0\n"
    L"prop ball throw_ball prop_ball\nat 0 0.3 0.4 0.1 0 0 0 1\nat 20 0.3 0.5 0.4 0 0 0 1\nheld 0 20 ped1 SKEL_R_Hand 0.1 0 0 0 0 1 0\n"
    L"ped ped1 throw_ped1 player_story000_01 stands 0 0 0 0\nped ped2 throw_ped2 player_story000_00 stands 0 2 0 180\n";

// Something of the world, and a prop that only stands there.
const std::wstring kMillScene = L"scene 2 builder_mill 30 61\nplays 1 0 0 0 - 1 0.125 0.125\naround mill\nmiddle 0 -1 0.1 90\n"
    L"prop mill mill_mill prop_mill world\nat 0 0 0 0 0 0 0 1\nprop box - prop_box\nat 0 1 0 0 0 0 0.7071 0.7071\n"
    L"ped ped1 mill_ped1 player_story000_01 stands 0 -2 1.1 0\n";

// Two in a car, and one on its roof, for whom the game has no seat number.
const std::wstring kDrive = L"scene 2 builder_drive 30 61\nplays 0 0 0 0 - 1 0.125 0.125\naround car\nmiddle 0 0 -0.5 0\n"
    L"vehicle car - bison\nat 0 0 0 0 0 0 0 1\nped ped1 drive_ped1 player_story000_01 sits car seat_dside_f -1\n"
    L"ped ped2 drive_ped2 player_story000_00 sits car seat_pside_f 0\nped ped3 - player_story000_01 sits car 0x1F\n";

// You fly a helicopter, from the air on, beside a car whose engine runs.
const std::wstring kFlight = L"scene 2 builder_flight 30 61\nplays 0 0 0 0 - 1 0.125 0.125\naround heli\nmiddle 0 0 -20 0\n"
    L"vehicle heli flight_heli maverick high\nengine 12.5\nat 0 0 0 0 0 0 0 1\nat 60 0 20 0 0 0 0 1\nvehicle car - bison\nengine 0\nat 0 4 0 -19.5 0 0 0 1\n"
    L"ped ped1 flight_ped1 player_story000_01 sits heli seat_dside_f -1\n";

// He walks with a cup, and lets go of it.
const std::wstring kCup = L"scene 2 builder_cup 30 101\nplays 1 1 32768 0 BONEMASK_UPPERONLY 1 0.125 0.125\nmiddle 0 0 -1 0\n"
    L"prop cup cup_cup prop_ball\nat 0 0.3 0.4 0.1 0 0 0 1\nheld 0 50 ped1 SKEL_R_Hand 0.1 0.2 0.3 0 0 0.7071 0.7071\n"
    L"ped ped1 cup player_story000_01 stands 0 0 0 0\n";

// He throws the ball, which leaves a trail; smoke comes from his hand for half of it, and sparks fly behind him.
const std::wstring kSparks = L"scene 2 builder_sparks 30 61\nplays 1 0 0 0 - 1 0.125 0.125\nmiddle 0 0 -1 0\n"
    L"prop ball throw_ball prop_ball\nat 0 0.3 0.4 0.1 0 0 0 1\nat 60 0.3 9 0.1 0 0 0 1\nped ped1 throw_ped1 player_story000_01 stands 0 0 0 0\n"
    L"effect sparks core_fx fx_burst 10 - 2 - - 1 -2 0.5 0 0 0 1\neffect smoke core_fx fx_smoke 0 30 1 ped1 SKEL_R_Hand 0.1 0 0 0 0 0.7071 0.7071\n"
    L"effect trail core_fx fx_smoke 5 60 0.5 ball - 0 0.2 0 0 0 0 1\n";

// You are seen from the front, nearer and nearer, then from your left, then by your own camera again.
const std::wstring kFilm = L"scene 2 builder_film 30 61\nplays 1 0 0 0 - 1 0.125 0.125\nmiddle 0 0 -1 0\nped ped1 throw_ped1 player_story000_01 stands 0 0 0 0\n"
    L"camera front\nview 0 0 3 0.5 0 0 1 0 50\nview 20 0 3 0.5 0 0 1 0 50\nview 40 0 2 0.5 0 0 1 0 30\ncamera side\nview 0 -2 0 0.6 0 0 -0.7071 0.7071 40\n"
    L"cut 10 front\ncut 45 side\ncut 55 -\n";

// A gun in your hand, which you shoot, once for real, and drop; and one that lies there.
constexpr uint32_t kPistol = 0x1234ABCD, kBareHand = 0x5595784F, kOwnWeapon = 0xAAAA;
const std::wstring kGuns = L"scene 2 builder_guns 30 61\nplays 0 0 0 0 - 1 0.125 0.125\nmiddle 0 0 -1 0\n"
    L"prop pistol - weapon_pistol\nat 0 0.3 0.4 0.1 0 0 0 1\nat 50 0 1 0 0 0 0 1\nat 54 0 1 -1 0 0 0.7071 0.7071\nheld 0 50 ped1 SKEL_R_Hand 0.1 0 0 0 0 0.7071 0.7071\nweapon 0x1234ABCD flash_fx fx_flash 0.2 0 0.05\nshot 10\nshot 20 25\n"
    L"prop rifle - weapon_rifle\nat 0 1 0 -1 0 0 0 1\nweapon 0x99\nped ped1 guns_ped1 player_story000_01 stands 0 0 0 0\neffect light core_fx fx_smoke 0 60 1 pistol - 0 0 0 0 0 0 1\n";

// You drive about with smoke beside the car, and are seen from ahead.
const std::wstring kTrip = L"scene 2 builder_trip 30 61\nplays 1 0 0 0 - 1 0.125 0.125\naround car\nmiddle 0 0 -0.5 0\nvehicle car - bison\nat 0 0 0 0 0 0 0 1\n"
    L"ped ped1 drive_ped1 player_story000_01 sits car seat_dside_f -1\neffect smoke core_fx fx_smoke 10 60 1 - - 2 0 0.5 0 0 0 1\n"
    L"camera ahead\nview 0 0 6 1 0 0 1 0 50\ncut 10 ahead\n";

// He climbs a wall that is an arm's length ahead of him.
const std::wstring kClimb = L"scene 2 builder_climb 30 61\nplays 0 0 0 0 - 1 0.125 0.125\nmiddle 0 0 -1 0\n"
    L"ped ped1 climb player_story000_01 climbs 0 0 0 0\nneeds wall 0 0.45 0 0\n";

// She carries a cup for a while. Nobody has a clip: all that could move is in the cup's, which isn't played.
const std::wstring kCarried = L"scene 2 builder_carried 30 61\nplays 1 1 32768 0 BONEMASK_UPPERONLY 1 0.125 0.125\nmiddle 0 0 -1 0\n"
    L"prop cup cup_cup prop_ball\nat 0 0.3 0.4 0.1 0 0 0 1\nheld 10 40 ped2 SKEL_R_Hand 0.1 0 0 0 0 0 1\n"
    L"ped ped1 - player_story000_01 stands 0 0 0 0\nped ped2 - player_story000_00 stands 0 2 0 180\n";

const Played kNone{};
Thing g_nothing;

void Begin()
{
    g_game.things = {{kYou, {Kind::Ped, "player_story000_01", {10, 20, 5}, {0, 0, kQuarter}}},
        {kFarMill, {Kind::Object, "prop_mill", {10, 60, 4}}}, {kMill, {Kind::Object, "prop_mill", {14, 20, 4}, {0, 0, kHalf}}}};
    g_game.models = {{"player_story000_01", Kind::Ped}, {"player_story000_00", Kind::Ped}, {"cs_dog", Kind::Ped}, {"prop_ball", Kind::Object}, {"prop_box", Kind::Object},
        {"prop_mill", Kind::Object}, {"bison", Kind::Vehicle}, {"maverick", Kind::Vehicle}};
    g_game.clips = {{"builder_throw", {"throw_ball", "throw_ped1", "throw_ped2"}}, {"builder_mill", {"mill_mill", "mill_ped1"}}, {"builder_drive", {"drive_ped1", "drive_ped2"}},
        {"builder_flight", {"flight_heli", "flight_ped1"}}, {"builder_cup", {"cup"}}, {"builder_sparks", {"throw_ball", "throw_ped1"}}, {"builder_film", {"throw_ped1"}},
        {"builder_trip", {"drive_ped1"}}, {"builder_carried", {"cup_cup", "mill_mill"}}, {"builder_climb", {"climb"}}};
    g_game.files = {{L"builder_throw.txt", kThrow}, {L"builder_mill.txt", kMillScene}, {L"builder_drive.txt", kDrive}, {L"builder_flight.txt", kFlight}, {L"builder_cup.txt", kCup}, {L"builder_sparks.txt", kSparks},
        {L"builder_film.txt", kFilm}, {L"builder_trip.txt", kTrip}, {L"builder_carried.txt", kCarried}, {L"builder_climb.txt", kClimb}};
    g_game.effects = {{"core_fx", {{"fx_burst", false}, {"fx_smoke", true}}}};
    g_game.started.clear();
    g_game.leftOut.clear();
    g_game.wall.reset();
    g_game.phase = 0;
    g_game.clips["builder_guns"] = {"guns_ped1"};
    g_game.files[L"builder_guns.txt"] = kGuns;
    g_game.effects["flash_fx"] = {{"fx_flash", false}};
    g_game.weapons = {{kPistol, "w_pistol"}, {0x99, "w_rifle"}};
    g_game.inHand = kBareHand;
    g_game.bullets.clear();
}

// Changes a scene's file; each `what` is in it once.
void Change(const wchar_t* scene, std::initializer_list<std::pair<std::wstring, std::wstring>> changes)
{
    std::wstring& file = g_game.files[L"builder_" + std::wstring(scene) + L".txt"];
    for (const auto& [what, to] : changes)
    {
        size_t at = file.find(what);
        if (at == std::wstring::npos || file.find(what, at + 1) != std::wstring::npos)
            Check("a scene is changed in one place", false);
        else
            file.replace(at, what.size(), to);
    }
}

void Play(const Args& args)
{
    g_game.lines.clear();
    g_game.calls.clear();
    g_game.cleared.clear();
    g_game.secondCleared.clear();
    g_game.stopped.clear();
    g_game.warpedOut.clear();
    SceneCommand(args);
}

bool Plays(const Args& args)
{
    Play(args);
    return Until([] { return Printed(L"Playing ", Tone::Good); });
}

void Stop()
{
    Play({L"stop"});
    Frames(2);
}

// The only thing of a model that the scene brought.
Thing& Brought(const char* model)
{
    Thing* found = nullptr;
    for (auto& [handle, thing] : g_game.things)
        if (handle >= 100 && thing.model == model)
        {
            Check("only one is brought", !found);
            found = &thing;
        }
    return found ? *found : g_nothing;
}

uint64_t HandleOf(const Thing& wanted)
{
    for (const auto& [handle, thing] : g_game.things)
        if (&thing == &wanted)
            return handle;
    return 0;
}

// Whether nothing is left on the console's list of what was spawned.
bool NothingListed()
{
    bool empty = false;
    PostJob([&]
    {
        empty = SpawnedList().empty();
        return true;
    });
    Frames(1);
    return empty;
}

// The last time a clip was started.
const Played& CallOf(const char* clip)
{
    auto found = std::find_if(g_game.calls.rbegin(), g_game.calls.rend(), [&](const Played& call) { return call.clip == Joaat(clip); });
    return found == g_game.calls.rend() ? kNone : *found;
}

bool From(const Played& call, const Vec3& at, float heading)
{
    return call.play & 0x100 && Near(call.at, at) && Near(std::remainder(call.turn.z - heading, 2 * kHalf), 0) && call.order == 2;
}

Turn Times(const Turn& a, const Turn& b)
{
    return {a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y, a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x, a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w,
        a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z};
}

// Whether the game's angles turn a thing as the quaternion does: about its ahead first, its right then, up last.
bool SameTurn(const Turn& turn)
{
    Vec3 a = Angles(turn);
    Turn back = Times(Times({0, 0, std::sin(a.z / 2), std::cos(a.z / 2)}, {std::sin(a.x / 2), 0, 0, std::cos(a.x / 2)}), {0, std::sin(a.y / 2), 0, std::cos(a.y / 2)});
    return std::abs(back.x * turn.x + back.y * turn.y + back.z * turn.z + back.w * turn.w) > 0.9999f;
}

void TestFile()
{
    std::optional<Scene> scene = ReadScene(kThrow);
    Check("scene file: dictionary, frames and how it is played", scene && scene->dictionary == L"builder_throw" && scene->frames == 61 && scene->plays.blendIn == 0.25f && scene->around == -1);
    if (!scene || scene->things.size() != 1 || scene->peds.size() != 2 || scene->things[0].holds.size() != 1)
    {
        Check("scene file: everything in it", false);
        return;
    }
    const SceneThing& ball = scene->things[0];
    const SceneHold& hold = ball.holds[0];
    Check("scene file: a thing's start, not its later places", ball.clip == L"throw_ball" && !ball.vehicle && !ball.world && ball.moves && Near(ball.place.at, {0.3f, 0.4f, 0.1f}));
    Check("scene file: what carries it", hold.from == 0 && hold.to == 20 && hold.by == L"ped1" && hold.bone == Joaat("SKEL_R_Hand") && hold.place.turn.z == 1);
    Check("scene file: a ped's place and heading", Near(scene->peds[1].place.at, {0, 2, 0}) && Near(std::abs(scene->peds[1].place.turn.z), 1));

    scene = ReadScene(kDrive);
    Check("scene file: seats, with and without a number", scene && scene->around == 0 && scene->things[0].vehicle && scene->things[0].clip.empty() && !scene->things[0].moves &&
        scene->peds[0].on == 0 && scene->peds[0].number == -1 && scene->peds[0].seat == Joaat("seat_dside_f") && !scene->peds[2].number && scene->peds[2].seat == 0x1F);
    scene = ReadScene(kMillScene);
    Check("scene file: what is of the world", scene && scene->things[0].world && !scene->things[0].moves && !scene->things[1].world);
    scene = ReadScene(kFlight);
    Check("scene file: engines, and what starts in the air", scene && scene->things[0].high && !scene->things[0].world && scene->things[0].engine == 12.5f && scene->things[0].moves &&
        !scene->things[1].high && scene->things[1].engine == 0.0f && !ReadScene(kDrive)->things[0].engine);

    scene = ReadScene(kSparks);
    Check("scene file: effects at a place, on a bone and on a thing", scene && scene->effects.size() == 3 && scene->effects[0].on.empty() && scene->effects[0].scale == 2 &&
        Near(scene->effects[0].place.at, {1, -2, 0.5f}) && scene->effects[1].on == L"ped1" && scene->effects[1].bone == Joaat("SKEL_R_Hand") && scene->effects[2].on == L"ball" && !scene->effects[2].bone);
    Check("scene file: when an effect starts and stops, or that it ends by itself", scene && scene->effects[0].from == 10 && !scene->effects[0].to && scene->effects[1].to == 30);

    scene = ReadScene(kFilm);
    Check("scene file: cameras and cuts", scene && scene->cameras.size() == 2 && scene->cameras[0].views.size() == 3 && scene->cameras[1].name == L"side" && scene->cameras[1].views[0].degrees == 40 &&
        scene->cuts.size() == 3 && scene->cuts[1].frame == 45 && scene->cuts[1].camera == 1 && scene->cuts[2].camera == -1);
    Check("scene file: the camera that is on", scene && CameraAt(*scene, 0) == -1 && CameraAt(*scene, 9.9f) == -1 && CameraAt(*scene, 9.999f) == 0 && CameraAt(*scene, 45) == 1 && CameraAt(*scene, 60) == -1);
    // A quarter to the left and one to the right of behind, the second as the other of the two ways to write it.
    SceneCamera turning{L"x", {{0, {{0, 0, 0}, {0, 0, 0.7071f, 0.7071f}}, 40}, {10, {{4, 0, 0}, {0, 0, 0.7071f, -0.7071f}}, 60}, {20, {{4, 0, 0}, {0, 0, -0.7071f, 0.7071f}}, 60}}};
    SceneView middle = ViewAt(turning, 5), same = ViewAt(turning, 15);
    Check("scene file: a camera between two frames", Near(middle.place.at, {2, 0, 0}) && Near(std::abs(middle.place.turn.z), 1) && Near(middle.degrees, 50) && Near(std::abs(same.place.turn.z), 0.7071f));
    Check("scene file: before its first frame and after its last", Near(ViewAt(turning, -1).degrees, 40) && Near(ViewAt(turning, 30).place.at, {4, 0, 0}));

    scene = ReadScene(kGuns);
    Check("scene file: weapons and their shots", scene && scene->things.size() == 2 && scene->things[0].weapon.hash == kPistol && scene->things[0].weapon.flash == L"fx_flash" &&
        Near(scene->things[0].weapon.muzzle, {0.2f, 0, 0.05f}) && scene->things[0].weapon.shots.size() == 2 && !scene->things[0].weapon.shots[0].damage &&
        scene->things[0].weapon.shots[1].frame == 20 && scene->things[0].weapon.shots[1].damage == 25 && scene->things[1].weapon.hash == 0x99 && scene->things[1].weapon.flash.empty());
    const SceneThing& dropped = scene->things[0];
    Check("scene file: a thing between two frames, before the first and after the last", Near(PlaceAt(dropped, 52).at, {0, 1, -0.5f}) && Near(PlaceAt(dropped, 52).turn.z, std::sin(kQuarter / 4)) &&
        Near(PlaceAt(dropped, -1).at, {0.3f, 0.4f, 0.1f}) && Near(PlaceAt(dropped, 60).at, {0, 1, -1}));

    const std::wstring head = L"scene 2 builder_x 30 61\n", ped = L"ped ped1 x player_story000_01 stands 0 0 0 0\n";
    scene = ReadScene(head + ped + L"needs wall\r\nneeds table 0.5 2 -0.6 90\r\n");
    Check("scene file: the least there is, and boxes", ReadScene(head + ped) && scene && scene->needs.size() == 2 && scene->needs[0].name == L"wall" && !scene->needs[0].side &&
        scene->needs[1].side && Near(scene->needs[1].side->at, {0.5f, 2, -0.6f}) && Near(Angles(scene->needs[1].side->turn).z, kQuarter));
    Check("scene file: how fast it walks", ReadScene(head + ped)->walks == 0 && ReadScene(head + L"walks 1.4\n" + ped)->walks == 1.4f && !ReadScene(head + L"walks fast\n" + ped));
    Check("scene file: none without a ped or a head", !ReadScene(head) && !ReadScene(ped) && !ReadScene(L""));
    Check("scene file: none of another version", !ReadScene(L"scene 1 builder_x 30\n" + ped) && !ReadScene(L"scene 3 builder_x 30 61\n" + ped));
    for (const wchar_t* wrong : {L"around car\n", L"at 0 0 0 0 0 0 0 1\n", L"prop ball - prop_ball\nat 0 0 0 0 0 0 0\n", L"prop ball - prop_ball\nheld 0 5 ped1 - 0 0 0 0 0 0 x\n",
             L"effect smoke core_fx fx_smoke 0 5 1 car - 0 0 0 0 0 0 1\n", L"effect smoke core_fx fx_smoke 0 5 big - - 0 0 0 0 0 0 1\n", L"effect smoke core_fx fx_smoke 0 5 1 - - 0 0 0\n",
             L"engine 5\n", L"vehicle car - bison\nengine fast\n", L"vehicle car - bison far\n", L"ped ped2 x player_story000_01 sits car seat_f\n", L"ped ped2 x player_story000_01 stands 0 0 0\n", L"lamp 0\n", L"plays 0 0 0 0 - 1 1\n",
             L"camera front\n", L"view 0 0 0 0 0 0 0 1 50\n", L"camera front\nview 0 0 0 0 0 0 0 1\n", L"cut 0 front\n", L"cut 0\n", L"middle 0 0 nan 0\n", L"needs\n", L"needs wall 1 2 3\n", L"needs wall 1 2 3 left\n"})
        Check("scene file: none with a line that is wrong", !ReadScene(head + ped + wrong));

    const std::wstring prop = L"prop ball - prop_ball\n";
    Check("scene file: names in any case", ReadScene(L"scene 2 builder_x 30 61\naround Car\nvehicle car - bison\nped ped1 x player_story000_01 sits CAR seat_f\n") &&
        ReadScene(head + ped + prop + L"held 0 5 PED1 - 0 0 0 0 0 0 1\neffect smoke core_fx fx_smoke 0 5 1 Ball - 0 0 0 0 0 0 1\ncamera front\nview 0 0 0 0 0 0 0 1 50\ncut 0 FRONT\n"));
    Check("scene file: something is held by one of the scene, not by itself", ReadScene(head + prop + L"held 0 5 ped1 - 0 0 0 0 0 0 1\n" + ped) &&
        !ReadScene(head + ped + prop + L"held 0 5 ped2 - 0 0 0 0 0 0 1\n") && !ReadScene(head + ped + prop + L"held 0 5 Ball - 0 0 0 0 0 0 1\n"));
    for (const wchar_t* place : {L"at 0 0 0 0 0 0 0 0\n", L"held 0 5 ped1 - 0 0 0 0 0 0 0\n", L"effect smoke core_fx fx_smoke 0 5 1 - - 0 0 0 0 0 0 0\n", L"camera front\nview 0 0 0 0 0 0 0 0 50\n"})
        Check("scene file: none with a turn that is none", !ReadScene(head + ped + prop + place));
    scene = ReadScene(head + ped + prop + L"at 0 0 0 0 0 0 2 2\n");
    Check("scene file: a turn of any length", scene && Near(Angles(scene->things[0].place.turn), {0, 0, kQuarter}));
    Check("scene file: none without time", !ReadScene(L"scene 2 builder_x 0 61\n" + ped) && !ReadScene(L"scene 2 builder_x fast 61\n" + ped) && !ReadScene(L"scene 2 builder_x 30 0\n" + ped) &&
        ReadScene(L"scene 2 builder_x 29.97 61\n" + ped)->framesPerSecond == 29.97f);
    std::wstring problem;
    ReadScene(head + ped + prop + L"held 0 5 ped2 - 0 0 0 0 0 0 1\n", &problem);
    Check("scene file: says which line is wrong", problem == L"line 4 of its scene file is wrong: held 0 5 ped2 - 0 0 0 0 0 0 1");
    problem.clear();
    ReadScene(L"scene 3 builder_x 30 61\nlamp 0\n" + ped, &problem);
    Check("scene file: but not of another version's", problem.empty());

    ScenePlace place = InWorld({10, 20, 5}, kQuarter, {{1, 2, 3}, {0, 0, 0, 1}});
    Check("scene: right and ahead by the heading", Near(place.at, {8, 21, 8}) && Near(Angles(place.turn), {0, 0, kQuarter}));
    ScenePlace onItsSide{{1, 2, 3}, {0, std::sqrt(0.5f), 0, std::sqrt(0.5f)}}, fromIt = FromThing(onItsSide, {{2, 2, 3}});
    Check("scene: a place as something that lies on its side has it", Near(fromIt.at, {0, 0, 1}) && Near(fromIt.turn.y, -std::sqrt(0.5f)) && Near(fromIt.turn.w, std::sqrt(0.5f)));
    Turn tilt{std::sin(0.3f), 0, 0, std::cos(0.3f)}, roll{0, std::sin(-0.6f), 0, std::cos(-0.6f)}, up{0, 0, std::sin(1.1f), std::cos(1.1f)};
    Check("scene: angles as the game takes them", SameTurn(tilt) && SameTurn(roll) && SameTurn(up) && SameTurn(Times(up, Times(tilt, roll))) && SameTurn(Times(tilt, Times(up, roll))) &&
        SameTurn(Times(up, {std::sqrt(0.5f), 0, 0, std::sqrt(0.5f)})) && SameTurn(Times(roll, {-std::sqrt(0.5f), 0, 0, std::sqrt(0.5f)})));
}

void TestTogether()
{
    Begin();
    Play({L"throw"});
    Until([] { return g_game.things.size() == 5; });
    Frames(2);
    // You look to -X. The ground is at 3.9 and the scene's a metre under you, however high you stand yourself.
    Check("animscene: what isn't there is brought to its place", Near(Brought("prop_ball").at, {9.6f, 20.3f, 5}) && Brought("prop_ball").frozen && Near(Brought("player_story000_00").at, {8, 20, 4.9f}) &&
        Near(std::remainder(Brought("player_story000_00").turn.z - (kQuarter + kHalf), 2 * kHalf), 0) && Brought("player_story000_00").blocked);
    Check("animscene: nothing plays before all is there", g_game.calls.empty());
    Check("animscene: says that it plays", Until([] { return Printed(L"Playing throw", Tone::Good); }) && g_game.lines.size() == 1);
    Check("animscene: everyone's own clip, in the same frame", g_game.calls.size() == 3 && CallOf("throw_ped1").entity == Guid{kYou} &&
        CallOf("throw_ped2").entity.low == HandleOf(Brought("player_story000_00")) && CallOf("throw_ball").entity.low == HandleOf(Brought("prop_ball")) &&
        g_game.calls[0].frame == g_game.calls[1].frame && g_game.calls[1].frame == g_game.calls[2].frame);
    Check("animscene: each from its own place", From(CallOf("throw_ped1"), {10, 20, 4.9f}, kQuarter) && From(CallOf("throw_ped2"), {8, 20, 4.9f}, kQuarter + kHalf) &&
        From(CallOf("throw_ball"), {9.6f, 20.3f, 5}, kQuarter) && CallOf("throw_ball").blendIn == 0.25f);
    Check("animscene: what moves is let go and stops nobody", !Brought("prop_ball").frozen && !Brought("prop_ball").solid && !Brought("prop_ball").on);
    EndClips();
    Frames(3);
    Check("animscene: what was brought goes again at the end", g_game.things.size() == 3 && g_game.things.contains(kYou) && NothingListed());

    Begin();
    g_game.groundHeight = 1;
    Check("animscene: in the air from where you are", Plays({L"throw"}) && From(CallOf("throw_ped1"), {10, 20, 5}, kQuarter) && From(CallOf("throw_ped2"), {8, 20, 5}, kQuarter + kHalf));
    g_game.groundHeight = 3.9f;
    Stop();

    Begin();
    Change(L"throw", {{L"at 0 0.3 0.4 0.1 0 0 0 1", L"at 0 0.3 0.4 0.1 0.5 0 0 0.866025"}});
    Check("animscene: a thing starts turned as it is, not only by its heading", Plays({L"throw"}) && From(CallOf("throw_ball"), {9.6f, 20.3f, 5}, kQuarter) && Near(CallOf("throw_ball").turn.x, 60 * kDegree));
    Stop();

    Begin();
    Check("animscene: with another ped", Plays({L"builder_throw", L"with", L"cs_dog"}) && Brought("cs_dog").clip == Joaat("throw_ped2"));
    Play({L"stop"});
    Frames(2);
    Check("animscene: stop ends it", Said(L"Stopped.", Tone::Good) && g_game.things.size() == 3 && g_game.cleared == std::vector<uint64_t>{kYou});
    Play({L"stop"});
    Frames(2);
    Check("animscene: nothing to stop", Said(L"No scene is on.", Tone::Good));

    Plays({L"throw"});
    Check("animscene: another one ends it", Plays({L"mill"}) && !g_game.things.contains(HandleOf(Brought("prop_ball"))) && HandleOf(Brought("player_story000_00")) == 0);
    g_game.lines.clear();
    StopAnimCommand({});
    Frames(2);
    Check("stopanim: ends a scene too", Said(L"Stopped.", Tone::Good) && g_game.things.size() == 3);
}

void TestWorld()
{
    Begin();
    Check("animscene: around the nearest one that is there", Plays({L"mill"}) && Printed(L"Playing mill", Tone::Good) && g_game.things.size() == 4 && g_game.things[kMill].clip == Joaat("mill_mill") &&
        !g_game.things[kFarMill].clip);
    // The windmill is turned half round, at 4 m.
    Check("animscene: a thing that stays is played where it is", !(CallOf("mill_mill").play & 0x100) && CallOf("mill_mill").play == 1 && g_game.things[kMill].solid);
    Check("animscene: you are put beside it", From(CallOf("mill_ped1"), {14, 22, 5.1f}, kHalf) && CallOf("mill_ped1").play == 0x101);
    Check("animscene: a prop without a clip only stands there", Near(Brought("prop_box").at, {13, 20, 4}) && Near(std::remainder(Brought("prop_box").turn.z + kQuarter, 2 * kHalf), 0) && Brought("prop_box").frozen);
    Play({L"stop"});
    Frames(2);
    Check("animscene: what was there stays", g_game.things.size() == 3 && !g_game.things[kMill].clip);

    Begin();
    g_game.things[kMill].known = g_game.things[kFarMill].known = false;
    Check("animscene: only what it takes is given a handle", Plays({L"mill"}) && g_game.things[kMill].clip == Joaat("mill_mill") && g_game.things[kMill].known && !g_game.things[kFarMill].known);
    Stop();
    Begin();
    g_game.things[kMill].known = g_game.things[kFarMill].known = g_game.handles = false;
    Check("animscene: without one left it brings its own", Plays({L"mill"}) && Printed(L"There is no prop_mill within", Tone::Text) && !g_game.things[kMill].clip);
    g_game.handles = true;
    Stop();

    Begin();
    g_game.things.erase(kMill);
    g_game.things.erase(kFarMill);
    g_game.groundHeight = 4.5f;
    Check("animscene: what isn't there is brought, and that is said", Plays({L"mill"}) && Printed(L"There is no prop_mill within", Tone::Text));
    Check("animscene: before you, its middle on the ground", Near(Brought("prop_mill").at, {6, 20, 4.4f}) && Near(Brought("prop_mill").turn.z, kQuarter));
    g_game.groundHeight = 3.9f;
    Stop();

    Begin();
    g_game.clips["builder_mill"].push_back("mill_other");
    Change(L"mill", {{L"prop box - prop_box\n", L"prop other mill_other prop_mill world\n"}});
    Check("animscene: two of a model are two of the world", Plays({L"mill"}) && g_game.things.size() == 3 && g_game.things[kMill].clip == Joaat("mill_mill") && g_game.things[kFarMill].clip == Joaat("mill_other"));
    Stop();
    Begin();
    Change(L"trip", {{L"vehicle car", L"vehicle parked - bison world\nengine 0\nat 0 4 0 0 0 0 0 1\nvehicle car"}});
    g_game.things[kCar] = {Kind::Vehicle, "bison", {10, 20, 5}};
    g_game.things[kOtherCar] = {Kind::Vehicle, "bison", {20, 20, 5}};
    g_game.things[kYou].in = kCar;
    g_game.things[kYou].seat = -1;
    Check("animscene: your own car isn't the one that is parked", Plays({L"trip"}) && g_game.things.size() == 5 && g_game.things[kOtherCar].engine && !g_game.things[kCar].engine);
    Stop();
}

// The scene is made before a wall: it is played at the one the player looks at.
void TestWall()
{
    constexpr const wchar_t* kNoWall = L"Nothing before you could be the wall of climb";
    // You look to -X from x = 10, at a wall two metres ahead that looks to +X.
    Begin();
    g_game.wall = {{8, 0, 0}, {1, 0, 0}};
    Check("animscene: a wall is climbed from where the scene has it, squarely", Plays({L"climb"}) && From(CallOf("climb"), {8.45f, 20, 4.9f}, kQuarter) && g_game.lines.size() == 1);
    Check("animscene: a look for it goes through the player, and what it met is asked for", g_game.leftOut == std::vector<uint64_t>{kYou} && g_game.looks.empty());
    Stop();

    // The same wall turned by 30 degrees. You stay where you are along it, and are turned to it.
    Begin();
    const Vec3 out{std::cos(30 * kDegree), std::sin(30 * kDegree), 0};
    g_game.wall = {{8, 20, 0}, out};
    float away = 2 * out.x - 0.45f;
    Check("animscene: one that is looked at askew is faced squarely", Plays({L"climb"}) && From(CallOf("climb"), {10 - out.x * away, 20 - out.y * away, 4.9f}, kQuarter + 30 * kDegree));
    Stop();

    // In the scene he looks at it askew himself.
    Begin();
    g_game.wall = {{8, 0, 0}, {1, 0, 0}};
    Change(L"climb", {{L"needs wall 0 0.45 0 0", L"needs wall 0 1 0 -30"}});
    float square = std::cos(30 * kDegree);
    Check("animscene: a wall that stands askew in the scene does so in the game", Plays({L"climb"}) && From(CallOf("climb"), {8 + square, 20, 4.9f}, kQuarter + 30 * kDegree));
    Stop();

    // Something low, whose side isn't quite upright: higher up it is further away.
    Begin();
    g_game.wall = {{8, 0, 4.5f}, {std::sqrt(0.99f), 0, 0.1f}};
    Change(L"climb", {{L"needs wall 0 0.45 0 0", L"needs wall 0 0.45 -0.5 0"}});
    Check("animscene: it is looked for as high as it is", Plays({L"climb"}) && From(CallOf("climb"), {8.45f, 20, 4.9f}, kQuarter));
    Stop();

    for (const Side& other : {Side{{6, 0, 0}, {1, 0, 0}}, Side{{12, 0, 0}, {-1, 0, 0}}, Side{{8, 0, 5}, {std::sqrt(0.5f), 0, std::sqrt(0.5f)}}})
    {
        Begin();
        g_game.wall = other;
        Check("animscene: too far, behind or too flat is no wall: it plays on the spot", Plays({L"climb"}) && From(CallOf("climb"), {10, 20, 4.9f}, kQuarter) && Printed(kNoWall, Tone::Text));
        Stop();
    }

    Begin();
    g_game.wall = {{8, 0, 0}, {1, 0, 0}};
    g_game.things[kCar] = {Kind::Vehicle, "bison", {10, 20, 5}};
    g_game.things[kYou].in = kCar;
    Change(L"climb", {{L"ped ped1 climb", L"ped ped1 -"}, {L"needs", L"ped ped2 climb player_story000_00 climbs 1 0 0 0\nneeds"}});
    Check("animscene: who watches somebody climb from their car doesn't take that for the wall", Plays({L"climb"}) && From(CallOf("climb"), {8.45f, 21, 4.9f}, kQuarter) &&
        g_game.leftOut == std::vector<uint64_t>{kCar});
    Stop();

    // Without a place of its own it is only told of, as when you walk about: then nobody is put anywhere.
    constexpr const wchar_t* kNeeds = L"climb is made for something of the world that has to be there: wall.";
    for (const auto& change : {std::pair<std::wstring, std::wstring>{L"needs wall 0 0.45 0 0", L"needs wall"}, {L"plays 0 0 0 0 -", L"plays 1 1 32768 0 BONEMASK_UPPERONLY"}})
    {
        Begin();
        g_game.wall = {{8, 0, 0}, {1, 0, 0}};
        Change(L"climb", {change});
        Check("animscene: what the scene needs is said", Plays({L"climb"}) && Printed(kNeeds, Tone::Text) && g_game.leftOut.empty());
        Stop();
    }
}

// Two come down from the air: the ped itself is as high as its body, for you when it begins and for the one that is brought before that.
void TestFromTheAir()
{
    Begin();
    Change(L"climb", {{L"climbs 0 0 0 0\nneeds wall 0 0.45 0 0\n", L"climbs 0 0 3.6 0\nped ped2 climb player_story000_00 climbs 1 0 3.6 0\nped ped3 - cs_dog stands 2 0 0 0\n"}});
    g_game.framesToLoad = 5;
    Play({L"climb"});
    Until([] { return HandleOf(Brought("player_story000_00")) != 0; });
    const Thing& other = Brought("player_story000_00");
    Check("animscene: who begins in the air is held there until then", g_game.calls.empty() && other.frozen && Near(other.at, {10, 21, 8.5f}) && !Brought("cs_dog").frozen);
    Check("animscene: you stand on the ground until then", Near(g_game.things[kYou].at, {10, 20, 5}) && !g_game.things[kYou].frozen);
    Check("animscene: then both come down", Until([] { return Printed(L"Playing climb", Tone::Good); }) && !other.frozen && From(g_game.calls[0], {10, 20, 8.5f}, kQuarter) &&
        From(g_game.calls[1], {10, 21, 8.5f}, kQuarter));
    Stop();
}

void TestSeats()
{
    Begin();
    Check("animscene: a car is brought, you both sit in it", Plays({L"drive"}) && g_game.things[kYou].in == HandleOf(Brought("bison")) && g_game.things[kYou].seat == -1 &&
        Brought("player_story000_00").in == HandleOf(Brought("bison")) && Brought("player_story000_00").seat == 0 && !Brought("bison").frozen);
    Check("animscene: who sits plays where they sit", g_game.calls.size() == 2 && !(g_game.calls[0].play & 0x100) && !(g_game.calls[1].play & 0x100));
    const Thing& third = Brought("player_story000_01");
    Check("animscene: a seat without a number is one to be fixed to", third.on == HandleOf(Brought("bison")) && third.bone == 0x1F && third.flags == 8 && !third.in);
    EndClips();
    Frames(3);
    Check("animscene: the car you sit in stays", g_game.things.size() == 4 && g_game.things[kYou].in && HandleOf(Brought("bison")) == g_game.things[kYou].in);

    Begin();
    g_game.framesToLoad = 5;
    Play({L"flight"});
    Until([] { return g_game.things[kYou].in != 0; });
    const Thing& heli = Brought("maverick");
    Check("animscene: a helicopter waits in the air, its rotors turning", g_game.calls.empty() && heli.frozen && heli.engine && heli.blades && g_game.things[kYou].in == HandleOf(heli));
    Check("animscene: a car waits on its wheels, its engine running", !Brought("bison").frozen && Brought("bison").engine && !Brought("bison").blades);
    Check("animscene: then it flies", Until([] { return Printed(L"Playing flight", Tone::Good); }) && !heli.frozen && CallOf("flight_heli").play & 0x100);
    Check("animscene: a vehicle that was just built is woken first, to start with the others", g_game.calls.size() == 3 && g_game.calls[0].clip == Joaat("flight_heli") && g_game.calls[0].speed == 0.01f &&
        !g_game.calls[0].play && g_game.calls[1].frame == g_game.calls[2].frame && g_game.calls[1].frame >= heli.awakeFrom && CallOf("flight_heli").speed == 1);
    EndClips();
    Frames(3);
    Check("animscene: you fly on", g_game.things.size() == 4 && g_game.things[kYou].in == HandleOf(heli) && heli.engine && heli.solid && heli.ahead == 12.5f);

    Begin();
    g_game.framesToWake = 1000000;
    Check("animscene: one that doesn't wake keeps the others waiting for two seconds only", Plays({L"flight"}) && g_game.calls.size() == 3);
    g_game.framesToWake = 5;
    Stop();

    Begin();
    Change(L"drive", {{L"- bison", L"- bison high"}});
    Check("animscene: what is held up for the whole scene", Plays({L"drive"}) && Brought("bison").frozen && !Brought("bison").awake);
    EndClips();
    Frames(3);
    Check("animscene: falls at the end when you sit in it", g_game.things[kYou].in == HandleOf(Brought("bison")) && !Brought("bison").frozen && Brought("bison").awake);

    Begin();
    g_game.things[kCar] = {Kind::Vehicle, "bison", {30, 30, 5}};
    g_game.things[kYou].in = kCar;
    Check("animscene: your own car is taken", Plays({L"drive"}) && g_game.things[kYou].in == kCar && HandleOf(Brought("bison")) == 0 && Brought("player_story000_00").in == kCar);
    Check("animscene: you change to your seat in it", g_game.things[kYou].seat == -1 && g_game.warpedOut == std::vector<uint64_t>{kYou} && Brought("player_story000_00").seat == 0);
    Stop();

    Begin();
    Change(L"drive", {{L"vehicle car - bison\n", L"vehicle car - bison\nengine 0\n"}});
    g_game.things[kCar] = {Kind::Vehicle, "bison", {30, 30, 5}};
    g_game.things[kCar].engine = true;
    g_game.things[kCar].ahead = 20;
    g_game.things[kYou].in = kCar;
    g_game.things[kYou].seat = -1;
    bool drives = Plays({L"drive"});
    EndClips();
    Frames(3);
    Check("animscene: a scene in the car you drive doesn't stop it", drives && g_game.things.size() == 4 && g_game.things[kCar].engine && g_game.things[kCar].ahead == 20);
    Check("animscene: where you sit right already, you stay", Plays({L"drive"}) && g_game.things[kYou].in == kCar && g_game.warpedOut.empty());
    Play({L"throw"});
    Frames(2);
    Check("animscene: not standing in a car", Said(L"Get out of the vehicle first", Tone::Error) && g_game.things.size() == 4);
    Change(L"drive", {{L"sits car seat_dside_f -1", L"sits car 0x2F"}});
    Check("animscene: out of the car, to be fixed to it", Plays({L"drive"}) && !g_game.things[kYou].in && g_game.things[kYou].on == kCar && g_game.things[kYou].bone == 0x2F);
    Stop();

    Begin();
    g_game.things[kCar] = {Kind::Vehicle, "bison", {30, 30, 5}};
    g_game.things[kStranger] = {Kind::Ped, "cs_dog", {30, 30, 5}};
    g_game.things[kStranger].in = g_game.things[kYou].in = kCar;
    g_game.things[kYou].seat = -1;
    Play({L"drive"});
    Until([] { return Printed(L"didn't play", Tone::Error); });
    Frames(20);
    Check("animscene: not where somebody else has a seat in your car", Printed(L"drive didn't play: somebody else has the seat of ped2", Tone::Error) && g_game.calls.empty() && g_game.things.size() == 5 &&
        g_game.things[kStranger].in == kCar && g_game.things[kYou].in == kCar && g_game.warpedOut.empty());

    Begin();
    Change(L"drive", {{L"- bison", L"- bison world"}});
    g_game.things[kCar] = {Kind::Vehicle, "bison", {12, 20, 5}};
    g_game.things[kStranger] = {Kind::Ped, "cs_dog", {12, 20, 5}};
    g_game.things[kStranger].in = kCar;
    g_game.things[kStranger].seat = -1;
    g_game.things[kOtherCar] = {Kind::Vehicle, "bison", {20, 20, 5}};
    Check("animscene: a car of the world that somebody drives isn't taken, but the next one", Plays({L"drive"}) && g_game.things[kYou].in == kOtherCar && HandleOf(Brought("bison")) == 0 &&
        Printed(L"Somebody sits in the bison there", Tone::Text) && !Printed(L"is brought", Tone::Text) && g_game.things[kStranger].in == kCar);
    Stop();
    g_game.things.erase(kOtherCar);
    g_game.things[kYou].in = 0;
    Check("animscene: else one is brought", Plays({L"drive"}) && Printed(L"There is no other bison within", Tone::Text) && g_game.things[kYou].in == HandleOf(Brought("bison")));
    Stop();
}

void TestWalking()
{
    Begin();
    Check("animscene: you walk on", Plays({L"cup"}) && g_game.calls.size() == 1 && !(CallOf("cup").play & 0x100) && CallOf("cup").task == 1 && CallOf("cup").mask == 0xD89921AE);
    const Thing& cup = Brought("prop_ball");
    Check("animscene: what you hold goes with your hand", cup.on == kYou && cup.bone == BoneNumber("SKEL_R_Hand") && Near(cup.offset, {0.1f, 0.2f, 0.3f}) && Near(cup.angles, {0, 0, kQuarter}) &&
        cup.flags == 3 && !cup.frozen && !cup.solid);
    g_game.phase = 0.5f;
    Frames(1);
    Check("animscene: until you let go", cup.on == kYou);
    g_game.phase = 0.51f;
    Frames(1);
    Check("animscene: then it falls", !cup.on && cup.solid && cup.awake);
    // It plays over and over.
    g_game.phase = 0.1f;
    Frames(1);
    Check("animscene: and is taken again", cup.on == kYou && !cup.solid);
    Stop();
    Check("animscene: a cup goes too", g_game.things.size() == 3);
    Check("animscene: you walk on when it is stopped", !g_game.things[kYou].clip && g_game.cleared.empty() && g_game.secondCleared == std::vector<uint64_t>{kYou});

    Begin();
    Change(L"cup", {{L"plays 1", L"plays 0"}, {L"cup_cup prop_ball", L"cup_cup prop_ball world"}, {L"held 0 50 ped1", L"held 0 50 PED1"}});
    g_game.things[kBall] = {Kind::Object, "prop_ball", {11, 20, 5}};
    Plays({L"cup"});
    bool held = g_game.things[kBall].on == kYou;
    g_game.phase = 0.6f;
    Frames(1);
    EndClips();
    Frames(3);
    Check("animscene: what you put down stays there", held && g_game.things.size() == 4 && !g_game.things[kBall].on && g_game.things[kBall].solid && g_game.things[kBall].attachments == 1);
}

// Goes to a frame of the scene, which has 61.
void GoTo(int frame)
{
    g_game.phase = frame / 60.0f;
    Frames(3);
}

void TestEffects()
{
    Begin();
    Check("animscene: with effects", Plays({L"sparks"}) && g_game.lines.size() == 1);
    Frames(3);
    const std::vector<Started>& started = g_game.started;
    Check("animscene: an effect starts at its frame, on a hand", started.size() == 1 && started[0].effect == Joaat("fx_smoke") && started[0].on == kYou && started[0].bone == BoneNumber("SKEL_R_Hand") &&
        Near(started[0].at, {0.1f, 0, 0}) && Near(started[0].turn, {0, 0, kQuarter}) && started[0].scale == 1);
    GoTo(9);
    Check("animscene: another one on the whole of a thing", started.size() == 2 && started[1].on == HandleOf(Brought("prop_ball")) && started[1].bone == -1 && Near(started[1].at, {0, 0.2f, 0}) && started[1].scale == 0.5f);
    GoTo(10);
    // You look to -X.
    Check("animscene: one at a place of the scene, larger", started.size() == 3 && started[2].effect == Joaat("fx_burst") && !started[2].on && Near(started[2].at, {12, 21, 5.4f}) &&
        Near(started[2].turn, {0, 0, kQuarter}) && started[2].scale == 2);
    GoTo(30);
    Check("animscene: each is started once and runs to its last frame", started.size() == 3 && g_game.looping.size() == 2);
    GoTo(31);
    Check("animscene: then it is stopped", started.size() == 3 && g_game.looping == std::set<int>{2});
    GoTo(60);
    Check("animscene: one to the end runs to the end", g_game.looping == std::set<int>{2});
    GoTo(12);
    Check("animscene: all again when the clips play again", started.size() == 5 && g_game.looping == std::set<int>{2, 5} && started[3].effect == Joaat("fx_burst"));
    Play({L"stop"});
    Frames(2);
    Check("animscene: no effect outlasts the scene", g_game.looping.empty());

    Begin();
    Plays({L"sparks"});
    Frames(3);
    g_game.loadingScreen = true;
    Frames(1);
    Check("animscene: nor a save that is loaded", started.size() == 1 && g_game.looping.empty() && g_game.things.size() == 4);
    g_game.loadingScreen = false;
    Frames(2);
    Check("animscene: after which nothing it brought is left", started.size() == 1 && g_game.things.size() == 3 && !g_game.things[kYou].clip);

    Begin();
    g_game.effects["core_fx"]["fx_smoke"] = false;
    Plays({L"sparks"});
    GoTo(20);
    Check("animscene: says what the game doesn't loop, once", g_game.lines.size() == 3 && Printed(L"didn't start the effect smoke", Tone::Error) && Printed(L"didn't start the effect trail", Tone::Error));
    Play({L"stop"});
    Frames(2);

    Begin();
    g_game.effects.clear();
    Check("animscene: plays without an effect the game doesn't have, and says so", Plays({L"sparks"}) && Printed(L"sparks doesn't play: the game has no effects core_fx yet", Tone::Error));
    GoTo(20);
    Check("animscene: which isn't started", started.empty());
    Play({L"stop"});
    Frames(2);
}

// The camera the world is seen through; none for the player's own.
const Camera* Filming()
{
    auto on = std::find_if(g_game.cameras.begin(), g_game.cameras.end(), [](const auto& camera) { return camera.second.on; });
    return !g_game.showing.empty() && g_game.cameras.size() == 1 && on != g_game.cameras.end() ? &on->second : nullptr;
}

bool YourOwnCamera() { return g_game.showing.empty() && g_game.cameras.empty(); }

void TestCameras()
{
    Begin();
    Check("animscene: with cameras", Plays({L"film"}) && g_game.lines.size() == 1);
    Frames(3);
    Check("animscene: your own camera until the first cut", YourOwnCamera());
    GoTo(10);
    // You look to -X.
    const Camera* camera = Filming();
    Check("animscene: through the scene's camera from its cut on", camera && Near(camera->at, {7, 20, 5.4f}) && Near(camera->turn, {0, 0, -kQuarter}) && camera->degrees == 50 && camera->jumps == 1);
    GoTo(30);
    camera = Filming();
    Check("animscene: a camera moves and zooms from one view to the next", camera && Near(camera->at, {7.5f, 20, 5.4f}) && Near(camera->degrees, 40) && camera->jumps == 1);
    g_game.step = 0.1f;
    Frames(1);
    camera = Filming();
    Check("animscene: it is where it belongs when the frame is seen, a step after the scripts", camera && Near(camera->at, {7.65f, 20, 5.4f}) && Near(camera->degrees, 37));
    g_game.step = 0;
    GoTo(45);
    camera = Filming();
    Check("animscene: the next one is cut to at once", camera && Near(camera->at, {10, 18, 5.5f}) && Near(camera->turn, {0, 0, 0}) && camera->degrees == 40 && camera->jumps == 2);
    GoTo(55);
    Check("animscene: a cut to your own", YourOwnCamera());
    GoTo(12);
    Check("animscene: all again when the clips play again", Filming());
    g_game.cameras.clear();
    Frames(1);
    Check("animscene: a camera the game took away is made again", Filming());
    Play({L"stop"});
    Frames(2);
    Check("animscene: you have your own camera again when it is stopped", YourOwnCamera());

    Begin();
    Plays({L"film"});
    GoTo(20);
    bool filming = Filming();
    EndClips();
    Frames(2);
    Check("animscene: and when it is over", filming && YourOwnCamera());

    Begin();
    Plays({L"film"});
    GoTo(20);
    filming = Filming();
    g_game.loadingScreen = true;
    Frames(1);
    Check("animscene: and when a save is loaded", filming && YourOwnCamera());
    g_game.loadingScreen = false;
    Frames(2);

    Begin();
    g_game.files[L"builder_film.txt"].replace(g_game.files[L"builder_film.txt"].find(L"plays 1 0"), 9, L"plays 1 1");
    Plays({L"film"});
    g_game.things[kYou].at = {30, 40, 6};
    g_game.things[kYou].turn.z = 0;
    GoTo(20);
    camera = Filming();
    Check("animscene: a camera goes along with you when you walk about, but doesn't turn", camera && Near(camera->at, {27, 40, 6.4f}) && Near(camera->turn, {0, 0, -kQuarter}));
    Play({L"stop"});
    Frames(2);

    Begin();
    g_game.makesCameras = false;
    Plays({L"film"});
    GoTo(20);
    GoTo(50);
    Check("animscene: plays without a camera when the game makes none, and says so once", g_game.lines.size() == 2 && Printed(L"makes no camera now", Tone::Error) && YourOwnCamera());
    g_game.makesCameras = true;
    Stop();

    // A new script thread comes before the one that natives ran as when the camera was made.
    Begin();
    Plays({L"film"});
    GoTo(20);
    filming = Filming();
    g_game.threads.insert(g_game.threads.begin(), {2, 0, &g_game.frame});
    GoTo(45);
    Check("animscene: another script changes nothing for a camera", filming && Filming() && Filming()->jumps == 2);
    Stop();
    Check("animscene: nor for giving yours back", YourOwnCamera());
    Plays({L"film"});
    GoTo(20);
    filming = Filming();
    EndScript();
    Frames(1);
    Check("animscene: when its own ends, the next one films on", filming && Filming() && g_game.script == 2);
    Stop();
    Check("animscene: and gives yours back", YourOwnCamera());
}

void TestThreads()
{
    int thread = 0;
    const std::vector<ThreadEntry> table{{4, 0, nullptr}, {5, 0, &thread}, {6, 0, &thread}};
    auto runsAs = [&](uint32_t before)
    {
        const ThreadEntry* entry = ThreadToRunAs(table.data(), static_cast<uint32_t>(table.size()), before, [](const ThreadEntry& one) { return one.thread != nullptr; });
        return entry ? entry->id : 0;
    };
    Check("script threads: the first one that can build things", runsAs(0) == 5);
    Check("script threads: the same one from then on", runsAs(5) == 5 && runsAs(6) == 6);
    Check("script threads: another one once that is gone", runsAs(4) == 5 && runsAs(7) == 5);
    Check("script threads: none", !ThreadToRunAs(table.data(), 1, 4, [](const ThreadEntry& one) { return one.thread != nullptr; }));
}

// The scene goes with what it is around (3).
void TestGoingAlong()
{
    Begin();
    g_game.things[kCar] = {Kind::Vehicle, "bison", {30, 30, 5}};
    g_game.things[kYou].in = kCar;
    g_game.things[kYou].seat = -1;
    Plays({L"trip"});
    g_game.things[kCar].at = {50, 30, 6};
    g_game.things[kCar].turn.z = kQuarter;
    GoTo(20);
    const Camera* camera = Filming();
    // The car goes to -X now.
    Check("animscene: a camera goes along with the car you drive, and turns with it", camera && Near(camera->at, {44, 30, 7}) && Near(camera->turn, {0, 0, -kQuarter}));
    g_game.things[kCar].goes = {-20, 0, 1};
    g_game.step = 0.1f;
    Frames(1);
    camera = Filming();
    Check("animscene: it keeps up with the car, which goes on after the scripts", camera && Near(camera->at, {42, 30, 7.1f}));
    g_game.step = 0;
    Check("animscene: so does an effect beside it", g_game.started.size() == 1 && g_game.started[0].on == kCar && g_game.started[0].bone == -1 && Near(g_game.started[0].at, {2, 0, 0.5f}));
    Stop();

    Begin();
    Change(L"flight", {{L"ped ped1", L"effect smoke core_fx fx_smoke 10 60 1 - - 2 0 0.5 0 0 0 1\ncamera away\nview 0 0 -9 0 0 0 0 1 50\ncut 10 away\nped ped1"}});
    Plays({L"flight"});
    Brought("maverick").at = {100, 100, 50};
    GoTo(20);
    camera = Filming();
    Check("animscene: they stay where it began when that flies off by its clip", camera && Near(camera->at, {15, 20, 23.9f}) && g_game.started.size() == 1 && !g_game.started[0].on &&
        Near(g_game.started[0].at, {6, 22, 24.4f}));
    Stop();

    Begin();
    Change(L"sparks", {{L"plays 1 0", L"plays 1 1"}});
    Plays({L"sparks"});
    GoTo(9);
    GoTo(12);
    Check("animscene: an effect at a place goes along with you when you walk about", g_game.started.size() == 3 && g_game.started[2].effect == Joaat("fx_burst") && g_game.started[2].on == kYou &&
        g_game.started[2].bone == -1 && Near(g_game.started[2].at, {1, -2, 0.4f}));
    Stop();
}

// What leads a scene in which not every clip is started, or none (4).
void TestLead()
{
    Begin();
    Change(L"carried", {{L"ped ped1", L"prop mill mill_mill prop_mill world\nat 0 0 4 0 0 0 0 1\nped ped1"}});
    Check("animscene: goes by a clip that is played, not by one that isn't", Plays({L"carried"}) && g_game.calls.size() == 1 && g_game.calls[0].clip == Joaat("mill_mill"));
    GoTo(20);
    Check("animscene: what is carried is carried then", Brought("prop_ball").on == HandleOf(Brought("player_story000_00")));
    EndClips();
    Frames(3);
    Check("animscene: and it ends with that clip", g_game.things.size() == 3);

    Begin();
    Check("animscene: goes by the clock when no clip is played", Plays({L"carried"}) && g_game.calls.empty() && g_game.lines.size() == 1);
    const Thing& cup = Brought("prop_ball");
    auto carried = [&](int milliseconds)
    {
        g_game.clock += milliseconds;
        Frames(2);
        return cup.on != 0;
    };
    // Its 60 frames take two seconds.
    Check("animscene: at the speed it was made with, over and over", !carried(300) && carried(100) && carried(900) && !carried(100) && !carried(700) && carried(300));
    Stop();
    Check("animscene: until it is stopped", g_game.things.size() == 3);

    Begin();
    Change(L"carried", {{L"plays 1 1 32768 0 BONEMASK_UPPERONLY 1", L"plays 0 1 32768 0 BONEMASK_UPPERONLY 2"}});
    bool plays = Plays({L"carried"});
    g_game.clock += 990;
    Frames(2);
    plays = plays && g_game.things.size() == 5;
    g_game.clock += 20;
    Frames(2);
    Check("animscene: once, twice as fast", plays && g_game.things.size() == 3);

    Begin();
    Change(L"carried", {{L"plays 1", L"plays 2"}, {L"held 10 40", L"held 10 60"}});
    Plays({L"carried"});
    g_game.clock += 60000;
    Frames(2);
    Check("animscene: or on and on as it ends", g_game.things.size() == 5 && Brought("prop_ball").on);
    Stop();
}

// Handles of the scene's that are somebody else's by now (1).
void TestHandles()
{
    const Thing box{Kind::Object, "prop_box", {1, 2, 3}};
    Begin();
    Plays({L"throw"});
    uint64_t ball = HandleOf(Brought("prop_ball"));
    g_game.things[ball] = box;
    Stop();
    Check("animscene: what has the handle of a thing that is gone isn't taken away for it", g_game.things.size() == 4 && g_game.things.contains(ball) && g_game.things[ball].model == "prop_box");

    Begin();
    Plays({L"cup"});
    Thing& cup = Brought("prop_ball");
    cup = box;
    g_game.phase = 0.6f;
    Frames(2);
    bool leftAlone = !cup.awake;
    g_game.phase = 0.1f;
    Frames(2);
    Check("animscene: nor dropped or put in a hand", leftAlone && !cup.on && !cup.attachments && cup.solid);
    Stop();

    Begin();
    Plays({L"carried"});
    Brought("player_story000_00").model = "cs_dog";
    g_game.clock += 400;
    Frames(2);
    Check("animscene: nor given what somebody who is gone was to carry", !Brought("prop_ball").attachments && Brought("prop_ball").solid);
    Stop();

    Begin();
    Plays({L"sparks"});
    Brought("prop_ball") = box;
    GoTo(9);
    Check("animscene: nor has it an effect on it", g_game.started.size() == 1 && g_game.started[0].on == kYou);
    Stop();

    Begin();
    Change(L"drive", {{L"- bison", L"- bison world"}});
    g_game.things[kCar] = {Kind::Vehicle, "bison", {12, 20, 5}};
    Play({L"drive"});
    Frames(2);
    // (While the others are still being built.)
    g_game.things[kCar].model = "maverick";
    Until([] { return Printed(L"Playing drive", Tone::Good); });
    Check("animscene: nor is somebody put in it", !g_game.things[kYou].in && !Brought("player_story000_00").in && !Brought("player_story000_01").on);
    Stop();

    Begin();
    Plays({L"throw"});
    uint64_t her = HandleOf(Brought("player_story000_00"));
    g_game.loadingScreen = true;
    Frames(1);
    g_game.things.erase(kYou);
    g_game.you = her;
    g_game.loadingScreen = false;
    Frames(2);
    Check("animscene: nor are you when a save makes you one of them", g_game.things.contains(her) && g_game.things.size() == 3);
    g_game.you = kYou;
}

// What ends a scene besides its clips (2).
void TestInterrupted()
{
    for (bool MadeUpGame::* how : {&MadeUpGame::dead, &MadeUpGame::arrested})
    {
        Begin();
        Plays({L"film"});
        GoTo(20);
        bool filming = Filming();
        g_game.*how = true;
        Frames(2);
        Check("animscene: ends when you die or are arrested, and you see it with your own camera", filming && Printed(L"film is over: you died or are arrested.", Tone::Text) && YourOwnCamera());
        Check("animscene: only its clip is ended then, not what the game does with you", !g_game.things[kYou].clip && g_game.cleared.empty() && g_game.stopped == std::vector<uint64_t>{kYou});
        g_game.*how = false;
    }

    Begin();
    g_game.teleports.clear();
    Plays({L"throw"});
    TeleportCommand({L"1", L"2", L"3"});
    Frames(3);
    Check("tp: ends a scene, whose others would stay behind", g_game.things.size() == 3 && !g_game.things[kYou].clip && g_game.teleports.size() == 1 && Near(g_game.teleports[0], {1, 2, 3}));
}

void TestGuns()
{
    for (const wchar_t* wrong : {L"weapon 0x1\n", L"prop gun - w\nweapon 0x1 fx flash 0 0\n", L"prop gun - w\nweapon 0x1 fx flash 0 0 up\n", L"prop gun - w\nshot 5\n", L"prop gun - w\nweapon 0x1\nshot 5\n"})
        Check("scene file: none with a weapon's line that is wrong", !ReadScene(std::wstring(L"scene 2 builder_x 30 61\nped ped1 x player_story000_01 stands 0 0 0 0\n") + wrong));

    Begin();
    g_game.inHand = kOwnWeapon;
    Check("animscene: with weapons", Plays({L"guns"}) && g_game.lines.size() == 1 && g_game.things.size() == 5);
    const Thing &pistol = Brought("w_pistol"), &rifle = Brought("w_rifle");
    // (Nobody walks about in this scene, and the weapon has no clip of its own all the same.)
    Check("animscene: a weapon is in your hand, and nobody is left who brought it", pistol.on == kYou && pistol.bone == BoneNumber("SKEL_R_Hand") && Near(pistol.offset, {0.1f, 0, 0}) &&
        Near(pistol.angles, {0, 0, kQuarter}) && !pistol.solid && !pistol.frozen && pistol.visible && HandleOf(Brought("player_story000_01")) == 0);
    Check("animscene: one that nobody holds lies there", !rifle.on && rifle.frozen && Near(rifle.at, {10, 21, 3.9f}));
    Check("animscene: your own is put away", g_game.inHand == kBareHand);
    std::vector<Started>& started = g_game.started;
    std::erase_if(started, [](const Started& one) { return one.effect == Joaat("fx_smoke"); });
    GoTo(9);
    Check("animscene: no shot before its frame", started.empty());
    GoTo(10);
    Check("animscene: a shot is a flash at the muzzle", started.size() == 1 && started[0].effect == Joaat("fx_flash") && started[0].on == HandleOf(pistol) && started[0].bone == -1 &&
        Near(started[0].at, {0.2f, 0, 0.05f}) && Near(started[0].turn, {0, 0, 0}) && g_game.bullets.empty());
    GoTo(21);
    const std::vector<Bullet>& bullets = g_game.bullets;
    const Vec3& at = pistol.at;
    Check("animscene: a real one fires a bullet too, along the barrel and in your name", started.size() == 2 && bullets.size() == 1 && Near(bullets[0].from, {at.x + 0.2f, at.y, at.z + 0.05f}) &&
        Near(bullets[0].to, {at.x + 200.2f, at.y, at.z + 0.05f}) && bullets[0].damage == 25 && bullets[0].weapon == kPistol && bullets[0].by == kYou);
    GoTo(52);
    Check("animscene: a weapon that is let go of goes as the scene has it", !pistol.on && !pistol.solid && pistol.frozen && !pistol.awake && Near(pistol.at, {9, 20, 4.4f}) &&
        Near(pistol.turn, {0, 0, 1.5f * kQuarter}) && started.size() == 2);
    GoTo(12);
    Check("animscene: all again when the clips play again", pistol.on == kYou && !pistol.frozen && started.size() == 3 && bullets.size() == 1);
    Stop();
    Check("animscene: the weapons go when it is stopped, and you have your own again", g_game.things.size() == 3 && g_game.inHand == kOwnWeapon);

    Begin();
    Change(L"guns", {{L"plays 0 0 0 0 -", L"plays 1 1 32768 0 BONEMASK_UPPERONLY"}});
    Plays({L"guns"});
    const Thing& left = Brought("w_pistol");
    GoTo(52);
    Check("animscene: where you walk about it falls", !left.on && left.solid && left.awake && !left.frozen);
    EndClips();
    Frames(3);
    Check("animscene: an empty hand stays empty", g_game.things.size() == 3 && g_game.inHand == kBareHand);

    Begin();
    g_game.inHand = kOwnWeapon;
    g_game.weapons.erase(kPistol);
    Play({L"guns"});
    Frames(400);
    Check("animscene: without a weapon the game doesn't give it plays all the same, and says so", Until([] { return Printed(L"Playing guns", Tone::Good); }) &&
        Printed(L"The game gave no weapon_pistol: guns plays without it", Tone::Error) && g_game.things.size() == 4);
    GoTo(30);
    Check("animscene: nothing is fired or shown on it", started.empty() && bullets.empty());
    EndClips();
    Frames(3);
    Check("animscene: then too you have your own again", g_game.things.size() == 3 && g_game.inHand == kOwnWeapon);

    Begin();
    g_game.effects.erase("flash_fx");
    Check("animscene: says that there are no flashes", Plays({L"guns"}) && Printed(L"pistol shoots without a flash: the game has no effects flash_fx", Tone::Error));
    std::erase_if(started, [](const Started& one) { return one.effect == Joaat("fx_smoke"); });
    GoTo(30);
    Check("animscene: real shots are fired without them", started.empty() && bullets.size() == 1);
    Stop();

    // However it ends, nothing of it stays.
    auto begin = []
    {
        Begin();
        g_game.inHand = kOwnWeapon;
        Plays({L"guns"});
        return g_game.things.size() == 5 && g_game.inHand == kBareHand;
    };
    for (bool MadeUpGame::* how : {&MadeUpGame::dead, &MadeUpGame::arrested})
    {
        bool began = begin();
        g_game.*how = true;
        Frames(2);
        Check("animscene: the weapons go too when you die or are arrested, and you are given none in the hand then", began && g_game.things.size() == 3 && g_game.inHand == kBareHand);
        g_game.*how = false;
    }
    bool began = begin();
    TeleportCommand({L"1", L"2", L"3"});
    Frames(3);
    Check("tp: ends a scene with weapons too, and you have your own again", began && g_game.things.size() == 3 && g_game.inHand == kOwnWeapon);
    began = begin();
    g_game.loadingScreen = true;
    Frames(2);
    g_game.inHand = 0xBBBB;
    g_game.loadingScreen = false;
    Frames(2);
    Check("animscene: a loaded save leaves none, and what it has in your hand stays", began && g_game.things.size() == 3 && g_game.inHand == 0xBBBB);

    Begin();
    g_game.inHand = kOwnWeapon;
    Play({L"guns"});
    Frames(6);
    // (Who brings the weapons is there by now, and has them not yet.)
    bool building = g_game.things.size() > 3 && Brought("w_pistol").model.empty();
    Stop();
    Frames(20);
    Check("animscene: stopped while they are brought, it leaves neither them nor who brings them", building && g_game.things.size() == 3 && g_game.inHand == kOwnWeapon);

    Begin();
    Plays({L"guns"});
    Thing& gone = Brought("w_pistol");
    gone = {Kind::Object, "prop_box", {1, 2, 3}};
    started.clear();
    GoTo(30);
    Check("animscene: nothing is shot with what has the handle of a weapon that is gone", std::none_of(started.begin(), started.end(), [](const Started& one) { return one.effect == Joaat("fx_flash"); }) &&
        bullets.empty() && !gone.on);
    Stop();
}

void TestTrouble()
{
    Begin();
    g_game.lines.clear();
    Play({L"nothing"});
    Check("animscene: one that isn't installed", Said(L"no animation nothing", Tone::Error));
    g_game.files[L"builder_old.txt"] = L"scene 1 builder_old 30\n";
    Play({L"old"});
    Check("animscene: one of another version", Said(L"install it again", Tone::Error));
    g_game.files[L"builder_old.txt"] = L"scene 2 builder_old 30 61\nlamp 0\n";
    Play({L"old"});
    Check("animscene: one that is damaged, and where", Said(L"old can't be played: line 2 of its scene file is wrong: lamp 0", Tone::Error));
    Play({L"throw", L"cs_dog"});
    Check("animscene: words it doesn't know", Said(L"Use: animscene", Tone::Error));

    g_game.models.erase("prop_ball");
    Play({L"throw"});
    Until([] { return Printed(L"didn't play", Tone::Error); });
    Frames(20);
    Check("animscene: without one of its models it doesn't play", Printed(L"prop_ball isn't a model in the game", Tone::Error) && g_game.calls.empty() && g_game.things.size() == 3);

    Begin();
    g_game.clips.erase("builder_throw");
    Play({L"throw"});
    Until([] { return Printed(L"doesn't have throw yet", Tone::Error); });
    Check("animscene: one that came after the game was started", Said(L"doesn't have throw yet", Tone::Error) && g_game.calls.empty() && g_game.things.size() == 3);

    Begin();
    g_game.clips["builder_throw"] = {"throw_ped2", "throw_ball"};
    Play({L"throw"});
    Until([] { return Printed(L"didn't start its clips", Tone::Error); });
    Check("animscene: without your clip it doesn't play", Printed(L"didn't start its clips", Tone::Error) && g_game.things.size() == 3);

    Begin();
    g_game.clips["builder_throw"] = {"throw_ped1", "throw_ball"};
    Plays({L"throw"});
    Check("animscene: says whose clip is missing", Until([] { return Printed(L"start the clip of ped2", Tone::Error); }) && g_game.lines.size() == 2);
    g_game.loadingScreen = true;
    Frames(2);
    g_game.loadingScreen = false;
    g_game.things = {{kYou, {Kind::Ped, "player_story000_01", {10, 20, 5}}}};
    Play({L"stop"});
    Frames(2);
    Check("animscene: loading a save ends it", Said(L"No scene is on.", Tone::Good));

    g_game.ready = false;
    Play({L"throw"});
    Check("animscene: not without the game", Said(L"isn't ready", Tone::Error));
    g_game.ready = true;
}
} // namespace

void TestScenes()
{
    TestFile();
    TestTogether();
    TestWorld();
    TestWall();
    TestFromTheAir();
    TestSeats();
    TestWalking();
    TestEffects();
    TestCameras();
    TestGuns();
    TestThreads();
    TestGoingAlong();
    TestLead();
    TestHandles();
    TestInterrupted();
    TestTrouble();
}
