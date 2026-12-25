// The console's `anim`, `stopanim` and `near`, and playing clips for `animscene`. Natives and their arguments as the
// game's code and its story scripts have them (game_scarlett_master 930.048.020). The call that plays a clip takes peds,
// objects and vehicles alike, and its settings in an object of the scripts; docs/formats/gta6-animation-playing.md tells
// what is known of each.
#include "larp_animations.h"

#include <windows.h>

#include <algorithm>
#include <cmath>
#include <memory>

#include "larp_console.h"
#include "larp_console_text.h"
#include "larp_game_commands.h"
#include "larp_names.h"
#include "larp_script.h"
#include "larp_shv_world.h"

namespace
{
constexpr uint64_t kIsEntityAPed = 0xD225B15A307E896Eull, kClearPedTasks = 0xE9500D321E10C3EDull, kClearSecondaryTask = 0x06DF28F8E8931309ull;
constexpr uint64_t kDoesDictionaryExist = 0xF280EAF2AC80BB34ull, kRequestDictionary = 0xCDE06B4B579D5D52ull,
    kHasDictionaryLoaded = 0xFF64BF35D8009017ull, kPlay = 0xB818030E885E113Aull, kIsPlaying = 0x593B6EB7211B62A3ull,
    kGetPhase = 0x61D7758C9D8ADFC7ull, kStopPlaying = 0x79216EA6879A6E26ull;

// The class of the play call's settings, a type id of the game's "native" script module.
constexpr int kPlayCall = 32;
// The bit of the settings that has the clip's own way counted from the point given with them.
constexpr uint64_t kPlayFromPoint = 0x100;
constexpr int kZThenXThenY = 2;

constexpr unsigned kLoadMs = 12000, kStartMs = 700;
constexpr float kFastest = 10.0f, kLongestBlend = 10.0f, kDegrees = 180.0f / 3.14159265f;
constexpr float kNear = 50.0f;
constexpr size_t kNearShown = 12;

enum class Who
{
    Player,
    LastSpawned,
    AimedAt,
};

struct Request
{
    std::wstring dictionary;
    std::wstring clip;
    PlaySettings settings;
    Who who = Who::Player;
};

// The parts of a ped that can play alone, by the game's body masks.
struct Part
{
    const wchar_t* word;
    const char* mask;
};

constexpr Part kParts[] = {{L"walk", "BONEMASK_UPPERONLY"}, {L"arms", "BothArms_filter"}, {L"rightarm", "BONEMASK_ARMONLY_R"},
    {L"leftarm", "BONEMASK_ARMONLY_L"}, {L"head", "BONEMASK_HEADONLY"}};

// What others than the player play for `anim`. Script thread only.
std::vector<Playing> g_playing;

bool Refuse(const std::wstring& why)
{
    ConsolePrint(Tone::Error, L"%s", why.c_str());
    return false;
}

// The text of the file with a dictionary's scene; empty when it has none.
std::wstring SceneText(const std::wstring& dictionary)
{
    return dictionary.find_first_of(L"\\/:") != std::wstring::npos ? std::wstring()
        : ReadText(ConsoleGameFolder() + L"\\mods\\opensix\\scenes\\" + Lower(dictionary) + L".txt");
}

// Reads the words after the clip; false (saying why) when one is wrong. Without any about how it is played, that is as
// it was made.
bool ReadWords(const Args& args, Request& request)
{
    PlaySettings typed;
    bool how = false;
    size_t i = 2;
    auto next = [&] { return ++i < args.size() ? args[i] : std::wstring(); };
    auto play = [&](uint32_t mask)
    {
        typed.mask = mask;
        typed.task |= kTaskBesideMovement;
        typed.limbs |= kLimbsLegsWalkOn;
    };
    for (; i < args.size(); i++)
    {
        std::wstring word = Lower(args[i]);
        if (word == L"on")
        {
            std::wstring who = Lower(next());
            if (who != L"last" && who != L"aimed")
                return Refuse(L"Say on last (what you spawned last) or on aimed (what you aim at).");
            request.who = who == L"last" ? Who::LastSpawned : Who::AimedAt;
            continue;
        }
        how = true;
        auto part = std::find_if(std::begin(kParts), std::end(kParts), [&](const Part& known) { return word == known.word; });
        if (part != std::end(kParts))
            play(Joaat(part->mask));
        else if (word == L"mask")
        {
            std::wstring name = next();
            if (name.empty())
                return Refuse(L"Say the name of one of the game's body masks after mask.");
            play(static_cast<uint32_t>(NameHash(name)));
        }
        else if (word == L"loop")
            typed.play |= kPlayLoop;
        else if (word == L"keep")
            typed.play |= kPlayKeepPose;
        else if (word == L"untilmove")
            typed.task |= kTaskUntilMove;
        else if (word == L"speed")
        {
            if (!ParseFloat(next(), typed.speed) || !(typed.speed > 0 && typed.speed <= kFastest))
                return Refuse(L"The speed is a number up to 10 (1 is as it was made).");
        }
        else if (word == L"blend")
        {
            if (!ParseFloat(next(), typed.blendIn) || !(typed.blendIn >= 0 && typed.blendIn <= kLongestBlend))
                return Refuse(L"The blend is 0 to 10 seconds.");
            typed.blendOut = typed.blendIn;
        }
        else if (word == L"flags")
        {
            uint64_t bits[4] = {};
            for (uint64_t& field : bits)
                if (!ParseBits(next(), field))
                    return Refuse(L"flags takes four numbers: play, task, limbs, physics.");
            typed.play |= bits[0];
            typed.task |= bits[1];
            typed.limbs |= bits[2];
            typed.physics |= static_cast<uint32_t>(bits[3]);
        }
        else
            return Refuse(L"anim doesn't know \"" + args[i] + L"\". help anim lists the words.");
    }
    if (how)
        request.settings = typed;
    else if (auto scene = ReadScene(SceneText(request.dictionary)))
        request.settings = scene->plays;
    return true;
}

void Play(const Request& request)
{
    struct State
    {
        bool asked = false;
        ULONGLONG startedAt = 0;
        Playing playing;
    };
    auto state = std::make_shared<State>();
    PostJob([request, state]
    {
        const wchar_t *dictionary = request.dictionary.c_str(), *clip = request.clip.c_str();
        Playing& playing = state->playing;
        if (state->startedAt)
        {
            if (IsPlaying(playing))
                ConsolePrint(Tone::Good, L"Playing %s / %s%s.", dictionary, clip, request.settings.play & kPlayLoop ? L" (looping)" : L"");
            else if (GetTickCount64() - state->startedAt < kStartMs)
                return false;
            else
                ConsolePrint(Tone::Error, L"The game didn't start it: has %s a clip %s?", dictionary, clip);
            return true;
        }
        if (!state->asked)
        {
            state->asked = true;
            bool last = request.who == Who::LastSpawned;
            if (last && SpawnedList().empty())
            {
                ConsolePrint(Tone::Error, L"Nothing spawned from here is left.");
                return true;
            }
            playing = {request.who == Who::Player ? Player() : last ? SpawnedList().back().entity : AimedAt(), NameHash(request.dictionary), NameHash(request.clip),
                (request.settings.task & kTaskBesideMovement) != 0};
            if (!playing.entity.Valid())
            {
                ConsolePrint(Tone::Error, L"Aim at something with a weapon first.");
                return true;
            }
            if (!DictionaryExists(playing.dictionary))
            {
                ConsolePrint(Tone::Error, L"The game has no animation dictionary %s.", dictionary);
                return true;
            }
        }
        if (!DictionaryReady(playing.dictionary))
            return false;
        if (!Exists(playing.entity))
            ConsolePrint(Tone::Error, L"What was to play it is gone.");
        else
        {
            if (request.who == Who::Player)
                EndWalk();
            if (StartClip(playing, request.settings, nullptr))
            {
                if (request.who != Who::Player)
                    g_playing.push_back(playing);
                state->startedAt = GetTickCount64();
                return false;
            }
            ConsolePrint(Tone::Error, L"The game's animation request couldn't be made.");
        }
        return true;
    }, kLoadMs, [request, state]
    {
        if (state->asked)
            ConsolePrint(Tone::Error, L"The animation dictionary %s didn't load.", request.dictionary.c_str());
        else
            ConsolePrint(Tone::Error, L"The game's scripts can't play animations yet.");
    });
}
} // namespace

