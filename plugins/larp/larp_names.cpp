#include "larp_names.h"

#include <windows.h>

#include <map>
#include <mutex>
#include <unordered_map>

#include "larp_console.h"
#include "larp_console_text.h"
#include "larp_natives.h"

namespace
{
std::once_flag g_loaded;
std::vector<Name> g_names;
std::unordered_map<uint64_t, const Name*> g_models;

// The flat objects of a JSON array ({"a": "b", ...} with string values), as OpenSix writes its addon lists; other
// values are skipped.
std::vector<std::map<std::wstring, std::wstring>> JsonObjects(const std::wstring& text, const std::wstring& array)
{
    std::vector<std::map<std::wstring, std::wstring>> objects;
    size_t at = text.find(L"\"" + array + L"\"");
    if (at == std::wstring::npos || (at = text.find(L'[', at)) == std::wstring::npos)
        return objects;
    auto readString = [&](size_t& p)
    {
        std::wstring value;
        for (p++; p < text.size() && text[p] != L'"'; p++)
        {
            if (text[p] == L'\\' && p + 1 < text.size())
                p++;
            value += text[p];
        }
        p++;
        return value;
    };
    for (size_t p = at + 1; p < text.size() && text[p] != L']'; p++)
    {
        if (text[p] != L'{')
            continue;
        std::map<std::wstring, std::wstring> object;
        while (++p < text.size() && text[p] != L'}')
        {
            if (text[p] != L'"')
                continue;
            std::wstring key = readString(p);
            while (p < text.size() && (text[p] == L' ' || text[p] == L':' || text[p] == L'\t'))
                p++;
            if (p < text.size() && text[p] == L'"')
                object[key] = readString(p);
            p--;
        }
        objects.push_back(object);
    }
    return objects;
}

void LoadNamesFile()
{
    for (const std::wstring& line : SplitLines(ReadText(ConsoleFolder() + L"\\names.txt")))
    {
        std::vector<std::wstring> words = SplitWords(line);
        if (words.size() < 2 || words[0][0] == L'#')
            continue;
        std::wstring kind = Lower(words[0]);
        if (kind == L"vehicle")
            g_names.push_back({NameKind::Vehicle, words[1]});
        else if (kind == L"ped")
            g_names.push_back({NameKind::Ped, words[1]});
        else if (kind == L"object")
            g_names.push_back({NameKind::Object, words[1]});
        else if (kind == L"particle" && words.size() >= 3)
            g_names.push_back({NameKind::Particle, words[1], words[2]});
        else if (kind == L"weapon" && words.size() >= 3)
        {
            std::wstring name;
            for (size_t i = 2; i < words.size(); i++)
                name += (i > 2 ? L"_" : L"") + words[i];
            g_names.push_back({NameKind::Weapon, name, {}, {}, static_cast<uint32_t>(wcstoul(words[1].c_str(), nullptr, 16))});
        }
    }
}

void LoadAddons()
{
    std::wstring state = ConsoleGameFolder() + L"\\mods\\opensix\\state\\";
    for (auto& pack : JsonObjects(ReadText(state + L"peds.json"), L"packs"))
        g_names.push_back({NameKind::Ped, pack[L"name"], {}, L"addon ped (donor " + pack[L"donor"] + L")"});
    for (auto& vehicle : JsonObjects(ReadText(state + L"vehicles.json"), L"vehicles"))
        g_names.push_back({NameKind::Vehicle, vehicle[L"name"], {}, L"addon vehicle (donor " + vehicle[L"donor"] + L")"});
    std::wstring assets = ReadText(state + L"assets.json");
    for (auto& prop : JsonObjects(assets, L"props"))
        g_names.push_back({NameKind::Object, prop[L"name"], {}, L"addon prop"});
    for (auto& sound : JsonObjects(assets, L"sounds"))
        g_names.push_back({NameKind::Sound, sound[L"event"], sound[L"soundSet"], L"addon sound"});
    for (auto& particle : JsonObjects(assets, L"particles"))
        g_names.push_back({NameKind::Particle, particle[L"dictionary"], particle[L"effect"], L"addon particle"});
    for (auto& animation : JsonObjects(ReadText(state + L"animations.json"), L"animations"))
        g_names.push_back({NameKind::Animation, animation[L"dictionary"], animation[L"clip"], L"addon animation"});
    for (auto& clothes : JsonObjects(ReadText(state + L"clothing.json"), L"clothes"))
        g_names.push_back({NameKind::Clothes, clothes[L"kit"], clothes[L"label"], L"addon clothes"});
    std::erase_if(g_names, [](const Name& name) { return name.name.empty(); });
}

// An addon's name comes before the game's own of the same model.
void IndexModels()
{
    for (const Name& name : g_names)
        if (name.kind == NameKind::Vehicle || name.kind == NameKind::Ped || name.kind == NameKind::Object)
            if (const Name*& known = g_models[ModelHash(ToUtf8(name.name))]; !known || known->source.empty())
                known = &name;
}

std::wstring WeaponKey(const std::wstring& name)
{
    std::wstring key;
    for (wchar_t c : Lower(name))
        if (c != L' ' && c != L'_' && c != L'-' && c != L'.')
            key += c;
    return key;
}
} // namespace

std::wstring ReadText(const std::wstring& path)
{
    std::string bytes;
    HANDLE file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr);
    if (file == INVALID_HANDLE_VALUE)
        return {};
    LARGE_INTEGER size = {};
    if (GetFileSizeEx(file, &size) && size.QuadPart < (64 << 20))
    {
        bytes.resize(static_cast<size_t>(size.QuadPart));
        DWORD read = 0;
        ReadFile(file, bytes.data(), static_cast<DWORD>(bytes.size()), &read, nullptr);
        bytes.resize(read);
    }
    CloseHandle(file);
    std::wstring text = FromUtf8(bytes);
    if (!text.empty() && text[0] == 0xFEFF)
        text.erase(0, 1);
    return text;
}

const std::vector<Name>& KnownNames()
{
    std::call_once(g_loaded, []
    {
        LoadNamesFile();
        LoadAddons();
        IndexModels();
    });
    return g_names;
}

std::vector<std::wstring> NamesOf(NameKind kind)
{
    std::vector<std::wstring> names;
    for (const Name& name : KnownNames())
        if (name.kind == kind)
            names.push_back(name.name);
    return names;
}

const Name* FindModel(uint64_t modelHash)
{
    KnownNames();
    auto found = g_models.find(modelHash);
    return found == g_models.end() ? nullptr : found->second;
}

const Name* FindWeapon(const std::wstring& typed)
{
    std::wstring key = WeaponKey(typed);
    for (const Name& name : KnownNames())
        if (name.kind == NameKind::Weapon && WeaponKey(name.name) == key)
            return &name;
    return nullptr;
}

bool IsAddonName(const std::wstring& name)
{
    for (const Name& known : KnownNames())
        if (!known.source.empty() && SameText(known.name, name))
            return true;
    return false;
}

std::vector<std::wstring> ExtrasOf(NameKind kind, const std::wstring& name)
{
    std::vector<std::wstring> extras;
    for (const Name& known : KnownNames())
        if (known.kind == kind && SameText(known.name, name))
            extras.push_back(known.extra);
    return extras;
}
