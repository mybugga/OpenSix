#include "made_up_game.h"

#include <windows.h>

#include <algorithm>
#include <cmath>
#include <cstdarg>
#include <cstdio>
#include <cstring>
#include <deque>
#include <functional>
#include <utility>

#include "../larp/larp_console_text.h"
#include "../larp/larp_input.h"
#include "../larp/larp_marks.h"
#include "../larp/larp_names.h"
#include "../larp/larp_objects.h"
#include "../larp/larp_overlay.h"
#include "../larp/larp_script.h"
#include "../larp/larp_shv_world.h"
#include "../opensix_asi/mods_redirect.h"

MadeUpGame g_game;

namespace
{
struct Job
{
    std::function<bool()> step;
    std::function<void()> expired;
    int frames;
};

// Something the game is building; its handle appears in the task's object once it is there.
struct Building
{
    alignas(16) uint8_t task[0x40] = {};
    Thing thing;
    int frames = 3;
};

int g_failures;
bool g_inScript;
uint64_t g_nextHandle = 100;
int g_nextCamera = 1;
uint32_t g_effectsUsed;         // the dictionary the next effect is started from
std::vector<Job> g_jobs;
std::deque<Building> g_built;
alignas(16) uint8_t g_object[0x200];
const std::vector<Name> kNames{{NameKind::Object, L"prop_chest"}, {NameKind::Vehicle, L"bison"}};

const std::pair<const std::string, Kind>* ModelOfHash(uint64_t hash)
{
    for (const auto& model : g_game.models)
        if (ModelHash(model.first) == hash)
            return &model;
    return nullptr;
}

template <class T>
T Read(const uint64_t* args, size_t slot)
{
    T value;
    std::memcpy(&value, args + slot, sizeof(value));
    return value;
}

const std::map<std::string, bool>* EffectsOf(uint32_t dictionary)
{
    for (const auto& [name, effects] : g_game.effects)
        if (Joaat(name) == dictionary)
            return &effects;
    return nullptr;
}

// Starts an effect at a place or on an entity's bone, by the arguments of the game's calls for either.
int StartOne(const uint64_t* args, int count, bool loop, bool on)
{
    size_t at = on ? 4 : 1;
    const auto* effects = EffectsOf(std::exchange(g_effectsUsed, 0));
    Check("an effect is started as the game reads it", effects && count == static_cast<int>(at) + 10 && args[at + 8] == 1);
    Started started{static_cast<uint32_t>(args[0]), 0, on ? args[1] : 0, on ? Read<int>(args, 3) : 0, Read<Vec3>(args, at), Read<Vec3>(args, at + 2), Read<float>(args, at + 4)};
    if (effects && loop)
        for (const auto& [name, loops] : *effects)
            if (loops && Joaat(name) == started.effect)
                g_game.looping.insert(started.loop = static_cast<int>(g_game.started.size()) + 1);
    g_game.started.push_back(started);
    return started.loop;
}

// Makes a camera by the arguments of the game's call for it; -1 when there can be none.
int MakeCamera(const uint64_t* args, int count)
{
    Check("a camera is made as the game reads it", count == 8 && static_cast<uint32_t>(args[0]) == 0x019286A9 && !args[6] && args[7] == 2);
    if (!g_game.makesCameras)
        return -1;
    g_game.cameras[g_nextCamera] = {Read<Vec3>(args, 1), Read<Vec3>(args, 3), Read<float>(args, 5), g_game.script};
    return g_nextCamera++;
}

// Looks along a way, by the arguments of the game's call for it, and gives the look's handle.
int Look(const uint64_t* args, int count)
{
    Check("a look along a way is as the game reads it", count == 8 && args[4] == (1 | 2 | 16) && !args[7]);
    g_game.leftOut.push_back(args[5]);
    Vec3 from = Read<Vec3>(args, 0), to = Read<Vec3>(args, 2);
    std::optional<Side> met;
    if (g_game.wall)
    {
        const Vec3 &at = g_game.wall->at, &out = g_game.wall->out;
        auto above = [&](const Vec3& point) { return (point.x - at.x) * out.x + (point.y - at.y) * out.y + (point.z - at.z) * out.z; };
        if (float start = above(from), end = above(to); start > 0 && end <= 0)
        {
            float part = start / (start - end);
            met = {{from.x + (to.x - from.x) * part, from.y + (to.y - from.y) * part, from.z + (to.z - from.z) * part}, out};
        }
    }
    int handle = static_cast<int>(g_game.leftOut.size());
    g_game.looks[handle] = met;
    return handle;
}

// Gives what a look has met, once.
int LookMet(const uint64_t* args, int count)
{
    constexpr int kUnknown = 0, kDone = 2;
    Check("what is seen is asked for as the game reads it", count == 6 && !args[5] && args[1] && args[2] && args[3] && args[4] && !((args[2] | args[3] | args[4]) % 16));
    auto look = g_game.looks.find(Read<int>(args, 0));
    if (look == g_game.looks.end())
        return kUnknown;
    *reinterpret_cast<int*>(args[1]) = look->second.has_value();
    if (look->second)
    {
        *reinterpret_cast<Vec3*>(args[2]) = look->second->at;
        *reinterpret_cast<Vec3*>(args[3]) = look->second->out;
    }
    g_game.looks.erase(look);
    return kDone;
}

// Who sits on a seat of a vehicle; 0 for nobody.
uint64_t OnSeat(uint64_t vehicle, int seat)
{
    for (const auto& [handle, thing] : g_game.things)
        if (thing.kind == Kind::Ped && vehicle && thing.in == vehicle && thing.seat == seat)
            return handle;
    return 0;
}

uint64_t Build(Kind kind, uint64_t model, const Vec3& at, float heading)
{
    const auto* known = ModelOfHash(model);
    Check("the game is asked for models it has", known && known->second == kind);
    Building& building = g_built.emplace_back();
    building.thing.kind = kind;
    building.thing.model = known ? known->first : std::string();
    building.thing.at = at;
    building.thing.turn.z = heading;
    return reinterpret_cast<uint64_t>(building.task);
}

void PlayCall(const uint64_t* args)
{
    const uint8_t* fields = reinterpret_cast<const uint8_t*>(args[2]) + 8;
    if (fields != g_object + 0x18)
    {
        Check("a clip's settings are given as the scripts give theirs", false);
        return;
    }
    Played played{};
    auto read = [&](size_t field, auto& value) { std::memcpy(&value, fields + field, sizeof(value)); };
    played.entity = Read<Guid>(args, 0);
    read(0x00, played.dictionary), read(0x04, played.clip), read(0x08, played.phase), read(0x0C, played.speed), read(0x10, played.weight);
    read(0x14, played.mask), read(0x18, played.blendIn), read(0x1C, played.blendOut), read(0x20, played.duration), read(0x2C, played.physics);
    read(0x30, played.play), read(0x38, played.task), read(0x40, played.limbs), read(0x48, played.unknown48);
    read(0x50, played.at), read(0x60, played.turn), read(0x7C, played.order);
    for (float* angle : {&played.turn.x, &played.turn.y, &played.turn.z})
        *angle *= kQuarter / 90;     // the game takes degrees here
    played.frame = g_game.frame;
    g_game.calls.push_back(played);
    for (const auto& [dictionary, clips] : g_game.clips)
        for (const std::string& clip : clips)
            if (Joaat(dictionary) == played.dictionary && Joaat(clip) == played.clip)
            {
                Thing& thing = g_game.things[played.entity.low];
                thing.dictionary = played.dictionary;
                thing.clip = played.clip;
                thing.beside = played.task & 1;
                thing.speed = played.speed;
            }
}

float PhaseOf(const Thing& thing)
{
    if (!thing.clip || g_game.frame < thing.awakeFrom)
        return 0;
    return thing.speed < 0.1f ? 0.001f : g_game.phase;
}
} // namespace

