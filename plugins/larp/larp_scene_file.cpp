#include "larp_scene_file.h"

#include <algorithm>
#include <cmath>
#include <cwctype>
#include <tuple>

#include "larp_console_text.h"

namespace
{
constexpr int kVersion = 2;
constexpr float kRadians = 3.14159265f / 180.0f, kLeastTurn = 0.001f;

using Words = std::vector<std::wstring>;

// Of a name, or of 0x and digits, which stand for a name that isn't a word.
uint32_t HashOf(const std::wstring& name)
{
    uint64_t hash = 0;
    return ParseBits(name, hash) ? static_cast<uint32_t>(hash) : Joaat(ToUtf8(name));
}

// A name that may be missing, which is written as -; its hash is 0 then.
std::wstring Named(const std::wstring& word)
{
    return word == L"-" ? std::wstring() : word;
}

uint32_t NamedHash(const std::wstring& word)
{
    return word == L"-" ? 0 : HashOf(word);
}

bool Numbers(const Words& words, size_t first, size_t count, float* values)
{
    if (words.size() < first + count)
        return false;
    for (size_t i = 0; i < count; i++)
        if (!ParseFloat(words[first + i], values[i]) || !std::isfinite(values[i]))
            return false;
    return true;
}

// x y z heading
bool ReadStanding(const Words& words, size_t first, ScenePlace& place)
{
    float n[4];
    if (!Numbers(words, first, 4, n))
        return false;
    place = {{n[0], n[1], n[2]}, {0, 0, std::sin(n[3] * kRadians / 2), std::cos(n[3] * kRadians / 2)}};
    return true;
}

// x y z qx qy qz qw. (0 0 0 0 is no turn at all.)
bool ReadPlace(const Words& words, size_t first, ScenePlace& place)
{
    float n[7];
    if (!Numbers(words, first, 7, n))
        return false;
    float length = std::hypot(std::hypot(n[3], n[4]), std::hypot(n[5], n[6]));
    if (!(length > kLeastTurn))
        return false;
    place = {{n[0], n[1], n[2]}, {n[3] / length, n[4] / length, n[5] / length, n[6] / length}};
    return true;
}

bool ReadPlays(const Words& words, PlaySettings& plays)
{
    float n[3];
    uint64_t physics = 0;
    if (words.size() != 9 || !ParseBits(words[1], plays.play) || !ParseBits(words[2], plays.task) || !ParseBits(words[3], plays.limbs) ||
        !ParseBits(words[4], physics) || !Numbers(words, 6, 3, n))
        return false;
    plays.physics = static_cast<uint32_t>(physics);
    plays.mask = NamedHash(words[5]);
    plays.speed = n[0];
    plays.blendIn = n[1];
    plays.blendOut = n[2];
    return true;
}

// Where the one of a name is among the things, peds or cameras; -1 for none. The builder's names differ by more than case.
template <class T>
int IndexOf(const std::vector<T>& named, const std::wstring& name)
{
    auto found = std::find_if(named.begin(), named.end(), [&](const T& one) { return SameText(one.name, name); });
    return found == named.end() ? -1 : static_cast<int>(found - named.begin());
}

bool HasPart(const Scene& scene, const std::wstring& name)
{
    return IndexOf(scene.things, name) >= 0 || IndexOf(scene.peds, name) >= 0;
}

// at <frame> <place>, or held <from> <to> <by> <bone> <place>. The thing's clip has its way; here is where it starts,
// whether it leaves that place, and what carries it.
bool ReadWay(const Words& words, SceneThing& thing)
{
    if (words[0] == L"at")
    {
        ScenePlace place;
        if (!ReadPlace(words, 2, place))
            return false;
        thing.way.push_back({_wtoi(words[1].c_str()), place});
        if (words[1] == L"0")
            thing.place = place;
        else
            thing.moves = true;
        return true;
    }
    SceneHold hold;
    if (!ReadPlace(words, 5, hold.place) || SameText(words[3], thing.name))
        return false;
    hold.from = _wtoi(words[1].c_str());
    hold.to = _wtoi(words[2].c_str());
    hold.by = words[3];
    hold.bone = NamedHash(words[4]);
    thing.holds.push_back(hold);
    thing.moves = true;
    return true;
}

// weapon <hash>, or weapon <hash> <dictionary> <effect> <x> <y> <z> for one that shoots
bool ReadWeapon(const Words& words, SceneWeapon& weapon)
{
    float n[3] = {};
    bool shoots = words.size() == 7;
    if ((!shoots && words.size() != 2) || (shoots && !Numbers(words, 4, 3, n)))
        return false;
    weapon.hash = HashOf(words[1]);
    if (shoots)
    {
        weapon.dictionary = words[2];
        weapon.flash = words[3];
        weapon.muzzle = {n[0], n[1], n[2]};
    }
    return true;
}

// shot <frame> [<damage>]
bool ReadShot(const Words& words, SceneWeapon& weapon)
{
    if (words.size() < 2 || words.size() > 3 || weapon.flash.empty())
        return false;
    weapon.shots.push_back({_wtoi(words[1].c_str())});
    if (words.size() == 3)
        weapon.shots.back().damage = _wtoi(words[2].c_str());
    return true;
}

bool ReadPed(const Words& words, Scene& scene)
{
    if (words.size() < 7)
        return false;
    ScenePed ped{words[1], Named(words[2]), words[3]};
    ped.climbs = words[4] == L"climbs";
    if (words[4] == L"sits")
    {
        ped.on = IndexOf(scene.things, words[5]);
        ped.seat = HashOf(words[6]);
        if (words.size() > 7)
            ped.number = _wtoi(words[7].c_str());
        if (ped.on < 0)
            return false;
    }
    else if (!ReadStanding(words, 5, ped.place))
        return false;
    scene.peds.push_back(ped);
    return true;
}

// effect <name> <dictionary> <effect> <from> <to> <scale> <on> <bone> <place>
bool ReadEffect(const Words& words, Scene& scene)
{
    SceneEffect effect;
    if (!ReadPlace(words, 9, effect.place) || !Numbers(words, 6, 1, &effect.scale))
        return false;
    effect.name = words[1];
    effect.dictionary = words[2];
    effect.effect = words[3];
    effect.from = _wtoi(words[4].c_str());
    if (words[5] != L"-")
        effect.to = _wtoi(words[5].c_str());
    effect.on = Named(words[7]);
    effect.bone = NamedHash(words[8]);
    if (!effect.on.empty() && !HasPart(scene, effect.on))
        return false;
    scene.effects.push_back(effect);
    return true;
}

// view <frame> <place> <degrees>
bool ReadView(const Words& words, SceneCamera& camera)
{
    SceneView view;
    if (!ReadPlace(words, 2, view.place) || !Numbers(words, 9, 1, &view.degrees))
        return false;
    view.frame = _wtoi(words[1].c_str());
    camera.views.push_back(view);
    return true;
}

// cut <frame> <camera>
bool ReadCut(const Words& words, Scene& scene)
{
    if (words.size() != 3)
        return false;
    SceneCut cut{_wtoi(words[1].c_str()), IndexOf(scene.cameras, words[2])};
    scene.cuts.push_back(cut);
    return cut.camera >= 0 || Named(words[2]).empty();
}

// The listed frames that one is between, and how far on the way from the first to the other: the same one twice before the
// first of all and after the last.
template <class T>
std::tuple<const T&, const T&, float> Between(const std::vector<T>& listed, float frame)
{
    auto after = std::find_if(listed.begin(), listed.end(), [&](const T& one) { return one.frame > frame; });
    const T& to = after == listed.end() ? listed.back() : *after;
    if (after == listed.begin() || after == listed.end())
        return {to, to, 0.0f};
    const T& from = after[-1];
    return {from, to, (frame - from.frame) / (to.frame - from.frame)};
}

float Mix(float a, float b, float t)
{
    return a + (b - a) * t;
}

ScenePlace Mix(const ScenePlace& from, const ScenePlace& to, float t)
{
    const Turn &a = from.turn, &b = to.turn;
    // The same turn has two signs.
    float sign = a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w < 0 ? -1.0f : 1.0f;
    Turn turn{Mix(a.x, b.x * sign, t), Mix(a.y, b.y * sign, t), Mix(a.z, b.z * sign, t), Mix(a.w, b.w * sign, t)};
    float length = std::sqrt(turn.x * turn.x + turn.y * turn.y + turn.z * turn.z + turn.w * turn.w);
    return {{Mix(from.at.x, to.at.x, t), Mix(from.at.y, to.at.y, t), Mix(from.at.z, to.at.z, t)}, {turn.x / length, turn.y / length, turn.z / length, turn.w / length}};
}

// Reads a line; false when it is wrong. `around` is the name of what the scene is around, which comes after it.
bool ReadLine(const Words& words, Scene& scene, std::wstring& around)
{
    const std::wstring& kind = words[0];
    if (kind == L"scene")
    {
        if (words.size() != 5 || _wtoi(words[1].c_str()) != kVersion)
            return false;
        scene.dictionary = words[2];
        scene.frames = _wtoi(words[4].c_str());
        return Numbers(words, 3, 1, &scene.framesPerSecond) && scene.framesPerSecond > 0 && scene.frames > 0;
    }
    if (kind == L"plays")
        return ReadPlays(words, scene.plays);
    if (kind == L"walks")
        return Numbers(words, 1, 1, &scene.walks);
    if (kind == L"around")
    {
        if (words.size() != 2)
            return false;
        around = words[1];
        return true;
    }
    if (kind == L"needs")
    {
        if (words.size() != 2 && words.size() != 6)
            return false;
        scene.needs.push_back({words[1]});
        return words.size() == 2 || ReadStanding(words, 2, scene.needs.back().side.emplace());
    }
    if (kind == L"middle")
        return ReadStanding(words, 1, scene.middle);
    if (kind == L"vehicle" || kind == L"prop")
    {
        if (words.size() < 4)
            return false;
        SceneThing thing{words[1], Named(words[2]), words[3], kind == L"vehicle"};
        for (size_t i = 4; i < words.size(); i++)
            if (words[i] == L"world")
                thing.world = true;
            else if (words[i] == L"high")
                thing.high = true;
            else
                return false;
        scene.things.push_back(thing);
        return true;
    }
    if (kind == L"engine")
    {
        float speed;
        if (words.size() != 2 || scene.things.empty() || !Numbers(words, 1, 1, &speed))
            return false;
        scene.things.back().engine = speed;
        return true;
    }
    if (kind == L"at" || kind == L"held")
        return !scene.things.empty() && ReadWay(words, scene.things.back());
    if (kind == L"weapon" || kind == L"shot")
        return !scene.things.empty() && (kind == L"weapon" ? ReadWeapon : ReadShot)(words, scene.things.back().weapon);
    if (kind == L"effect")
        return ReadEffect(words, scene);
    if (kind == L"camera")
    {
        if (words.size() != 2)
            return false;
        scene.cameras.push_back({words[1]});
        return true;
    }
    if (kind == L"view")
        return !scene.cameras.empty() && ReadView(words, scene.cameras.back());
    if (kind == L"cut")
        return ReadCut(words, scene);
    return kind == L"ped" && ReadPed(words, scene);
}

// The turn `b`, and then `a`.
Turn Times(const Turn& a, const Turn& b)
{
    return {a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y, a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x, a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w,
        a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z};
}

// Whether what a line names is in the scene, once all of it is read: what it is around and what carries a thing may come
// after that line, as a camera's views do.
bool FindsNamed(const Words& words, const Scene& scene)
{
    if (words[0] == L"around")
        return scene.around >= 0;
    if (words[0] == L"held")
        return HasPart(scene, words[3]);
    return words[0] != L"camera" || !scene.cameras[IndexOf(scene.cameras, words[1])].views.empty();
}
} // namespace

