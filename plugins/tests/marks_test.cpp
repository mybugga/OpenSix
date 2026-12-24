// Tests the mark on the console's vehicles (larp/larp_marks.cpp) on a made-up game: a player who gets in and out and
// changes seats, a vehicle service that remembers what they drive unless it is marked, and a Pay 'n' Spray, indoors, that
// asks for the same mark.
#include "../larp/larp_marks.h"

#include <cstdarg>
#include <cstdio>
#include <map>
#include <string>

namespace
{
int g_failures;

void Check(const char* name, bool condition)
{
    std::printf("%s %s\n", condition ? "ok  " : "FAIL", name);
    if (!condition)
        g_failures++;
}

constexpr uint32_t kMayBeRemembered = 0xEFBEAB71u, kRememberedAs = 0x45EEBD7Du;

struct Vehicle
{
    std::map<uint32_t, bool> decorators;
};

std::map<uint64_t, Vehicle> g_vehicles;
bool g_knowsMark = true;
uint64_t g_using;
bool g_inside, g_indoors;
int g_seat = -1;
uint64_t g_now = 100000;
std::wstring g_log;

const Guid kPlayer{1, 7};

Guid Handle(uint64_t vehicle) { return vehicle ? Guid{vehicle, 9} : Guid{}; }
Vehicle* Find(uint64_t vehicle) { return g_vehicles.contains(vehicle) ? &g_vehicles[vehicle] : nullptr; }

// What the game's shops ask.
bool Registrable(uint64_t vehicle)
{
    const auto& decorators = g_vehicles[vehicle].decorators;
    auto mark = decorators.find(kMayBeRemembered);
    return mark == decorators.end() || mark->second;
}

bool Remembered(uint64_t vehicle) { return g_vehicles[vehicle].decorators.contains(kRememberedAs); }

void Frames(int milliseconds)
{
    for (int i = 0; i < milliseconds; i += 20)
    {
        g_now += 20;
        MarksFrame(kPlayer, g_now);
    }
}

// The game's service: asked as the player gets behind the wheel.
void Service()
{
    if (g_inside && g_seat == -1 && Registrable(g_using))
        g_vehicles[g_using].decorators[kRememberedAs] = true;
}

void Sit(uint64_t vehicle, int seat = -1)
{
    g_using = vehicle;
    g_inside = false;
    g_seat = seat;
    Frames(3000);
    g_inside = true;
    Frames(200);
    Service();
}

void GetOut()
{
    g_using = 0;
    g_inside = false;
    Frames(20);
}

uint64_t Spawn(uint64_t vehicle)
{
    g_vehicles[vehicle] = {};
    MarkVehicle(Handle(vehicle));
    return vehicle;
}
}

void ModsLogLine(const wchar_t* format, ...)
{
    wchar_t line[512];
    va_list args;
    va_start(args, format);
    _vsnwprintf_s(line, _TRUNCATE, format, args);
    va_end(args);
    g_log += line;
    g_log += L"\n";
}

bool NativeCall::Invoke(uint64_t hash)
{
    m_result[0] = m_result[1] = 0;
    Vehicle* vehicle = Find(m_args[0]);
    auto name = static_cast<uint32_t>(m_args[2]);
    switch (hash)
    {
    case 0x3F960D8D8DCAAD87ull: m_result[0] = g_knowsMark; break;
    case 0xCB9B2320262E3240ull: m_result[0] = vehicle && vehicle->decorators.contains(name); break;
    case 0x8E544E68210C0E4Full: m_result[0] = vehicle && vehicle->decorators[name]; break;
    case 0x64E3C88D01D91B9Full:
        if (vehicle)
            vehicle->decorators[name] = m_args[3] != 0;
        break;
    case 0xD1F0E9882BD42914ull: m_result[0] = vehicle != nullptr; break;
    case 0xE5D157829F6B52FEull: m_result[0] = Handle(g_using).low; m_result[1] = Handle(g_using).high; break;
    case 0xDDD5FF1AB18934A8ull: m_result[0] = static_cast<uint32_t>(g_seat); break;
    case 0xD86446245C11B5F8ull: m_result[0] = g_inside && m_args[2] == g_using; break;
    case 0xA89B909E4BE89767ull: m_result[0] = vehicle && m_args[0] == g_using && g_indoors ? 4711 : 0; break;
    default: Check("marks: only known natives", false); return false;
    }
    return true;
}

