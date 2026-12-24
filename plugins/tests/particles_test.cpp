// Tests the console's `particle` command (larp/larp_particles.cpp) on a made-up game: one with an effect that loops and one
// that ends by itself, a dictionary that takes a few frames to load, and natives that count as crashed outside a job.
#include "../larp/larp_game_commands.h"

#include <cmath>
#include <cstdarg>
#include <cstdio>
#include <functional>
#include <set>
#include <vector>

#include "../larp/larp_console.h"
#include "../larp/larp_names.h"
#include "../larp/larp_script.h"

namespace
{
int g_failures;

void Check(const char* name, bool condition)
{
    std::printf("%s %s\n", condition ? "ok  " : "FAIL", name);
    if (!condition)
        g_failures++;
}

struct Job
{
    std::function<bool()> step;
    std::function<void()> expired;
    int frames;
};

constexpr uint32_t kDictionary = Joaat("core_fx"), kBurst = Joaat("fx_burst"), kSmoke = Joaat("fx_smoke");

bool g_ready = true, g_inScript, g_scriptsRun = true, g_loading, g_ground = true;
int g_framesToLoad, g_nextLoop;
uint32_t g_using, g_played;
std::set<int> g_running;
Vec3 g_at;
float g_scale;
std::vector<Job> g_jobs;
std::vector<std::wstring> g_lines;
Tone g_tone;

bool Said(const wchar_t* text, Tone tone)
{
    return g_lines.size() == 1 && g_lines[0].find(text) != std::wstring::npos && g_tone == tone;
}

void Frames(int count)
{
    for (; count > 0; count--)
    {
        g_inScript = true;
        if (g_scriptsRun)
            ParticleFrame();
        std::vector<Job> jobs = std::move(g_jobs);
        g_jobs.clear();
        for (Job& job : jobs)
        {
            if (g_scriptsRun && job.step())
                continue;
            if (--job.frames > 0)
                g_jobs.push_back(std::move(job));
            else if (job.expired)
                job.expired();
        }
        g_inScript = false;
    }
}

void Type(const Args& args)
{
    g_lines.clear();
    g_played = 0;
    ParticleCommand(args);
}

void Run(const Args& args)
{
    Type(args);
    Frames(700);
}

bool Near(float a, float b) { return std::abs(a - b) < 0.001f; }
} // namespace

bool GameReady(std::wstring& why)
{
    why = L"no game";
    return g_ready;
}

const std::vector<Name>& KnownNames()
{
    static const std::vector<Name> names{{NameKind::Particle, L"core_fx", L"fx_burst"}, {NameKind::Particle, L"core_fx", L"fx_smoke"},
        {NameKind::Particle, L"my_fx", L"my_dust", L"addon particle"}, {NameKind::Vehicle, L"dustcar"}};
    return names;
}

void PostJob(std::function<bool()> step, unsigned timeoutMs, std::function<void()> expired)
{
    g_jobs.push_back({std::move(step), std::move(expired), static_cast<int>(timeoutMs / 16)});
}

void ConsolePrint(Tone tone, const wchar_t* format, ...)
{
    wchar_t line[512];
    va_list args;
    va_start(args, format);
    _vsnwprintf_s(line, _TRUNCATE, format, args);
    va_end(args);
    g_lines.push_back(line);
    g_tone = tone;
}

bool NativeCall::Invoke(uint64_t hash)
{
    if (!g_inScript)
        Check("particle: natives only from a game script", false);
    std::memset(m_result, 0, sizeof(m_result));
    auto vector = [&](int slot) { Vec3 v; std::memcpy(&v, &m_args[slot], sizeof(v)); return v; };
    auto give = [&](const Vec3& v) { std::memcpy(m_result, &v, sizeof(v)); };
    switch (hash)
    {
    case 0x2DFE46C8D8A0DAA1ull: m_result[0] = 7; break;
    case 0x6C660BB25792A0F9ull: give({10, 20, 5}); break;
    case 0xA44F6468DBED263Full: give({0, 1, 0}); break;
    case 0xE1CEBD1DD4CBAE05ull:
        *reinterpret_cast<float*>(m_args[3]) = 3.5f;
        m_result[0] = g_ground;
        break;
    case 0x6F9A64F38E2B40A7ull: m_result[0] = g_loading; break;
    case 0x43F2B1700D4DCAC4ull:
        if (static_cast<uint32_t>(m_args[0]) == kDictionary && g_framesToLoad > 0)
            g_framesToLoad--;
        break;
    case 0x6EC70A299A448D0Dull: m_result[0] = static_cast<uint32_t>(m_args[0]) == kDictionary && g_framesToLoad == 0; break;
    case 0x3DCB22ED5EF24F80ull: g_using = static_cast<uint32_t>(m_args[0]); break;
    case 0xAEF262DAD70A4BA1ull:
    case 0x98DF1D7AC33CD18Cull:
    {
        auto effect = static_cast<uint32_t>(m_args[0]);
        bool loops = hash == 0x98DF1D7AC33CD18Cull;
        if (std::exchange(g_using, 0) != kDictionary || m_count != 11 || m_args[9] != 1)
            Check("particle: started as the game reads it", false);
        g_at = vector(1);
        std::memcpy(&g_scale, &m_args[5], 4);
        g_played = effect;
        if (loops && effect == kSmoke)
        {
            g_running.insert(++g_nextLoop);
            m_result[0] = g_nextLoop;
        }
        break;
    }
    case 0x9E1770D5622A500Aull: m_result[0] = g_running.contains(static_cast<int>(m_args[0])); break;
    case 0xF774ECC4DD68F0C5ull:
        if (!g_running.erase(static_cast<int>(m_args[0])))
            Check("particle: only a running loop is stopped", false);
        break;
    default: Check("particle: only known natives", false); return false;
    }
    return true;
}