void Check(const char* name, bool condition)
{
    std::printf("%s %s\n", condition ? "ok  " : "FAIL", name);
    if (!condition)
        g_failures++;
}

int Failures() { return g_failures; }

void Frames(int count)
{
    for (; count > 0 && !g_jobs.empty(); count--)
    {
        g_game.frame++;
        const ThreadEntry* runs = ThreadToRunAs(g_game.threads.data(), static_cast<uint32_t>(g_game.threads.size()), g_game.script,
            [](const ThreadEntry& entry) { return entry.thread != nullptr; });
        g_game.script = runs ? runs->id : 0;
        for (Building& building : g_built)
            if (building.frames > 0 && --building.frames == 0)
            {
                Guid handle{g_nextHandle++};
                if (building.thing.kind == Kind::Vehicle)
                    building.thing.awakeFrom = g_game.frame + g_game.framesToWake;
                g_game.things[handle.low] = building.thing;
                std::memcpy(building.task + 0x28, &handle, sizeof(handle));
            }
        for (auto& [handle, thing] : g_game.things)
            if (thing.drawsIn > 0 && --thing.drawsIn == 0)
            {
                thing.gun = g_nextHandle++;
                g_game.things[thing.gun] = {Kind::Object, thing.draws, thing.at};
            }
        g_inScript = true;
        std::vector<Job> jobs = std::move(g_jobs);
        g_jobs.clear();
        for (Job& job : jobs)
        {
            if (g_game.scriptsRun && job.step())
                continue;
            if (--job.frames > 0)
                g_jobs.push_back(std::move(job));
            else if (job.expired)
                job.expired();
        }
        g_inScript = false;
    }
}