int NameHash(const std::wstring& name)
{
    return name.empty() ? 0 : static_cast<int>(Joaat(ToUtf8(name)));
}

bool DictionaryExists(int dictionary)
{
    return Native<bool>(kDoesDictionaryExist, dictionary);
}

bool DictionaryReady(int dictionary)
{
    Native(kRequestDictionary, dictionary);
    return Native<bool>(kHasDictionaryLoaded, dictionary) && CanBuildThings();
}

bool StartClip(const Playing& playing, const PlaySettings& settings, const ScenePlace* from, float phase)
{
    void* call = NewScriptObject(kPlayCall);
    if (!call)
        return false;
    SetScriptField<int32_t>(call, 0x00, playing.dictionary);
    SetScriptField<int32_t>(call, 0x04, playing.clip);
    SetScriptField<float>(call, 0x08, phase);
    SetScriptField<float>(call, 0x0C, settings.speed);
    SetScriptField<float>(call, 0x10, 1.0f);
    SetScriptField<uint32_t>(call, 0x14, settings.mask);
    SetScriptField<float>(call, 0x18, settings.blendIn);
    SetScriptField<float>(call, 0x1C, settings.blendOut);
    SetScriptField<int32_t>(call, 0x20, -1);  // to the clip's end
    SetScriptField<uint32_t>(call, 0x2C, settings.physics);
    SetScriptField<uint64_t>(call, 0x30, settings.play | (from ? kPlayFromPoint : 0));
    SetScriptField<uint64_t>(call, 0x38, settings.task);
    SetScriptField<uint64_t>(call, 0x40, settings.limbs);
    SetScriptField<float>(call, 0x48, -1.0f);
    if (from)
    {
        SetScriptField(call, 0x50, from->at);
        // (In degrees, other than an entity's rotation.)
        Vec3 turn = Angles(from->turn);
        SetScriptField(call, 0x60, Vec3{turn.x * kDegrees, turn.y * kDegrees, turn.z * kDegrees});
        SetScriptField<int32_t>(call, 0x7C, kZThenXThenY);
    }
    Native(kPlay, playing.entity, reinterpret_cast<uint64_t>(ScriptObjectArg(call)));
    return true;
}

