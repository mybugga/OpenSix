#include "larp_commands.h"

#include <windows.h>

#include <shellapi.h>

#include "larp_console.h"
#include "larp_console_text.h"
#include "larp_game_commands.h"
#include "larp_names.h"
#include "larp_natives.h"
#include "larp_overlay.h"
#include "larp_shv.h"
#include "larp_status.h"

namespace
{
// What Tab offers for a command's arguments.
enum class Source
{
    None,
    Commands,
    Models,
    Vehicles,
    Peds,
    Objects,
    Weapons,
    Clothes,
    Keys,
    Weather,
    Animations,
    Scenes,
    Walks,
    Sounds,
    Particles,
    OnOff,
    Lights,
    Files,
    Teleport,
    Extra,
    ScriptHook,
};

struct Command
{
    const wchar_t* group;
    const wchar_t* name;
    const wchar_t* usage;
    const wchar_t* help;
    Source source;
    size_t minimum;
    void (*run)(const Args& args);
};

void Help(const Args& args);
void Clear(const Args&) { ConsoleClear(); }
void Echo(const Args& args);
void Bind(const Args& args);
void Unbind(const Args& args);
void Binds(const Args&);
void Alias(const Args& args);
void Exec(const Args& args);
void History(const Args&);
void Mods(const Args&);
void Status(const Args&);
void Log(const Args& args);
void OpenLog(const Args&);
void ScriptHook(const Args& args);
void Hash(const Args& args);

constexpr Command kCommands[] = {
    {L"Console", L"help", L"help [command|group|all]", L"lists the commands, or says how to use one", Source::Commands, 0, &Help},
    {L"Console", L"clear", L"clear", L"empties the console", Source::None, 0, &Clear},
    {L"Console", L"echo", L"echo <text>", L"prints the text", Source::None, 0, &Echo},
    {L"Console", L"bind", L"bind <key> \"<commands>\"", L"runs the commands whenever the key is pressed (console closed); kept in binds.cfg", Source::Keys, 1, &Bind},
    {L"Console", L"unbind", L"unbind <key>", L"takes a bind off a key", Source::Keys, 1, &Unbind},
    {L"Console", L"binds", L"binds", L"lists the binds", Source::None, 0, &Binds},
    {L"Console", L"alias", L"alias [name] [\"<commands>\"]", L"names a line of commands (\"\" removes it); alone, lists them", Source::None, 0, &Alias},
    {L"Console", L"exec", L"exec <file>", L"runs the commands in a file of the console folder, one per line", Source::Files, 1, &Exec},
    {L"Console", L"history", L"history", L"lists the last commands typed (Up and Down bring them back)", Source::None, 0, &History},
    {L"Loader", L"mods", L"mods", L"what the mods folder adds: redirect owners, addons, ASI plugins", Source::None, 0, &Mods},
    {L"Loader", L"status", L"status", L"what the loader reported, and whether game commands can run", Source::None, 0, &Status},
    {L"Loader", L"log", L"log [filter]", L"the loader's log lines (those containing the filter)", Source::None, 0, &Log},
    {L"Loader", L"openlog", L"openlog", L"opens opensix-mods.log", Source::None, 0, &OpenLog},
    {L"Loader", L"shv", L"shv [reload|unload]", L"the ScriptHookVI scripts; reload loads rebuilt and new plugins of the asi folder, unload stops them",
        Source::ScriptHook, 0, &ScriptHook},
    {L"Models", L"hash", L"hash <name>", L"the game's hashes of a name (32-bit, and the 64-bit model hash)", Source::Models, 1, &Hash},
    {L"Models", L"model", L"model <name|0xhash>", L"whether a model is in the game, what kind it is, and where it comes from", Source::Models, 1, &ModelCommand},
    {L"Spawn", L"spawn", L"spawn <model>", L"spawns a vehicle (and puts you in it), a ped or an object, whichever the model is", Source::Models, 1, &SpawnAnyCommand},
    {L"Spawn", L"veh", L"veh <model> [empty]", L"spawns a vehicle and puts you in it (empty: it doesn't)", Source::Vehicles, 1, &VehicleCommand},
    {L"Spawn", L"car", L"car <model> [empty]", L"the same as veh", Source::Vehicles, 1, &VehicleCommand},
    {L"Spawn", L"ped", L"ped <model>", L"spawns a ped in front of you", Source::Peds, 1, &PedCommand},
    {L"Spawn", L"obj", L"obj <model> [loose]", L"spawns an object in front of you, held in place (loose: it can fall and be pushed)", Source::Objects, 1, &ObjectCommand},
    {L"Spawn", L"dv", L"dv", L"deletes the vehicle you are in, or else the last thing you spawned", Source::None, 0, &DeleteCommand},
    {L"Spawn", L"clearspawned", L"clearspawned", L"deletes everything spawned from the console", Source::None, 0, &ClearSpawnedCommand},
    {L"Player", L"weapon", L"weapon <name|0xhash>", L"gives you a weapon", Source::Weapons, 1, &WeaponCommand},
    {L"Player", L"setmodel", L"setmodel [ped]", L"plays as a ped model; alone, back to your own", Source::Peds, 0, &SetModelCommand},
    {L"Player", L"wear", L"wear <clothes|0xkit> | wear off | wear list", L"puts clothes on you (off: back to what you wore before; list: which clothes you wear)", Source::Clothes, 1, &WearCommand},
    {L"Testing", L"anim", L"anim <dictionary> <clip> [words]", L"plays an animation on you, the way it was made to be played; or the way these words say: loop, keep (the last pose), "
        L"walk, arms, rightarm, leftarm, head (only these play, you walk on), untilmove, speed <times>, blend <seconds>, mask <body mask>, flags <play> <task> <limbs> <physics>. "
        L"on last, on aimed: what you spawned last or aim at plays it, a ped, an object or a vehicle.",
        Source::Animations, 2, &AnimCommand},
    {L"Testing", L"animscene", L"animscene <name> [with <ped>] | animscene stop", L"plays an animation of OpenSix's builder with all its peds, vehicles and props; "
        L"what isn't there is brought and goes again (with: another ped as the second one)", Source::Scenes, 1, &SceneCommand},
    {L"Testing", L"animwalk", L"animwalk <walk> [run <run>] [idle <idle>] | animwalk off", L"you walk, run and stand with animations of OpenSix's builder, as fast as you go", Source::Walks, 1, &WalkCommand},
    {L"Testing", L"stopanim", L"stopanim", L"stops what anim, animscene and animwalk started", Source::None, 0, &StopAnimCommand},
    {L"Models", L"near", L"near [text]", L"the objects, vehicles and peds around you, the nearest first: model, distance and place from you", Source::None, 0, &NearCommand},
    {L"Testing", L"sound", L"sound <event> <soundset>", L"plays a frontend sound", Source::Sounds, 2, &SoundCommand},
    {L"Testing", L"particle", L"particle [loop] <dictionary> <effect> [scale] | particle stop | particle list [text]", L"plays a particle effect in front of you (loop: until particle stop; list: the effects known by name)", Source::Particles, 1, &ParticleCommand},
    {L"Testing", L"seat", L"seat", L"where your body, the seat and the steering wheel are in the vehicle (on foot: from the last one)", Source::None, 0, &SeatCommand},
    {L"Models", L"info", L"info", L"what you aim at (or the vehicle you are in): model, hash, where it comes from, position", Source::None, 0, &InfoCommand},
    {L"Player", L"tp", L"tp <x> <y> <z> | tp wp", L"teleports you (wp: to the waypoint)", Source::Teleport, 1, &TeleportCommand},
    {L"Player", L"pos", L"pos", L"prints where you are and copies \"x y z\"", Source::None, 0, &PositionCommand},
    {L"World", L"time", L"time <hour> [minute]", L"sets the time of day", Source::None, 1, &TimeCommand},
    {L"World", L"freezetime", L"freezetime [on|off]", L"stops the clock", Source::OnOff, 0, &FreezeTimeCommand},
    {L"World", L"weather", L"weather <name|0xhash>", L"sets the weather", Source::Weather, 1, &WeatherCommand},
    {L"World", L"freezeweather", L"freezeweather [on|off]", L"keeps the weather as it is", Source::OnOff, 0, &FreezeWeatherCommand},
    {L"Player", L"god", L"god [on|off]", L"you can't be hurt", Source::OnOff, 0, &GodCommand},
    {L"Player", L"heal", L"heal", L"full health", Source::None, 0, &HealCommand},
    {L"Player", L"noclip", L"noclip [on|off]", L"fly through anything: W A S D, Space up, Ctrl down, Shift faster", Source::OnOff, 0, &NoclipCommand},
    {L"Vehicle", L"fix", L"fix", L"repairs the vehicle you are in", Source::None, 0, &FixCommand},
    {L"Vehicle", L"lights", L"lights <on|off|game>", L"the headlights of the vehicle you are in", Source::Lights, 1, &LightsCommand},
    {L"Vehicle", L"extra", L"extra <number> <on|off>", L"turns a vehicle extra on or off", Source::Extra, 2, &ExtraCommand},
    {L"Vehicle", L"door", L"door <number|bonnet|boot|all|shut>", L"opens a door (from 0), the bonnet, the boot or all of them, or shuts them all; on foot, of the last vehicle you were in", Source::None, 1, &DoorCommand},
};

const Command* Find(const std::wstring& name)
{
    for (const Command& command : kCommands)
        if (SameText(name, command.name))
            return &command;
    return nullptr;
}

std::wstring JoinFrom(const Args& args, size_t first)
{
    std::wstring text;
    for (size_t i = first; i < args.size(); i++)
        text += (i > first ? L" " : L"") + args[i];
    return text;
}

constexpr const wchar_t* kGroups[] = {L"Spawn", L"Player", L"Vehicle", L"World", L"Models", L"Testing", L"Loader", L"Console"};

void PrintUsage(const Command& command)
{
    ConsolePrint(Tone::Usage, L"%s\t%s", command.usage, command.help);
}

// help: each group's commands on a line; help <group>: that group in full; help all: everything; help <command>: one.
void Help(const Args& args)
{
    std::wstring topic = args.empty() ? L"" : args[0];
    if (const Command* command = topic.empty() ? nullptr : Find(topic))
    {
        PrintUsage(*command);
        return;
    }
    bool all = SameText(topic, L"all");
    bool known = topic.empty() || all;
    for (const wchar_t* group : kGroups)
    {
        if (!topic.empty() && !all && !SameText(topic, group))
            continue;
        known = true;
        if (topic.empty())
        {
            std::wstring names;
            for (const Command& command : kCommands)
                if (SameText(command.group, group))
                    names += std::wstring(names.empty() ? L"" : L"  ") + command.name;
            ConsolePrint(Tone::Group, L"%s\t%s", group, names.c_str());
            continue;
        }
        ConsolePrint(Tone::Group, L"%s\t", group);
        for (const Command& command : kCommands)
            if (SameText(command.group, group))
                PrintUsage(command);
    }
    if (!known)
        ConsolePrint(Tone::Error, L"There is no command or group \"%s\".", topic.c_str());
    else if (topic.empty())
        ConsolePrint(Tone::Dim, L"help <command> says how to use one, help <group> lists a group, help all lists everything. "
            L"PageUp and PageDown scroll; hints show as you type.");
}

void Echo(const Args& args)
{
    ConsolePrint(Tone::Text, L"%s", JoinFrom(args, 0).c_str());
}

void Bind(const Args& args)
{
    UINT vk = KeyFromName(args[0]);
    if (!vk)
    {
        ConsolePrint(Tone::Error, L"\"%s\" isn't a key name (F1-F24, A-Z, 0-9, NUMPAD0-9, INSERT, HOME, ...).", args[0].c_str());
        return;
    }
    if (args.size() == 1)
    {
        for (const auto& [bound, line] : ConsoleBinds())
            if (bound == vk)
            {
                ConsolePrint(Tone::Text, L"%s runs: %s", KeyName(vk).c_str(), line.c_str());
                return;
            }
        ConsolePrint(Tone::Text, L"%s has no bind.", KeyName(vk).c_str());
        return;
    }
    SetBind(vk, JoinFrom(args, 1));
    ConsolePrint(Tone::Good, L"%s now runs: %s", KeyName(vk).c_str(), JoinFrom(args, 1).c_str());
}

void Unbind(const Args& args)
{
    UINT vk = KeyFromName(args[0]);
    if (!vk)
    {
        ConsolePrint(Tone::Error, L"\"%s\" isn't a key name.", args[0].c_str());
        return;
    }
    SetBind(vk, {});
    ConsolePrint(Tone::Good, L"%s has no bind now.", KeyName(vk).c_str());
}

void Binds(const Args&)
{
    auto binds = ConsoleBinds();
    if (binds.empty())
        ConsolePrint(Tone::Text, L"No binds. bind <key> \"<commands>\" adds one.");
    for (const auto& [vk, line] : binds)
        ConsolePrint(Tone::Text, L"%-10s %s", KeyName(vk).c_str(), line.c_str());
}

void Alias(const Args& args)
{
    if (args.empty())
    {
        auto aliases = ConsoleAliases();
        if (aliases.empty())
            ConsolePrint(Tone::Text, L"No aliases. alias <name> \"<commands>\" adds one.");
        for (const auto& [name, line] : aliases)
            ConsolePrint(Tone::Text, L"%-16s %s", name.c_str(), line.c_str());
        return;
    }
    if (Find(args[0]))
    {
        ConsolePrint(Tone::Error, L"%s is a command already; pick another name.", args[0].c_str());
        return;
    }
    if (args.size() == 1)
    {
        for (const auto& [name, line] : ConsoleAliases())
            if (SameText(name, args[0]))
            {
                ConsolePrint(Tone::Text, L"%s runs: %s", name.c_str(), line.c_str());
                return;
            }
        ConsolePrint(Tone::Text, L"There is no alias %s.", args[0].c_str());
        return;
    }
    std::wstring line = JoinFrom(args, 1);
    SetAlias(args[0], line);
    if (line.empty())
        ConsolePrint(Tone::Good, L"Alias %s removed.", args[0].c_str());
    else
        ConsolePrint(Tone::Good, L"%s now runs: %s", args[0].c_str(), line.c_str());
}

void Exec(const Args& args)
{
    if (!ConsoleExec(args[0]))
        ConsolePrint(Tone::Error, L"%s\\%s can't be read.", ConsoleFolder().c_str(), args[0].c_str());
}

void History(const Args&)
{
    auto history = ConsoleHistory();
    size_t first = history.size() > 30 ? history.size() - 30 : 0;
    for (size_t i = first; i < history.size(); i++)
        ConsolePrint(Tone::Text, L"%s", history[i].c_str());
}

std::vector<std::wstring> FilesIn(const std::wstring& folder, const wchar_t* pattern)
{
    std::vector<std::wstring> files;
    WIN32_FIND_DATAW found;
    HANDLE search = FindFirstFileW((folder + L"\\" + pattern).c_str(), &found);
    if (search == INVALID_HANDLE_VALUE)
        return files;
    do
        if (!(found.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY))
            files.push_back(found.cFileName);
    while (FindNextFileW(search, &found));
    FindClose(search);
    return files;
}

// The animations of OpenSix's builder that are installed, by the names they were given there, after `names`.
std::vector<std::wstring> SceneNames(std::vector<std::wstring> names = {})
{
    constexpr std::wstring_view kPrefix = L"builder_", kEnding = L".txt";
    for (const std::wstring& file : FilesIn(ConsoleGameFolder() + L"\\mods\\opensix\\scenes", L"*.txt"))
    {
        std::wstring_view name = std::wstring_view(file).substr(0, file.size() - kEnding.size());
        names.emplace_back(name.substr(name.starts_with(kPrefix) ? kPrefix.size() : 0));
    }
    return names;
}

void Mods(const Args&)
{
    std::wstring mods = ConsoleGameFolder() + L"\\mods";
    auto owners = FilesIn(mods + L"\\opensix\\redirects", L"*.txt");
    ConsolePrint(Tone::Text, L"Redirect owners (%s\\opensix\\redirects): %s", mods.c_str(), owners.empty() ? L"none" : L"");
    for (const std::wstring& owner : owners)
        ConsolePrint(Tone::Text, L"  %s", owner.c_str());
    const std::pair<NameKind, const wchar_t*> kinds[] = {{NameKind::Ped, L"peds"}, {NameKind::Vehicle, L"vehicles"},
        {NameKind::Object, L"props"}, {NameKind::Animation, L"animations"}, {NameKind::Sound, L"sounds"}, {NameKind::Particle, L"particles"}};
    for (const auto& [kind, label] : kinds)
    {
        size_t count = 0;
        for (const Name& name : KnownNames())
            count += name.kind == kind && !name.source.empty();
        ConsolePrint(Tone::Text, L"Addon %s: %zu", label, count);
    }
    auto plugins = FilesIn(ConsoleGameFolder() + L"\\asi", L"*.asi");
    ConsolePrint(Tone::Text, L"ASI plugins: %s", plugins.empty() ? L"none" : L"");
    for (const std::wstring& plugin : plugins)
        ConsolePrint(Tone::Text, L"  %s", plugin.c_str());
}

void Status(const Args&)
{
    for (const std::wstring& line : StatusLines())
        ConsolePrint(line.rfind(L"problem:", 0) == 0 ? Tone::Error : Tone::Text, L"%s", line.c_str());
    std::wstring why;
    if (GameReady(why))
        ConsolePrint(Tone::Good, L"Game commands: ready");
    else
        ConsolePrint(Tone::Error, L"Game commands: not now, %s", why.c_str());
    if (std::wstring problem = OverlayProblem(); !problem.empty())
        ConsolePrint(Tone::Error, L"Overlay: %s", problem.c_str());
}

void ScriptHook(const Args& args)
{
    std::wstring action = args.empty() ? L"" : Lower(args[0]);
    if (action == L"reload")
        ShvReload();
    else if (action == L"unload")
        ShvUnload();
    else if (!action.empty())
        ConsolePrint(Tone::Error, L"shv: %s is not reload or unload", args[0].c_str());
    else
        for (const std::wstring& line : ShvStatus())
            ConsolePrint(Tone::Text, L"%s", line.c_str());
}

void Log(const Args& args)
{
    std::wstring filter = Lower(JoinFrom(args, 0));
    std::vector<std::wstring> shown;
    for (const std::wstring& line : ConsoleLogLines())
        if (filter.empty() || Lower(line).find(filter) != std::wstring::npos)
            shown.push_back(line);
    size_t first = shown.size() > 200 ? shown.size() - 200 : 0;
    for (size_t i = first; i < shown.size(); i++)
        ConsolePrint(Tone::Log, L"%s", shown[i].c_str());
    ConsolePrint(Tone::Dim, L"%zu line(s); the whole log is %s\\opensix-mods.log (openlog)", shown.size(), ConsoleLogsFolder().c_str());
}

void OpenLog(const Args&)
{
    std::wstring log = ConsoleLogsFolder() + L"\\opensix-mods.log";
    if (reinterpret_cast<INT_PTR>(ShellExecuteW(nullptr, L"open", log.c_str(), nullptr, nullptr, SW_SHOWNORMAL)) <= 32)
        ConsolePrint(Tone::Error, L"%s could not be opened.", log.c_str());
}

void Hash(const Args& args)
{
    std::wstring name = JoinFrom(args, 0);
    std::string utf8 = ToUtf8(name);
    ConsolePrint(Tone::Text, L"%s: joaat 0x%08X, model 0x%016llX", name.c_str(), Joaat(utf8), ModelHash(utf8));
}

std::vector<std::wstring> ModelNames()
{
    std::vector<std::wstring> names;
    for (NameKind kind : {NameKind::Vehicle, NameKind::Ped, NameKind::Object})
        for (std::wstring& name : NamesOf(kind))
            names.push_back(std::move(name));
    return names;
}

std::vector<std::wstring> KeyNames()
{
    std::vector<std::wstring> names;
    for (UINT vk = 1; vk < 256; vk++)
        if (std::wstring name = KeyName(vk); !name.empty())
            names.push_back(name);
    return names;
}
} // namespace