bool Until(const std::function<bool()>& done)
{
    for (ULONGLONG since = GetTickCount64(); GetTickCount64() - since < 5000; Sleep(1))
    {
        if (done())
            return true;
        Frames(1);
    }
    return false;
}

void EndClips()
{
    for (auto& [handle, thing] : g_game.things)
        thing.clip = 0;
}

void EndScript()
{
    std::erase_if(g_game.threads, [](const ThreadEntry& entry) { return entry.id == g_game.script; });
    std::erase_if(g_game.cameras, [](const auto& camera) { return camera.second.script == g_game.script; });
    g_game.showing.erase(g_game.script);
}

int BoneNumber(const char* bone) { return static_cast<int>(Joaat(bone) % 500); }

bool Printed(const wchar_t* text, Tone tone)
{
    return std::any_of(g_game.lines.begin(), g_game.lines.end(), [&](const auto& line) { return line.first == tone && line.second.find(text) != std::wstring::npos; });
}

bool Said(const wchar_t* text, Tone tone) { return g_game.lines.size() == 1 && Printed(text, tone); }

bool Near(float a, float b) { return std::abs(a - b) < 0.001f; }
bool Near(const Vec3& a, const Vec3& b) { return Near(a.x, b.x) && Near(a.y, b.y) && Near(a.z, b.z); }

// What the commands use of the rest of the console.

bool GameReady(std::wstring& why)
{
    why = L"no game";
    return g_game.ready;
}

bool KeyDown(int)
{
    return false;
}

void ConsolePrint(Tone tone, const wchar_t* format, ...)
{
    wchar_t line[512];
    va_list args;
    va_start(args, format);
    _vsnwprintf_s(line, _TRUNCATE, format, args);
    va_end(args);
    g_game.lines.emplace_back(tone, line);
}

void CopyText(const std::wstring& text) { g_game.copied = text; }
std::wstring ConsoleGameFolder() { return L"G:\\game"; }
void ModsLogLine(const wchar_t*, ...) {}

std::wstring ReadText(const std::wstring& path)
{
    const std::wstring folder = L"G:\\game\\mods\\opensix\\scenes\\";
    auto file = path.starts_with(folder) ? g_game.files.find(path.substr(folder.size())) : g_game.files.end();
    return file == g_game.files.end() ? std::wstring() : file->second;
}

const std::vector<Name>& KnownNames() { return kNames; }

const Name* FindModel(uint64_t model)
{
    auto found = std::find_if(kNames.begin(), kNames.end(), [&](const Name& name) { return ModelHash(ToUtf8(name.name)) == model; });
    return found == kNames.end() ? nullptr : &*found;
}

void PostJob(std::function<bool()> step, unsigned timeoutMs, std::function<void()> expired)
{
    g_jobs.push_back({std::move(step), std::move(expired), static_cast<int>(timeoutMs / 16)});
}