std::optional<Scene> ReadScene(const std::wstring& text, std::wstring* problem)
{
    Scene scene;
    std::wstring around;
    const std::vector<std::wstring> lines = SplitLines(text);
    auto each = [&](auto&& right)
    {
        for (size_t i = 0; i < lines.size(); i++)
            if (Words words = SplitWords(lines[i]); !words.empty() && !right(words))
            {
                if (problem && !scene.dictionary.empty())
                    *problem = L"line " + std::to_wstring(i + 1) + L" of its scene file is wrong: " + lines[i];
                return false;
            }
        return true;
    };
    if (!each([&](const Words& words) { return ReadLine(words, scene, around); }) || scene.dictionary.empty())
        return std::nullopt;
    scene.around = around.empty() ? -1 : IndexOf(scene.things, around);
    if (!each([&](const Words& words) { return FindsNamed(words, scene); }))
        return std::nullopt;
    if (!scene.peds.empty())
        return scene;
    if (problem)
        *problem = L"its scene file has no ped";
    return std::nullopt;
}

int CameraAt(const Scene& scene, float frame)
{
    // A clip's phase doesn't always give the whole frame it is in.
    constexpr float kNearly = 0.01f;
    int camera = -1;
    for (const SceneCut& cut : scene.cuts)
        if (cut.frame <= frame + kNearly)
            camera = cut.camera;
    return camera;
}