bool RunCommand(const std::vector<std::wstring>& words)
{
    const Command* command = Find(words[0]);
    if (!command)
        return false;
    Args args(words.begin() + 1, words.end());
    if (args.size() < command->minimum)
        ConsolePrint(Tone::Error, L"Use: %s", command->usage);
    else
        command->run(args);
    return true;
}

std::vector<std::wstring> CommandNames()
{
    std::vector<std::wstring> names;
    for (const Command& command : kCommands)
        names.push_back(command.name);
    return names;
}

std::vector<std::wstring> CompletionsFor(const std::vector<std::wstring>& before)
{
    const Command* command = Find(before[0]);
    if (!command)
        return {};
    size_t argument = before.size() - 1;
    switch (command->source)
    {
    case Source::Keys:
        return argument == 0 ? KeyNames() : argument == 1 ? CommandNames() : std::vector<std::wstring>();
    case Source::Animations:
        if (argument == 0)
            return NamesOf(NameKind::Animation);
        return argument == 1 ? ExtrasOf(NameKind::Animation, before[1]) : AnimWords(before.back());
    case Source::Scenes:
        return argument == 0 ? SceneNames({L"stop"}) : argument == 1 ? std::vector<std::wstring>{L"with"} : NamesOf(NameKind::Ped);
    case Source::Walks:
        return argument % 2 ? std::vector<std::wstring>{L"run", L"idle"} : argument == 0 ? SceneNames({L"off"}) : SceneNames();
    case Source::Sounds:
        if (argument == 0)
            return NamesOf(NameKind::Sound);
        return argument == 1 ? ExtrasOf(NameKind::Sound, before[1]) : std::vector<std::wstring>();
    case Source::Particles:
    {
        bool loop = argument > 0 && SameText(before[1], L"loop");
        if (argument == (loop ? 2 : 1))
            return ExtrasOf(NameKind::Particle, before[argument]);
        if (argument != (loop ? 1 : 0))
            return {};
        std::vector<std::wstring> names = NamesOf(NameKind::Particle);
        if (!loop)
            names.insert(names.end(), {L"loop", L"stop", L"list"});
        return names;
    }
    case Source::Extra:
        return argument == 1 ? std::vector<std::wstring>{L"on", L"off"} : std::vector<std::wstring>();
    default:
        break;
    }
    if (argument != 0)
        return {};
    switch (command->source)
    {
    case Source::Commands:
    {
        std::vector<std::wstring> topics = CommandNames();
        for (const wchar_t* group : kGroups)
            topics.push_back(group);
        topics.push_back(L"all");
        return topics;
    }
    case Source::Models:
        return ModelNames();
    case Source::Vehicles:
        return NamesOf(NameKind::Vehicle);
    case Source::Peds:
        return NamesOf(NameKind::Ped);
    case Source::Objects:
        return NamesOf(NameKind::Object);
    case Source::Weapons:
        return NamesOf(NameKind::Weapon);
    case Source::Clothes:
    {
        std::vector<std::wstring> names = NamesOf(NameKind::Clothes);
        names.push_back(L"off");
        names.push_back(L"list");
        return names;
    }
    case Source::Weather:
        return WeatherNames();
    case Source::OnOff:
        return {L"on", L"off"};
    case Source::Lights:
        return {L"on", L"off", L"game"};
    case Source::Files:
        return FilesIn(ConsoleFolder(), L"*.cfg");
    case Source::Teleport:
        return {L"wp"};
    case Source::ScriptHook:
        return {L"reload", L"unload"};
    default:
        return {};
    }
}