int main()
{
    g_framesToLoad = 5;
    Run({L"core_fx", L"fx_burst"});
    Check("particle: one is played once its dictionary has loaded", Said(L"Played core_fx / fx_burst", Tone::Good) && g_played == kBurst);
    Check("particle: on the ground in front of the player, at its own size",
        Near(g_at.x, 10) && Near(g_at.y, 22) && Near(g_at.z, 3.5f) && g_scale == 1.0f);
    g_ground = false;
    Run({L"core_fx", L"fx_burst", L"2.5"});
    Check("particle: at the player's feet where there is no ground, and larger", Near(g_at.z, 4) && g_scale == 2.5f);
    g_ground = true;

    for (const wchar_t* scale : {L"0", L"-1", L"big", L"2x", L"51", L"nan"})
    {
        Run({L"core_fx", L"fx_burst", scale});
        Check("particle: a scale that is none is refused", Said(L"The scale is a number", Tone::Error) && !g_played);
    }
    Run({L"core_fx"});
    Check("particle: a dictionary alone isn't enough", Said(L"Use: particle <dictionary>", Tone::Error) && !g_played);
    Run({L"loop", L"core_fx"});
    Check("particle: nor to loop", Said(L"Use: particle loop <dictionary>", Tone::Error) && !g_played);

    Run({L"nothing_fx", L"fx_burst"});
    Check("particle: a dictionary the game doesn't have", Said(L"nothing_fx didn't load", Tone::Error) && !g_played);

    Run({L"loop", L"core_fx", L"fx_smoke"});
    Run({L"LOOP", L"core_fx", L"fx_smoke", L"3"});
    Check("particle: loops run on", Said(L"until particle stop", Tone::Good) && g_running.size() == 2 && g_scale == 3.0f);
    Run({L"loop", L"core_fx", L"fx_burst"});
    Check("particle: an effect that ends by itself doesn't loop", Said(L"doesn't loop", Tone::Error) && g_running.size() == 2);
    g_running.erase(1);
    Run({L"stop"});
    Check("particle: stop ends what still runs", Said(L"Stopped 2.", Tone::Good) && g_running.empty());
    Run({L"stop"});
    Check("particle: stop with nothing running", Said(L"No effect from here is running.", Tone::Good));

    g_framesToLoad = 50;
    Type({L"loop", L"core_fx", L"fx_smoke"});
    Frames(5);
    ParticleCommand({L"stop"});
    Frames(100);
    Check("particle: a loop still loading at stop doesn't start", g_running.empty() && !g_played);

    Run({L"loop", L"core_fx", L"fx_smoke"});
    g_loading = true;
    Frames(1);
    g_loading = false;
    Check("particle: loading a save ends the loops", g_running.empty());

    g_scriptsRun = false;
    Run({L"core_fx", L"fx_burst"});
    Check("particle: scripts that don't run aren't a missing dictionary", Said(L"can't play effects yet", Tone::Error));
    g_scriptsRun = true;
    g_ready = false;
    Run({L"core_fx", L"fx_burst"});
    Check("particle: not without the game", Said(L"isn't ready: no game", Tone::Error) && !g_played);

    Run({L"list", L"DUST"});
    Check("particle: list finds effects by a part of their name", Said(L"my_fx my_dust  (addon)", Tone::Text));
    Run({L"list"});
    Check("particle: list alone lists all", g_lines.size() == 3);
    Run({L"list", L"zzz"});
    Check("particle: list says when it knows none", Said(L"No effect known here", Tone::Text));

    std::printf("%s\n", g_failures ? "FAILED" : "all particle tests passed");
    return g_failures ? 1 : 0;
}
