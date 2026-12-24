#pragma once

#include <cstdint>
#include <string>
#include <vector>

// The names the console knows, for Tab and for saying what a model is: names.txt in the console folder (written by
// OpenSix: "vehicle contender", "ped cs_kyle", "object prop_x", "weapon 1CDD313E Hillinger Heathen", "particle exp_core exp_air_barrel", one per line) and
// the addon lists OpenSix keeps in mods\opensix\state (peds.json, vehicles.json, assets.json, animations.json, clothing.json). Read
// once, the first time a name is asked for.

enum class NameKind
{
    Vehicle,
    Ped,
    Object,
    Weapon,
    Animation,
    Sound,
    Clothes,
    Particle,
};

struct Name
{
    NameKind kind;
    std::wstring name;    // model, weapon (spaces as '_'), anim or particle dictionary, sound event
    std::wstring extra;   // anim clip, sound set, effect, clothes' label
    std::wstring source;  // "addon vehicle (donor contender)", or empty for the game's own
    uint32_t hash = 0;    // weapons
};

// A UTF-8 file's text; empty when it can't be read.
std::wstring ReadText(const std::wstring& path);
const std::vector<Name>& KnownNames();
std::vector<std::wstring> NamesOf(NameKind kind);
// The name of a model hash, when known.
const Name* FindModel(uint64_t modelHash);
// A weapon by its name (any case, '_' or ' ' between words), or null.
const Name* FindWeapon(const std::wstring& typed);
// Whether a name is one of the installed addons (any kind).
bool IsAddonName(const std::wstring& name);
// The clips of an animation dictionary, the effects of a particle dictionary, or the sound sets of a sound event.
std::vector<std::wstring> ExtrasOf(NameKind kind, const std::wstring& name);