Hints HintsFor(const std::vector<std::wstring>& before, const std::wstring& typed)
{
    constexpr size_t kShownCommands = 8, kShownChoices = 10;
    Hints hints;
    auto restOf = [&](const std::wstring& match) { return match.size() > typed.size() && !typed.empty() ? match.substr(typed.size()) : std::wstring(); };
    if (before.empty())
    {
        if (typed.empty())
            return hints;
        for (const Command& command : kCommands)
            if (Lower(command.name).rfind(Lower(typed), 0) == 0)
            {
                if (hints.commands.empty())
                    hints.rest = restOf(command.name);
                if (hints.commands.size() < kShownCommands)
                    hints.commands.emplace_back(command.usage, command.help);
                hints.total++;
            }
        if (hints.commands.empty())
            hints.note = L"No command starts with \"" + typed + L"\". help lists them.";
        return hints;
    }
    const Command* command = Find(before[0]);
    if (!command)
    {
        hints.note = L"There is no command \"" + before[0] + L"\". help lists them.";
        return hints;
    }
    hints.usage = command->usage;
    hints.help = command->help;
    // The usage's word for this argument: the words after the name, counted from 0, when it is a placeholder.
    size_t at = hints.usage.find(L' '), argument = before.size() - 1;
    for (size_t index = 0; at != std::wstring::npos; index++)
    {
        size_t start = hints.usage.find_first_not_of(L' ', at);
        if (start == std::wstring::npos)
            break;
        at = hints.usage.find(L' ', start);
        size_t length = (at == std::wstring::npos ? hints.usage.size() : at) - start;
        if (index == argument && std::wstring(L"<[\"").find(hints.usage[start]) != std::wstring::npos)
        {
            hints.argumentFrom = start;
            hints.argumentLength = length;
        }
    }
    std::vector<std::wstring> choices = Matches(typed, CompletionsFor(before));
    hints.total = choices.size();
    for (size_t i = 0; i < choices.size() && i < kShownChoices; i++)
        hints.choices.emplace_back(choices[i], IsAddonName(choices[i]));
    if (!choices.empty())
        hints.rest = restOf(choices[0]);
    return hints;
}