int main()
{
    uint64_t car = Spawn(100);
    Check("marks: a new vehicle is marked", !Registrable(car));
    Sit(car);
    Check("marks: it isn't remembered as the player gets in", !Remembered(car) && !Registrable(car));
    Frames(60000);
    Service();
    Check("marks: nor on the road, however long", !Remembered(car) && !Registrable(car));
    g_indoors = true;
    Frames(20);
    Check("marks: in a shop it can be registered", Registrable(car) && !Remembered(car));
    g_indoors = false;
    Frames(20);
    Service();
    Check("marks: marked again once out of the shop", !Registrable(car) && !Remembered(car));
    g_indoors = true;
    Frames(20);
    Check("marks: a second visit works too", Registrable(car));
    GetOut();
    Check("marks: marked again once the player is out", !Registrable(car));
    Sit(car);
    Frames(3000);
    Check("marks: getting in again isn't remembered either", !Remembered(car) && Registrable(car));

    g_seat = 0;
    Frames(20);
    Check("marks: a passenger's vehicle is marked", !Registrable(car));
    Frames(5000);
    Check("marks: and stays so", !Registrable(car));
    g_seat = -1;
    Frames(100);
    Service();
    Check("marks: changing over to the wheel isn't remembered", !Remembered(car));
    Frames(2100);
    Check("marks: and can be registered after a moment", Registrable(car));

    uint64_t other = Spawn(200);
    g_using = other;
    Frames(20);
    Check("marks: straight into another vehicle, both are marked", !Registrable(car) && !Registrable(other));
    Frames(2100);
    MarkBeforeDelete(Handle(other));
    Check("marks: marked before the delete", !Registrable(other));
    Frames(1000);
    Check("marks: and not opened at once when the game kept it", !Registrable(other));
    Frames(2100);
    Check("marks: but later", Registrable(other));
    MarkBeforeDelete(Handle(other));
    g_vehicles.erase(other);
    GetOut();
    Frames(1500);

    Sit(car);
    Frames(3000);
    g_vehicles[car].decorators[kRememberedAs] = true;
    Frames(100);
    Check("marks: known as registered", RememberedByGame(Handle(car)));
    g_indoors = false;
    Frames(1000);
    GetOut();
    Frames(1000);
    Check("marks: a registered vehicle stays unmarked", Registrable(car));
    g_indoors = true;

    uint64_t street = 300;
    g_vehicles[street] = {};
    Sit(street);
    Frames(3000);
    GetOut();
    MarkBeforeDelete(Handle(street));
    Check("marks: a vehicle from the street is left alone", !g_vehicles[street].decorators.contains(kMayBeRemembered));

    uint64_t first = Spawn(1000);
    Sit(first);
    Frames(2100);
    for (uint64_t i = 1; i <= 40; i++)
        Spawn(1000 + i);
    Check("marks: the one being driven is watched past the limit", Registrable(first));
    GetOut();
    Check("marks: and marked again afterwards", !Registrable(first));
    Sit(1001);
    Frames(5000);
    Check("marks: one past the limit keeps its mark", !Registrable(1001) && !Remembered(1001));
    GetOut();

    g_knowsMark = false;
    g_log.clear();
    uint64_t unmarked = Spawn(5000);
    Check("marks: a game without the mark is said so", g_vehicles[unmarked].decorators.empty() && g_log.find(L"doesn't know the mark") != std::wstring::npos);

    std::printf("%s\n", g_failures ? "FAILED" : "all marks tests passed");
    return g_failures ? 1 : 0;
}
