// Tests the console's `seat` command (larp/larp_seat.cpp) on a made-up game: a vehicle at (100, 200, 10) turned a
// quarter, with a driver in it. Prints "ok"/"FAIL" lines for run.ps1 and exits non-zero on a failure.
#include "../larp/larp_seat.cpp"

#include <cstdarg>
#include <cstdio>
#include <map>
#include <vector>

namespace
{
int g_failures;

void Check(const char* name, bool condition)
{
    std::printf("%s %s\n", condition ? "ok  " : "FAIL", name);
    if (!condition)
        g_failures++;
}

constexpr uint64_t kDriver = 1, kCar = 2, kOtherCar = 3;
bool g_ready = true, g_inside = true, g_carGone = false, g_unreadable = false;
std::vector<std::wstring> g_lines, g_log;

// Bones by entity and name: index and place in the vehicle.
struct Placed
{
    int index;
    Vec3 at;
};
std::map<std::pair<uint64_t, uint32_t>, Placed> g_bones = {
    {{kDriver, Joaat("SKEL_Pelvis")}, {4, {-0.8f, 5.06f, 0.21f}}},
    {{kCar, Joaat("seat_dside_f")}, {169, {-0.56f, 2.77f, 0.57f}}},
    {{kCar, Joaat("steeringwheel")}, {182, {-0.56f, 3.22f, 0.79f}}},
};

Vec3 ToWorld(const Vec3& p) { return {100 - p.y, 200 + p.x, 10 + p.z}; }

struct Entity
{
    uint8_t bytes[0x100] = {};
} g_driver, g_car, g_otherCar;
alignas(16) uint8_t g_record[kRecordSize];
bool g_attached = true;

uint8_t* Resolve(const Guid* guid)
{
    if (g_unreadable)
        return reinterpret_cast<uint8_t*>(8);
    return guid->low == kDriver ? g_driver.bytes : guid->low == kCar ? g_car.bytes : g_otherCar.bytes;
}

uint8_t* Find(uint32_t index) { return g_attached && index == 77 ? g_record : nullptr; }

uint8_t g_handler[0x40], g_body[0x40], g_jump[8], g_parentOf[16];

void Call(uint8_t* at, const void* target, uint8_t opcode = 0xE8)
{
    int32_t offset = static_cast<int32_t>(static_cast<const uint8_t*>(target) - (at + 5));
    *at = opcode;
    std::memcpy(at + 1, &offset, sizeof(offset));
}

bool Said(const std::vector<std::wstring>& lines, const wchar_t* text)
{
    for (const std::wstring& line : lines)
        if (line.find(text) != std::wstring::npos)
            return true;
    return false;
}

void Seat()
{
    g_lines.clear();
    g_log.clear();
    SeatCommand({});
}

void Write(std::vector<std::wstring>& to, const wchar_t* format, va_list args)
{
    wchar_t line[512];
    _vsnwprintf_s(line, _TRUNCATE, format, args);
    to.push_back(line);
}
}

bool NativeCall::Invoke(uint64_t hash)
{
    auto Return = [this](const auto& value) { std::memcpy(m_result, &value, sizeof(value)); };
    switch (hash)
    {
    case kGetPlayerPed:
        m_result[0] = kDriver;
        break;
    case kGetVehiclePedIsUsing:
        m_result[0] = g_inside ? kCar : 0;
        break;
    case kDoesEntityExist:
        m_result[0] = m_args[0] != 0 && !g_carGone;
        break;
    case kGetEntityModel:
        m_result[0] = 7;
        break;
    case kGetEntityCoords:
        Return(ToWorld({-0.56f, 2.77f, 0.57f}));
        break;
    case kGetBoneIndex:
    {
        auto bone = g_bones.find({m_args[0], static_cast<uint32_t>(m_args[2])});
        Return(bone == g_bones.end() ? -1 : bone->second.index);
        break;
    }
    case kGetBonePlace:
        for (const auto& [key, bone] : g_bones)
            if (key.first == m_args[0] && bone.index == static_cast<int>(m_args[2]))
                Return(ToWorld(bone.at));
        break;
    case kGetPlaceInEntity:
    {
        Vec3 world;
        std::memcpy(&world, &m_args[2], sizeof(world));
        Return(Vec3{world.y - 200, 100 - world.x, world.z - 10});
        break;
    }
    default:
        std::printf("FAIL a native the test doesn't know: %016llX\n", hash);
        g_failures++;
    }
    return true;
}