bool IsPlaying(const Playing& playing)
{
    return Exists(playing.entity) && Native<bool>(kIsPlaying, playing.entity, playing.dictionary, playing.clip, 1);
}

float ClipPhase(const Playing& playing)
{
    return IsPlaying(playing) ? Native<float>(kGetPhase, playing.entity, playing.dictionary, playing.clip) : 0.0f;
}

void StopClip(const Playing& playing, bool alone)
{
    if (!IsPlaying(playing))
        return;
    if (alone || !Native<bool>(kIsEntityAPed, playing.entity))
        Native(kStopPlaying, playing.entity, playing.dictionary, playing.clip, 0.0f);
    else if (playing.beside)
        Native(kClearSecondaryTask, playing.entity);
    else
        Native(kClearPedTasks, playing.entity, false, uint64_t(0));
}

std::optional<Scene> SceneNamed(const std::wstring& name)
{
    std::wstring text = SceneText(L"builder_" + name);
    if (text.empty())
        text = SceneText(name);
    std::wstring problem;
    std::optional<Scene> scene = ReadScene(text, &problem);
    if (text.empty())
        ConsolePrint(Tone::Error, L"There is no animation %s from OpenSix's builder here.", name.c_str());
    else if (!problem.empty())
        ConsolePrint(Tone::Error, L"%s can't be played: %s", name.c_str(), problem.c_str());
    else if (!scene)
        ConsolePrint(Tone::Error, L"%s was installed by another version of OpenSix: install it again.", name.c_str());
    return scene;
}

void AnimCommand(const Args& args)
{
    if (!GameNow())
        return;
    Request request;
    request.dictionary = args[0];
    request.clip = args[1];
    if (ReadWords(args, request))
        Play(request);
}

std::vector<std::wstring> AnimWords(const std::wstring& before)
{
    if (SameText(before, L"on"))
        return {L"last", L"aimed"};
    std::vector<std::wstring> words{L"loop", L"keep", L"untilmove", L"speed", L"blend", L"mask", L"flags", L"on"};
    for (const Part& part : kParts)
        words.push_back(part.word);
    return words;
}

void StopAnimCommand(const Args&)
{
    if (!GameNow())
        return;
    PostJob([]
    {
        EndScene();
        EndWalk();
        // Whatever the player does, also what a menu started.
        Native(kClearPedTasks, Player(), false, uint64_t(0));
        for (const Playing& playing : g_playing)
            StopClip(playing);
        g_playing.clear();
        ConsolePrint(Tone::Good, L"Stopped.");
        return true;
    });
}

void NearCommand(const Args& args)
{
    if (!GameNow())
        return;
    FindWorld();
    if (!WorldPoolsFound())
    {
        ConsolePrint(Tone::Error, L"This game build's lists of what is around aren't where the console knows them.");
        return;
    }
    PostJob([args]
    {
        Place player = PlaceOf(Player());
        float sine = std::sin(player.heading), cosine = std::cos(player.heading);
        size_t shown = 0;
        for (const NearEntity& other : EntitiesNear(kNear))
        {
            const Name* known = FindModel(other.entity.model);
            wchar_t hash[24];
            swprintf_s(hash, L"0x%016llX", other.entity.model);
            std::wstring name = known ? known->name : hash;
            const wchar_t* kind = KindName(other.kind);
            std::wstring text = Lower(name) + L" " + kind;
            if (!std::all_of(args.begin(), args.end(), [&](const std::wstring& word) { return text.find(Lower(word)) != std::wstring::npos; }))
                continue;
            if (!shown++)
                CopyText(name);
            wchar_t turned[24] = L"";
            if (Guid entity = HandleOf(other); entity.Valid())
                swprintf_s(turned, L", turned %.0f", std::remainder((PlaceOf(entity).heading - player.heading) * kDegrees, 360.0f));
            float x = other.entity.x - player.at.x, y = other.entity.y - player.at.y;
            ConsolePrint(Tone::Text, L"%s  %s, %.1f m: %.2f right, %.2f ahead, %.2f up%s", name.c_str(), kind, other.distance, x * cosine + y * sine,
                y * cosine - x * sine, other.entity.z - player.at.z, turned);
            if (shown == kNearShown)
                break;
        }
        if (shown)
            ConsolePrint(Tone::Good, L"The nearest one's name is copied: OpenSix's Scene Builder adds it as a vehicle or prop.");
        else
            ConsolePrint(Tone::Text, L"Nothing like that within %.0f m.", kNear);
        return true;
    });
}