HeldObject::~HeldObject() {}
void HeldObject::Hold(uint64_t object) { m_object = object; }
uint64_t HeldObject::Place() const { return m_object; }
std::wstring HeldObject::State() const { return {}; }

void MarkVehicle(const Guid&) {}
void MarkBeforeDelete(const Guid&) {}
void MarksFrame(const Guid&, uint64_t) {}
bool RememberedByGame(const Guid&) { return false; }
void ForgetOutfit(const Guid&) {}
void OutfitFrame() {}
bool ConsoleOpen() { return false; }
HWND GameWindow() { return nullptr; }
uint8_t* GameBase() { return nullptr; }
size_t GameSize() { return 0; }
void* NativeHandler(uint64_t) { return nullptr; }

bool CanBuildThings() { return g_inScript; }

void* NewScriptObject(int type)
{
    std::memset(g_object, 0, sizeof(g_object));
    return type == 32 && g_inScript ? g_object : nullptr;
}

// The game's lists of what is around.

std::wstring FindWorld() { return {}; }
bool WorldPoolsFound() { return true; }

int32_t WorldNearby(uint32_t type, const Around& around, Nearby* out, int32_t count)
{
    Kind kind = type == 2 ? Kind::Vehicle : type == 3 ? Kind::Ped : Kind::Object;
    int32_t found = 0;
    for (const auto& [handle, thing] : g_game.things)
        if (thing.kind == kind && std::hypot(thing.at.x - around.x, thing.at.y - around.y, thing.at.z - around.z) <= around.metres && found < count)
            out[found++] = {type, static_cast<uint32_t>(handle), 0, ModelHash(thing.model), thing.at.x, thing.at.y, thing.at.z, {thing.known ? handle : 0, 0}};
    return found;
}

int32_t WorldLiveCount(uint32_t)
{
    return static_cast<int32_t>(g_game.things.size());
}

ShviGuid WorldHandle(const Nearby& entity)
{
    if (!g_game.handles && !entity.handle.lo)
        return {};
    g_game.things[entity.index].known = true;
    return {entity.index, 0};
}

// Its natives.

