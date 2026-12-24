// The console's `seat` command: where the player's body is in the vehicle, in the vehicle's own metres, beside its seat,
// steering wheel or stick, and the game's record of what holds the player (vehicle ports are checked with it). Reads only.
#include "larp_game_commands.h"

#include <windows.h>

#include <cstring>
#include <iterator>

#include "../opensix_asi/mods_redirect.h"
#include "larp_console.h"
#include "larp_names.h"
#include "larp_natives.h"
#include "larp_script.h"

namespace
{
constexpr uint64_t kGetPlayerPed = 0x2DFE46C8D8A0DAA1ull, kGetVehiclePedIsUsing = 0xE5D157829F6B52FEull, kDoesEntityExist = 0xD1F0E9882BD42914ull,
    kGetEntityModel = 0x6DEF2C9A2589560Cull, kGetEntityCoords = 0x6C660BB25792A0F9ull, kGetAttachedTo = 0x75A99B7EA928EC77ull,
    kGetBoneIndex = 0x3893EDB145357016ull, kGetBonePlace = 0xCB97E35A7D305AF1ull, kGetPlaceInEntity = 0xD3651963B68394E5ull;

// The attachment record: its size, and where it keeps the parent, the bone and the state.
constexpr size_t kRecordSize = 0x150, kParentAt = 0x10, kBoneAt = 0x148, kStateAt = 0x14C;

struct Bone
{
    const wchar_t* label;
    const char* name;
};
constexpr Bone kBodyBones[] = {{L"body root", "SKEL_ROOT"}, {L"body hips", "SKEL_Pelvis"}, {L"body head", "SKEL_Head"}, {L"body left hand", "SKEL_L_Hand"}};
constexpr Bone kVehicleBones[] = {{L"seat bone", "seat_dside_f"}, {L"steering wheel", "steeringwheel"}, {L"handlebars", "handlebars"},
    {L"yoke", "yoke_dside"}, {L"stick", "hbgrip_dside_r"}, {L"chassis", "chassis"}, {L"front left wheel", "wheel_lf"}};

// The vehicle last measured, for `seat` on foot after getting out. On the script thread.
Guid g_seatVehicle;

using ResolveEntity = uint8_t* (*)(const Guid*);
using FindRecord = uint8_t* (*)(uint32_t);

// The two functions GET_ENTITY_ATTACHED_TO uses: a Guid's entity, and an entity's attachment record by its index (+0x9C).
// Followed call by call from its handler: every kind of record has a lookup of the same shape, so a pattern finds others.
struct AttachmentCode
{
    ResolveEntity resolve = nullptr;
    FindRecord find = nullptr;
};

const uint8_t* Follow(const uint8_t* code, size_t at, uint8_t opcode)
{
    return code && code[at] == opcode ? RipTarget(code + at + 1, 4) : nullptr;
}

AttachmentCode FindAttachmentCode()
{
    constexpr uint8_t kCall = 0xE8, kJump = 0xE9;
    const uint8_t* body = Follow(static_cast<const uint8_t*>(NativeHandler(kGetAttachedTo)), 0x37, kCall);
    const uint8_t* resolve = Follow(body, 0x2B, kCall);
    const uint8_t* find = Follow(Follow(Follow(body, 0x3B, kCall), 0, kJump), 4, kCall);
    return {reinterpret_cast<ResolveEntity>(const_cast<uint8_t*>(resolve)), reinterpret_cast<FindRecord>(const_cast<uint8_t*>(find))};
}

// Copies the record of what `entity` is attached to; false when there is none or this build keeps it elsewhere.
bool ReadAttachment(ResolveEntity resolve, FindRecord find, const Guid& entity, const Guid& vehicle, uint8_t* record, bool& toVehicle)
{
    __try
    {
        uint8_t* object = resolve(&entity);
        uint8_t* found = object ? find(*reinterpret_cast<uint32_t*>(object + 0x9C)) : nullptr;
        if (!found)
            return false;
        std::memcpy(record, found, kRecordSize);
        toVehicle = *reinterpret_cast<uint8_t**>(record + kParentAt) == resolve(&vehicle);
        return true;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return false;
    }
}

void PrintAttachment(const Guid& player, const Guid& vehicle)
{
    auto [resolve, find] = FindAttachmentCode();
    alignas(16) uint8_t record[kRecordSize] = {};
    bool toVehicle = false;
    if (!resolve || !find)
    {
        ConsolePrint(Tone::Error, L"attachment: not where this build of the game is known to keep it.");
        return;
    }
    if (!ReadAttachment(resolve, find, player, vehicle, record, toVehicle))
    {
        ConsolePrint(Tone::Good, L"attachment: none");
        ModsLogLine(L"seat: attachment: none");
        return;
    }
    int16_t bone;
    std::memcpy(&bone, record + kBoneAt, sizeof(bone));
    bool held = *reinterpret_cast<void**>(record + kParentAt) != nullptr;
    const wchar_t* parent = !held ? L"nothing" : toVehicle ? L"this vehicle" : L"something else";
    ConsolePrint(Tone::Good, L"attachment: to %s, bone %d, state %d (its numbers are in the mods log)", parent, bone, record[kStateAt]);
    ModsLogLine(L"seat: attachment: to %s, bone %d, state %d", parent, bone, record[kStateAt]);
    for (size_t at = 0; at < kRecordSize; at += 16)
    {
        float number[4];
        uint32_t raw[4];
        std::memcpy(number, record + at, sizeof(number));
        std::memcpy(raw, record + at, sizeof(raw));
        ModsLogLine(L"seat: +%03X  %08X %08X %08X %08X  %.4g %.4g %.4g %.4g", static_cast<unsigned>(at), raw[0], raw[1], raw[2], raw[3],
            number[0], number[1], number[2], number[3]);
    }
}

void PrintPlace(const Guid& vehicle, const wchar_t* label, int bone, const Vec3& world)
{
    Vec3 at = Native<Vec3>(kGetPlaceInEntity, vehicle, world);
    ConsolePrint(Tone::Good, L"%s (%d): %.3f %.3f %.3f", label, bone, at.x, at.y, at.z);
    ModsLogLine(L"seat: %s (%d): %.3f %.3f %.3f", label, bone, at.x, at.y, at.z);
}

void PrintBones(const Guid& vehicle, const Guid& entity, const Bone* bones, size_t count)
{
    for (size_t i = 0; i < count; i++)
    {
        int index = Native<int>(kGetBoneIndex, entity, Joaat(bones[i].name));
        if (index >= 0)
            PrintPlace(vehicle, bones[i].label, index, Native<Vec3>(kGetBonePlace, entity, index));
    }
}

bool Measure()
{
    Guid player = Native<Guid>(kGetPlayerPed, false);
    Guid vehicle = Native<Guid>(kGetVehiclePedIsUsing, player, 0);
    bool inside = vehicle.Valid() && Native<bool>(kDoesEntityExist, vehicle);
    if (inside)
        g_seatVehicle = vehicle;
    else if (!g_seatVehicle.Valid() || !Native<bool>(kDoesEntityExist, g_seatVehicle))
    {
        ConsolePrint(Tone::Error, L"Get in a vehicle first; on foot, seat measures from the one it measured last.");
        return true;
    }
    vehicle = g_seatVehicle;
    const Name* known = FindModel(Native<uint64_t>(kGetEntityModel, vehicle));
    const wchar_t* name = known ? known->name.c_str() : L"?";
    ConsolePrint(Tone::Good, L"%s %s, in its own metres (right, ahead, up):", inside ? L"In" : L"On foot, from", name);
    ModsLogLine(L"seat: %s %s", inside ? L"in" : L"on foot, from", name);
    PrintPlace(vehicle, L"body's own place", -1, Native<Vec3>(kGetEntityCoords, player, false));
    PrintBones(vehicle, player, kBodyBones, std::size(kBodyBones));
    PrintBones(vehicle, vehicle, kVehicleBones, std::size(kVehicleBones));
    PrintAttachment(player, vehicle);
    return true;
}
}

void SeatCommand(const Args&)
{
    std::wstring why;
    if (!GameReady(why))
    {
        ConsolePrint(Tone::Error, L"That needs the game, which isn't ready: %s.", why.c_str());
        return;
    }
    PostJob(&Measure);
}