void* NativeHandler(uint64_t hash) { return hash == kGetAttachedTo ? g_handler : nullptr; }

uint8_t* RipTarget(const uint8_t* at, int instructionEnd)
{
    int32_t offset;
    std::memcpy(&offset, at, sizeof(offset));
    return const_cast<uint8_t*>(at) + instructionEnd + offset;
}

bool GameReady(std::wstring& why)
{
    why = L"no game";
    return g_ready;
}

void PostJob(std::function<bool()> step, unsigned, std::function<void()>) { Check("seat: done in one step", step()); }

const Name* FindModel(uint64_t)
{
    static const Name name = {NameKind::Vehicle, L"testbus", {}, L""};
    return &name;
}

void ConsolePrint(Tone, const wchar_t* format, ...)
{
    va_list args;
    va_start(args, format);
    Write(g_lines, format, args);
    va_end(args);
}

void ModsLogLine(const wchar_t* format, ...)
{
    va_list args;
    va_start(args, format);
    Write(g_log, format, args);
    va_end(args);
}

int main()
{
    Call(g_handler + 0x37, g_body);
    Call(g_body + 0x2B, reinterpret_cast<const void*>(&Resolve));
    Call(g_body + 0x3B, g_jump);
    Call(g_jump, g_parentOf, 0xE9);
    Call(g_parentOf + 4, reinterpret_cast<const void*>(&Find));
    uint32_t index = 77;
    std::memcpy(g_driver.bytes + 0x9C, &index, sizeof(index));
    uint8_t* parent = g_car.bytes;
    std::memcpy(g_record + kParentAt, &parent, sizeof(parent));
    float offset = -2.29f;
    std::memcpy(g_record + 0x44, &offset, sizeof(offset));
    int16_t bone = 169;
    std::memcpy(g_record + kBoneAt, &bone, sizeof(bone));
    g_record[kStateAt] = 2;

    g_ready = false;
    Seat();
    Check("seat: says when the game isn't ready", g_lines.size() == 1 && Said(g_lines, L"isn't ready"));
    g_ready = true;

    g_inside = false;
    Seat();
    Check("seat: on foot with nothing measured yet it asks for a vehicle", g_lines.size() == 1 && Said(g_lines, L"Get in a vehicle first"));
    g_inside = true;

    Seat();
    Check("seat: names the vehicle", Said(g_lines, L"In testbus"));
    Check("seat: the body's own place in the vehicle", Said(g_lines, L"body's own place (-1): -0.560 2.770 0.570"));
    Check("seat: the hips in the vehicle", Said(g_lines, L"body hips (4): -0.800 5.060 0.210"));
    Check("seat: the seat bone and the wheel", Said(g_lines, L"seat bone (169): -0.560 2.770 0.570") && Said(g_lines, L"steering wheel (182): -0.560 3.220 0.790"));
    Check("seat: bones the vehicle hasn't are left out", !Said(g_lines, L"yoke") && !Said(g_lines, L"handlebars"));
    Check("seat: what holds the player", Said(g_lines, L"attachment: to this vehicle, bone 169, state 2"));
    Check("seat: the log has the places and the whole record", Said(g_log, L"body hips (4): -0.800 5.060 0.210") && Said(g_log, L"seat: +040") && Said(g_log, L" -2.29 ") && Said(g_log, L"seat: +140"));

    parent = g_otherCar.bytes;
    std::memcpy(g_record + kParentAt, &parent, sizeof(parent));
    Seat();
    Check("seat: held by something else", Said(g_lines, L"attachment: to something else"));
    g_attached = false;
    Seat();
    Check("seat: held by nothing", Said(g_lines, L"attachment: none"));
    g_attached = true;
    g_unreadable = true;
    Seat();
    Check("seat: a record that can't be read is none, not a crash", Said(g_lines, L"attachment: none"));
    g_unreadable = false;
    g_jump[0] = 0x90;
    Seat();
    Check("seat: another build of the game still gets the places", Said(g_lines, L"body hips (4)") && Said(g_lines, L"not where this build"));
    g_jump[0] = 0xE9;

    g_inside = false;
    Seat();
    Check("seat: on foot it measures from the last vehicle", Said(g_lines, L"On foot, from testbus") && Said(g_lines, L"body's own place"));
    g_carGone = true;
    Seat();
    Check("seat: a vehicle that is gone is not measured from", g_lines.size() == 1 && Said(g_lines, L"Get in a vehicle first"));

    return g_failures == 0 ? 0 : 1;
}