bool NativeCall::Invoke(uint64_t hash)
{
    if (!g_inScript)
        Check("natives only run in a game script", false);
    std::memset(m_result, 0, sizeof(m_result));
    auto give = [&](const auto& value) { std::memcpy(m_result, &value, sizeof(value)); };
    auto found = g_game.things.find(m_args[0]);
    Thing none, &thing = found == g_game.things.end() ? none : found->second;
    const auto* model = ModelOfHash(m_args[0]);
    auto made = g_game.cameras.find(Read<int>(m_args, 0));
    Camera* camera = made == g_game.cameras.end() ? nullptr : &made->second;
    switch (hash)
    {
    // The player, entities and where they are.
    case 0x2DFE46C8D8A0DAA1ull: give(Guid{g_game.you}); break;
    case 0x26A8372BB81C7A4Full: break;
    case 0xF47CF152597E83EEull: *reinterpret_cast<Guid*>(m_args[1]) = {g_game.aimed}; break;
    case 0xD1F0E9882BD42914ull: m_result[0] = found != g_game.things.end(); break;
    case 0x6DEF2C9A2589560Cull: give(ModelHash(thing.model)); break;
    case 0xD225B15A307E896Eull: m_result[0] = thing.kind == Kind::Ped; break;
    case 0xA03313B33C26950Bull: m_result[0] = thing.kind == Kind::Vehicle; break;
    case 0x6C660BB25792A0F9ull: give(thing.at); break;
    case 0x91D0AAF83DCF226Aull: give(thing.turn.z); break;
    case 0xE5D157829F6B52FEull: give(Guid{thing.in}); break;
    case 0xE1CEBD1DD4CBAE05ull:
        m_result[0] = g_game.ground && Read<Vec3>(m_args, 0).z >= g_game.groundHeight;
        *reinterpret_cast<float*>(m_args[3]) = g_game.groundHeight;
        break;
    case 0x5CE1AA79C886F927ull: give(Look(m_args, m_count)); break;
    case 0xAEF704E212175383ull: give(LookMet(m_args, m_count)); break;
    case 0x6F9A64F38E2B40A7ull: m_result[0] = g_game.loadingScreen; break;
    case 0x582C0998B0981713ull: give(g_game.clock); break;
    case 0xEB31C3C7A18DFDD6ull: give(g_game.step); break;
    case 0x27306B56B7FA2D4Eull: give(thing.goes); break;
    case 0xA12259A42077DD3Aull: g_game.teleports.push_back(Read<Vec3>(m_args, 1)); break;
    case 0x8D34043E3C6231B9ull: m_result[0] = true; break;
    // What the player does.
    case 0x5ACC207E04945AEFull: give(g_game.speed); break;
    case 0x4C80A64DFE011982ull: m_result[0] = !thing.in; break;
    case 0xB41E31626C906982ull: m_result[0] = g_game.aims; break;
    case 0xFF5F4068312543A6ull:
    case 0x0E3B205C046D5EFDull:
    case 0xB74019DCAC1734B0ull:
    case 0x0A8CF4A1EE838F2Eull:
    case 0xED6A4B3D621CD89Cull:
    case 0xA7E3A4AAB81B1688ull:
    case 0x0D0FF113D58B1E2Aull: m_result[0] = hash == g_game.doing; break;
    // (In no way at all is not fighting.)
    case 0x0667F0282335E6E2ull: m_result[0] = hash == g_game.doing && Read<int>(m_args, 2) == -1; break;
    case 0x7736AFC7CCE82124ull:
    case 0x9C3A7C8B37E7C516ull:
        // (Only with the 1 that the game's scripts give.)
        m_result[0] = m_args[0] == g_game.you && m_args[2] == 1 && (hash == 0x7736AFC7CCE82124ull ? g_game.dead : g_game.arrested);
        break;
    // Models.
    case 0x8E930071290C4928ull:
    case 0xF848F103C6D37271ull: m_result[0] = model != nullptr; break;
    case 0x292E82253C0F6216ull: m_result[0] = model && model->second == Kind::Ped; break;
    case 0xD21824F5CAB09D98ull: m_result[0] = model && model->second == Kind::Vehicle; break;
    case 0x9DB903CF05D701C5ull:
    case 0xD742B065B5269106ull: break;
    case 0x622A2E49ED7C4747ull: m_result[0] = true; break;
    // Building and deleting.
    case 0xC3A8018F37C83A00ull: give(Build(Kind::Ped, m_args[0], Read<Vec3>(m_args, 1), Read<float>(m_args, 3))); break;
    case 0x62D7F2A8EC299D67ull: give(Build(Kind::Object, m_args[0], Read<Vec3>(m_args, 1), 0)); break;
    case 0xE964952958DEF7B3ull: give(Build(Kind::Vehicle, m_args[0], Read<Vec3>(m_args, 4), Read<float>(m_args, 6))); break;
    case 0xF7D1A79123E63D77ull: break;
    case 0x066C9A3A33F10EBFull:
    case 0x78DD3D9C6CE6EBD9ull:
    case 0x73B58F071DF56F62ull:
    {
        uint64_t handle = reinterpret_cast<const Guid*>(m_args[0])->low;
        Kind kind = hash == 0x066C9A3A33F10EBFull ? Kind::Ped : hash == 0x78DD3D9C6CE6EBD9ull ? Kind::Object : Kind::Vehicle;
        Check("what is deleted is there and of that kind", g_game.things.contains(handle) && g_game.things[handle].kind == kind && handle != g_game.you);
        g_game.things.erase(handle);
        break;
    }
    // Moving, seats and attaching.
    case 0x53E25C7ADC65CCAEull: thing.at = Read<Vec3>(m_args, 2); break;
    case 0x0121BBE16337CEB2ull: thing.turn = Read<Vec3>(m_args, 2); break;
    case 0x294E68AB82610485ull: thing.frozen = m_args[2] != 0; break;
    case 0xF6BAC47309907DF6ull: thing.solid = m_args[2] != 0; break;
    case 0xD33613CFE552CF8Aull: m_result[0] = thing.engine; break;
    case 0x3465D18749B305EBull: thing.engine = m_args[2] != 0; break;
    case 0x6241EB3F464A92E9ull: m_result[0] = m_args[0] == ModelHash("maverick"); break;
    case 0xEF04CB3267A60B06ull: thing.blades = true; break;
    case 0x60ED09180606D50Bull: thing.ahead = Read<float>(m_args, 2); break;
    case 0x0F1DF8CF8EFCEE52ull: thing.awake = true; break;
    case 0x9268240B607556B2ull: thing.blocked = m_args[2] != 0; break;
    case 0x8F49AC9944BF22DDull: give(Guid{OnSeat(m_args[0], Read<int>(m_args, 2))}); break;
    case 0xD86446245C11B5F8ull: m_result[0] = thing.in && thing.in == m_args[2]; break;
    case 0x44C88ED01F49E127ull:
        g_game.warpedOut.push_back(m_args[0]);
        thing.in = 0;
        break;
    case 0x61E3F9C208A4F29Dull:
        Check("a ped is put on a free seat, and out of another one before", !thing.in && !OnSeat(m_args[2], Read<int>(m_args, 4)));
        thing.in = m_args[2];
        thing.seat = Read<int>(m_args, 4);
        break;
    case 0x3893EDB145357016ull: give(static_cast<int>(static_cast<uint32_t>(m_args[2]) % 500)); break;
    case 0x54F86920946442C7ull:
        thing.attachments++;
        thing.on = m_args[2];
        thing.bone = Read<int>(m_args, 4);
        thing.offset = Read<Vec3>(m_args, 5);
        thing.angles = Read<Vec3>(m_args, 7);
        thing.flags = static_cast<int>(m_args[9] | m_args[10] << 1 | m_args[11] << 2 | m_args[12] << 3);
        break;
    case 0x4071352C9B321629ull: thing.on = 0; break;
    // Clips.
    case 0xF280EAF2AC80BB34ull:
        for (const auto& [dictionary, clips] : g_game.clips)
            m_result[0] |= Joaat(dictionary) == static_cast<uint32_t>(m_args[0]);
        break;
    case 0xCDE06B4B579D5D52ull: g_game.framesToLoad = std::max(g_game.framesToLoad - 1, 0); break;
    case 0xFF64BF35D8009017ull: m_result[0] = g_game.framesToLoad == 0; break;
    case 0xB818030E885E113Aull: PlayCall(m_args); break;
    case 0x593B6EB7211B62A3ull:
        m_result[0] = m_args[4] == 1 && thing.clip && thing.dictionary == static_cast<uint32_t>(m_args[2]) && thing.clip == static_cast<uint32_t>(m_args[3]);
        break;
    case 0x61D7758C9D8ADFC7ull: give(PhaseOf(thing)); break;
    case 0xE9500D321E10C3EDull:
        g_game.cleared.push_back(m_args[0]);
        thing.clip = 0;
        break;
    case 0x06DF28F8E8931309ull:
        g_game.secondCleared.push_back(m_args[0]);
        thing.clip = thing.beside ? 0 : thing.clip;
        break;
    case 0x79216EA6879A6E26ull:
        g_game.stopped.push_back(m_args[0]);
        thing.clip = 0;
        break;
    // Weapons.
    case 0xF6B90B9A3B4F8493ull:
        Check("a weapon is given as the scripts give one", m_count == 10 && thing.kind == Kind::Ped && static_cast<uint32_t>(m_args[5]) == 1 && m_args[9] == 2244);
        if (auto weapon = g_game.weapons.find(static_cast<uint32_t>(m_args[4])); weapon != g_game.weapons.end() && static_cast<uint32_t>(m_args[7]) == 1)
        {
            thing.draws = weapon->second;
            thing.drawsIn = 4;
        }
        break;
    case 0x650F4A03C4C6F56Cull: give(Guid{thing.gun}); break;
    case 0x40BE3B9CE6EC01B3ull:
        thing.weaponFlags = m_args[3] ? thing.weaponFlags | (Read<int>(m_args, 2) == 648) : thing.weaponFlags | (Read<int>(m_args, 2) == 609) << 1;
        break;
    case 0x4BFA2EE339598764ull:
        Check("a weapon is taken from a ped as the scripts take it", thing.weaponFlags == 3);
        give(Guid{std::exchange(thing.gun, 0)});
        break;
    case 0xF293FF178DF6CD4Bull: break;
    case 0x37B27ED0E86B4B03ull: thing.visible = m_args[2] != 0; break;
    case 0x465FE2ABC5781BB4ull: *reinterpret_cast<uint64_t*>(m_args[2]) = g_game.inHand; break;
    case 0x21C39C1303337791ull:
        Check("a weapon is put away as the scripts do it", m_args[0] == kYou && m_args[2] == 2 && m_args[3] == 1);
        g_game.inHand = 0x5595784F;
        break;
    case 0xAB6883F352096D4Dull:
        Check("a weapon is drawn as the scripts do it", m_args[0] == kYou && m_count == 8 && m_args[3] == 1 && m_args[7] == 4);
        g_game.inHand = static_cast<uint32_t>(m_args[2]);
        break;
    case 0x4F1ED7B7E7660CD7ull:
    {
        Vec3 offset = Read<Vec3>(m_args, 2);
        give(Vec3{thing.at.x + offset.x, thing.at.y + offset.y, thing.at.z + offset.z});
        break;
    }
    case 0x389F90D37989AB34ull:
        Check("a bullet is fired as the scripts fire it", m_count == 12 && m_args[5] == 1 && m_args[9] == 1 && Read<float>(m_args, 10) == -1.0f);
        g_game.bullets.push_back({Read<Vec3>(m_args, 0), Read<Vec3>(m_args, 2), Read<int>(m_args, 4), static_cast<uint32_t>(m_args[6]), m_args[7]});
        break;
    // Particle effects.
    case 0x43F2B1700D4DCAC4ull: break;
    case 0x6EC70A299A448D0Dull: m_result[0] = EffectsOf(static_cast<uint32_t>(m_args[0])) != nullptr; break;
    case 0x3DCB22ED5EF24F80ull: g_effectsUsed = static_cast<uint32_t>(m_args[0]); break;
    case 0xAEF262DAD70A4BA1ull: StartOne(m_args, m_count, false, false); break;
    case 0x98DF1D7AC33CD18Cull: give(StartOne(m_args, m_count, true, false)); break;
    case 0x57CE79C1E5D77DA6ull: StartOne(m_args, m_count, false, true); break;
    case 0x4F8D9BFB6F7973B3ull: give(StartOne(m_args, m_count, true, true)); break;
    case 0x9E1770D5622A500Aull: m_result[0] = g_game.looping.contains(static_cast<int>(m_args[0])); break;
    case 0xF774ECC4DD68F0C5ull: g_game.looping.erase(static_cast<int>(m_args[0])); break;
    // Cameras.
    case 0xD81D29F467466460ull: give(MakeCamera(m_args, m_count)); break;
    case 0x89B028FBEAC52BA8ull: m_result[0] = camera != nullptr; break;
    case 0x1B6BD1B0CCD7EE98ull:
        if (m_args[0])
            g_game.showing.insert(g_game.script);
        else
            g_game.showing.erase(g_game.script);
        break;
    case 0x9EC7FF3778D6A435ull:
    case 0x2802AEBAB1981F49ull:
    case 0x611B6219061182BEull:
    case 0xF52878E69C20597Eull:
    case 0x77262BD6D89991A6ull:
        Check("only a camera that is there is moved or put away", camera != nullptr);
        if (!camera)
            break;
        if (hash == 0x9EC7FF3778D6A435ull)
            camera->on = m_args[1] != 0;
        else if (hash == 0x2802AEBAB1981F49ull)
        {
            // (Only its own script takes it away.)
            if (camera->script == g_game.script)
                g_game.cameras.erase(made);
        }
        else if (hash == 0x611B6219061182BEull)
        {
            camera->at = Read<Vec3>(m_args, 1);
            camera->jumps += m_args[3] != 0;
        }
        else if (hash == 0xF52878E69C20597Eull)
        {
            Check("a camera is turned as the game reads it", m_count == 5 && m_args[3] == 2);
            camera->turn = Read<Vec3>(m_args, 1);
        }
        else
            camera->degrees = Read<float>(m_args, 1);
        break;
    default:
        std::printf("native %016llX\n", hash);
        Check("only natives the made-up game has", false);
        return false;
    }
    return true;
}
