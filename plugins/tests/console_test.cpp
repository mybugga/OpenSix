// Tests the in-game console's text handling (larp/larp_console_text.cpp) and the names it knows (larp/larp_names.cpp)
// without the game: prints "ok"/"FAIL" lines for run.ps1 and exits non-zero on a failure.
#include <windows.h>

#include <cstdio>
#include <filesystem>
#include <fstream>
#include <string>
#include <vector>

#include "../larp/larp_console.h"
#include "../larp/larp_console_text.h"
#include "../larp/larp_names.h"
#include "../larp/larp_natives.h"

namespace
{
int g_failures;

void Check(const char* name, bool condition)
{
    std::printf("%s %s\n", condition ? "ok  " : "FAIL", name);
    if (!condition)
        g_failures++;
}

using Words = std::vector<std::wstring>;

std::wstring g_folder;

void TestNames()
{
    namespace fs = std::filesystem;
    g_folder = (fs::temp_directory_path() / (L"opensix-names-" + std::to_wstring(GetCurrentProcessId()))).wstring();
    fs::create_directories(g_folder + L"\\mods\\opensix\\state");
    auto write = [](const wchar_t* name, const char* text) { std::ofstream(g_folder + L"\\" + name, std::ios::binary) << text; };
    write(L"names.txt", "# mine\r\nvehicle contender\r\nobject prop_chest\r\nparticle core spark\r\nweapon 1CDD313E Hillinger Heathen\r\n");
    write(L"mods\\opensix\\state\\vehicles.json", R"({"vehicles": [{"name": "sierra25", "donor": "contender"}, {"name": "contender", "donor": "bison"}]})");
    const Name *chest = FindModel(ModelHash("prop_chest")), *contender = FindModel(ModelHash("contender")), *heathen = FindWeapon(L"hillinger heathen");
    Check("console names what a model is", chest && chest->name == L"prop_chest" && chest->source.empty() && !FindModel(ModelHash("prop_box")));
    Check("console names an addon before the game's own", contender && contender->source == L"addon vehicle (donor bison)");
    Check("console names effects and weapons", ExtrasOf(NameKind::Particle, L"CORE") == Words{L"spark"} && heathen && heathen->hash == 0x1CDD313E);
    fs::remove_all(g_folder);
}
} // namespace

std::wstring ConsoleFolder() { return g_folder; }
std::wstring ConsoleGameFolder() { return g_folder; }

int main()
{
    Check("console commands split at ;", SplitCommands(L"veh sierra25; god on ;; pos") == Words{L"veh sierra25", L"god on", L"pos"});
    Check("console ; inside quotes stays", SplitCommands(L"bind F5 \"veh a; god\"; pos") == Words{L"bind F5 \"veh a; god\"", L"pos"});
    Check("console words split at spaces", SplitWords(L"  tp  1.5 -2   3 ") == Words{L"tp", L"1.5", L"-2", L"3"});
    Check("console quotes keep spaces", SplitWords(L"bind F5 \"veh sierra25\"") == Words{L"bind", L"F5", L"veh sierra25"});
    Check("console empty quotes are a word", SplitWords(L"alias x \"\"") == Words{L"alias", L"x", L""});
    Check("console quoting reads back", SplitWords(L"bind F5 " + QuoteWord(L"veh a; god")) == Words{L"bind", L"F5", L"veh a; god"});
    Check("console plain words stay unquoted", QuoteWord(L"pos") == L"pos");

    Check("console key names", KeyFromName(L"F8") == VK_F8 && KeyFromName(L"f24") == VK_F24 && KeyFromName(L"a") == 'A' &&
        KeyFromName(L"7") == '7' && KeyFromName(L"numpad5") == VK_NUMPAD5 && KeyFromName(L"Tilde") == VK_OEM_3 && KeyFromName(L"PAGEUP") == VK_PRIOR);
    Check("console unknown key names", KeyFromName(L"F25") == 0 && KeyFromName(L"F0") == 0 && KeyFromName(L"off") == 0 && KeyFromName(L"") == 0);
    bool roundTrip = true;
    for (UINT vk = 1; vk < 256; vk++)
        if (std::wstring name = KeyName(vk); !name.empty())
            roundTrip &= KeyFromName(name) == vk;
    Check("console key names read back", roundTrip && KeyName(VK_F8) == L"F8" && KeyName(VK_SHIFT).empty());

    Check("console.ini key", ConsoleKeyFromSettings("; OpenSix\r\nkey = F8\r\n") == VK_F8);
    Check("console.ini with a byte order mark", ConsoleKeyFromSettings("\xEF\xBB\xBFkey=TILDE\n") == VK_OEM_3);
    Check("console.ini off", ConsoleKeyFromSettings("key = off\n") == 0 && ConsoleKeyFromSettings("") == 0);
    Check("console.ini comments are skipped", ConsoleKeyFromSettings("# key = F2\nKEY = F3\n") == VK_F3);

    Words names{L"sierra25", L"Sentinel", L"sierra25", L"comet7", L"Sierra"};
    Check("console completion matches any case", Matches(L"si", names) == Words{L"Sierra", L"sierra25"});
    Check("console completion of nothing lists all", Matches(L"", names).size() == 4);
    Check("console completion common start", CommonStart(Matches(L"s", names)) == L"S" && CommonStart({L"sierra25", L"sierra7"}) == L"sierra");

    Check("console lines whatever ends them", SplitLines(L"one\r\n\ntwo\r\n") == Words{L"one", L"", L"two"} && SplitLines(L"one") == Words{L"one"} && SplitLines(L"").empty());

    float number = 0;
    Check("console numbers are whole words", ParseFloat(L"-1.5", number) && number == -1.5f && !ParseFloat(L"2x", number) && !ParseFloat(L"", number));

    Check("console utf-8", FromUtf8("caf\xC3\xA9") == L"caf\x00E9" && ToUtf8(L"caf\x00E9") == "caf\xC3\xA9");

    TestNames();

    if (g_failures)
        std::printf("%d failed\n", g_failures);
    return g_failures ? 1 : 0;
}