SceneView ViewAt(const SceneCamera& camera, float frame)
{
    auto [from, to, t] = Between(camera.views, frame);
    return {from.frame, Mix(from.place, to.place, t), Mix(from.degrees, to.degrees, t)};
}

ScenePlace PlaceAt(const SceneThing& thing, float frame)
{
    auto [from, to, t] = Between(thing.way, frame);
    return Mix(from.place, to.place, t);
}

ScenePlace InWorld(const Vec3& at, float heading, const ScenePlace& place)
{
    float sine = std::sin(heading), cosine = std::cos(heading), s = std::sin(heading / 2), c = std::cos(heading / 2);
    const Turn& t = place.turn;
    return {{at.x + place.at.x * cosine - place.at.y * sine, at.y + place.at.x * sine + place.at.y * cosine, at.z + place.at.z},
        {c * t.x - s * t.y, c * t.y + s * t.x, c * t.z + s * t.w, c * t.w - s * t.z}};
}

ScenePlace FromThing(const ScenePlace& thing, const ScenePlace& place)
{
    const Turn &t = thing.turn, back{-t.x, -t.y, -t.z, t.w};
    Turn at = Times(Times(back, {place.at.x - thing.at.x, place.at.y - thing.at.y, place.at.z - thing.at.z, 0}), t);
    return {{at.x, at.y, at.z}, Times(back, place.turn)};
}

Vec3 Angles(const Turn& t)
{
    float upright = 2 * (t.y * t.z + t.w * t.x);
    if (std::abs(upright) > 0.9999f)
        return {std::copysign(3.14159265f / 2, upright), 0, std::atan2(2 * (t.x * t.y + t.w * t.z), 1 - 2 * (t.y * t.y + t.z * t.z))};
    return {std::asin(upright), std::atan2(-2 * (t.x * t.z - t.w * t.y), 1 - 2 * (t.x * t.x + t.y * t.y)),
        std::atan2(-2 * (t.x * t.y - t.w * t.z), 1 - 2 * (t.x * t.x + t.z * t.z))};
}
