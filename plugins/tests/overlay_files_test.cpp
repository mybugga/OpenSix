// Tests the mods' data the larp plugin gives the game straight from its files (larp/larp_overlay_files.cpp) on a made-up
// game folder, read the ways the runner reads: prints "ok"/"FAIL" lines for run.ps1 and exits non-zero on a failure.
#include <windows.h>

#include <algorithm>
#include <atomic>
#include <cstdarg>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <string>
#include <thread>
#include <vector>

#include "../larp/larp_overlay_files.h"
#include "../larp/larp_status.h"
#include "../opensix_asi/mods_redirect.h"

namespace
{
int g_failures, g_problems;

void Check(const char* name, bool condition)
{
    std::printf("%s %s\n", condition ? "ok  " : "FAIL", name);
    if (!condition)
        g_failures++;
}

using Bytes = std::vector<uint8_t>;

Bytes Made(size_t size, uint32_t seed)
{
    Bytes bytes(size);
    for (auto& b : bytes)
    {
        seed = seed * 1664525 + 1013904223;
        b = static_cast<uint8_t>(seed >> 24);
    }
    return bytes;
}

void Write(const std::wstring& path, const void* data, size_t size)
{
    HANDLE file = CreateFileW(path.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, 0, nullptr);
    DWORD written = 0;
    WriteFile(file, data, static_cast<DWORD>(size), &written, nullptr);
    CloseHandle(file);
}

// A made-up archive: "RPF9", 8 bytes, the trailer's size, data, trailer.
Bytes Archive(size_t data, uint32_t trailer, uint32_t seed)
{
    Bytes bytes = Made(data + trailer, seed);
    const uint32_t magic = 0x52504639;
    memcpy(bytes.data(), &magic, 4);
    memcpy(bytes.data() + 12, &trailer, 4);
    return bytes;
}

// The version a manifest names: FNV-1a of an archive's first 0x1B0 bytes (OpenSix's Rpf9Overlay.MarkOf).
unsigned long long Mark(const Bytes& archive, size_t marked = 0x1B0)
{
    uint64_t hash = 0xCBF29CE484222325;
    for (size_t i = 0; i < marked; i++)
        hash = (hash ^ archive[i]) * 0x100000001B3;
    return hash;
}

bool ReadAt(HANDLE file, uint64_t offset, void* buffer, DWORD length, DWORD& read, HANDLE event = nullptr)
{
    OVERLAPPED at{};
    at.Offset = static_cast<DWORD>(offset);
    at.OffsetHigh = static_cast<DWORD>(offset >> 32);
    at.hEvent = event;
    if (ReadFile(file, buffer, length, &read, &at))
        return true;
    return GetLastError() == ERROR_IO_PENDING && GetOverlappedResult(file, &at, &read, TRUE);
}

bool Same(HANDLE file, const Bytes& expected, uint64_t offset, DWORD length, HANDLE event = nullptr)
{
    Bytes buffer(length, 0xEE);
    DWORD read = 0;
    size_t wanted = offset >= expected.size() ? 0 : std::min<size_t>(length, expected.size() - offset);
    bool ok = ReadAt(file, offset, buffer.data(), length, read, event);
    return wanted == 0 ? !ok && GetLastError() == ERROR_HANDLE_EOF : ok && read == wanted && memcmp(buffer.data(), expected.data() + offset, wanted) == 0;
}

HANDLE Open(const std::wstring& path, DWORD flags = 0)
{
    return CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, flags, nullptr);
}

int g_apc;
void CALLBACK Completed(DWORD error, DWORD bytes, LPOVERLAPPED) { g_apc = error ? -1 : static_cast<int>(bytes); }
} // namespace

void StatusProblem(const wchar_t* format, ...)
{
    va_list args;
    va_start(args, format);
    std::vwprintf(format, args);
    va_end(args);
    std::wprintf(L"\n");
    g_problems++;
}

// The argument: a folder of its own that doesn't exist yet (the caller deletes it: the plugin's files stay open here).
int wmain(int argc, wchar_t** argv)
{
    if (argc != 2)
        return 2;
    std::wstring work = argv[1];
    std::wstring game = work + L"\\game", own = game + L"\\mods\\opensix", redirects = own + L"\\redirects\\";
    for (const auto& folder : { work, game, game + L"\\mods", own, own + L"\\redirects", own + L"\\packages", own + L"\\textures" })
        CreateDirectoryW(folder.c_str(), nullptr);

    const size_t data = 200000;
    const uint32_t trailer = 0x230;
    Bytes original = Archive(data, trailer, 1), other = Archive(5000, 64, 2), packageA = Made(300000, 3), packageB = Made(90000, 4);
    Write(game + L"\\anim.rpf", original.data(), original.size());
    Write(game + L"\\data.rpf", other.data(), other.size());
    Write(own + L"\\packages\\a.o6mod", packageA.data(), packageA.size());
    Write(own + L"\\packages\\b.o6mod", packageB.data(), packageB.size());

    // Two pieces of A with a hole between, one of B right after and a part of the archive shown a second time, then what the
    // game should see.
    struct { uint64_t place; size_t length; const Bytes* from; size_t offset; } pieces[] = {
        { 204800, 70001, &packageA, 77 }, { 280000, 4096, &packageA, 200000 }, { 284096, 60000, &packageB, 13 }, { 400000, 30000, &original, 90000 } };
    Bytes expected(original.begin(), original.begin() + data);
    expected.resize(430000);
    for (const auto& piece : pieces)
        memcpy(expected.data() + piece.place, piece.from->data() + piece.offset, piece.length);
    expected.insert(expected.end(), original.begin() + data, original.end());

    // Loose files: one put together, one with a copy, two the game changed (one at the same size, in the last row of its
    // table), one whose piece is too short.
    Bytes loose = Made(150001, 5), head = Made(1300, 6), tail = Made(777, 7);
    const uint32_t rows = 100;
    memcpy(loose.data() + 4, &rows, 4);
    const unsigned long long mark = Mark(loose, 16 + rows * 8);
    Bytes moved = loose;
    moved[16 + rows * 8 - 1] ^= 1;
    for (const wchar_t* name : { L"\\a.ttpf", L"\\copied.ttpf", L"\\updated.ttpf", L"\\short.ttpf" })
        Write(game + name, loose.data(), loose.size());
    Write(game + L"\\moved.ttpf", moved.data(), moved.size());
    Write(game + L"\\mods\\copied.ttpf", tail.data(), tail.size());
    Write(own + L"\\textures\\H.bin", head.data(), head.size());
    Write(own + L"\\textures\\t.bin", tail.data(), tail.size());
    char parts[1024];
    int listed = sprintf_s(parts, "file a.ttpf %zx %llx\npart H.bin 0 514\npart - 400 20000\npart t.bin 5 7\npart - 20407 %zx\npart t.bin 0 309\n"
        "file copied.ttpf %zx %llx\npart - 0 10\nfile updated.ttpf 5 %llx\npart - 0 5\nfile moved.ttpf %zx %llx\npart - 0 5\n"
        "file short.ttpf %zx %llx\npart t.bin 0 1000\npart - 0 5\n",
        loose.size(), mark, loose.size() - 0x20407, loose.size(), mark, mark, moved.size(), mark, loose.size(), mark);
    Write(own + L"\\textures.txt", parts, listed);
    Bytes joined(head.begin(), head.end());
    joined.insert(joined.end(), loose.begin() + 0x400, loose.begin() + 0x20400);
    joined.insert(joined.end(), tail.begin() + 5, tail.begin() + 12);
    joined.insert(joined.end(), loose.begin() + 0x20407, loose.end());
    joined.insert(joined.end(), tail.begin(), tail.end());

    auto manifest = [&](const wchar_t* name, const char* format, auto... args)
    {
        char text[1024];
        int length = sprintf_s(text, format, args...);
        std::wstring path = redirects + name;
        Write(path, text, length);
        return path;
    };
    char anim[64];
    sprintf_s(anim, "archive anim.rpf %zx %llx\n", original.size(), Mark(original));
    auto a = manifest(L"30-a.txt", "# owner a\n%ssource packages/a.o6mod %zx\ndata anim.rpf %llx %zx packages/a.o6mod %zx\ndata anim.rpf %llx %zx packages/a.o6mod %zx\n",
        anim, packageA.size(), pieces[0].place, pieces[0].length, pieces[0].offset, pieces[1].place, pieces[1].length, pieces[1].offset);
    std::string rest = anim;
    for (int i = 2; i < 4; i++)
    {
        char line[128];
        sprintf_s(line, "data anim.rpf %llx %zx %s %zx\n", pieces[i].place, pieces[i].length, pieces[i].from == &original ? "-" : "packages\\B.o6mod", pieces[i].offset);
        rest += line;
    }
    auto b = manifest(L"30-b.txt", "%s", rest.c_str());
    auto plain = manifest(L"30-plain.txt", "# nothing direct\n");
    auto missing = manifest(L"31-missing.txt", "%sdata anim.rpf 90000 10 packages/gone.o6mod 0\n", anim);
    auto changed = manifest(L"31-changed.txt", "%ssource packages/b.o6mod 1\ndata anim.rpf 90000 10 packages/b.o6mod 0\n", anim);
    auto shortFile = manifest(L"31-short.txt", "%sdata anim.rpf 90000 10 packages/b.o6mod %zx\n", anim, packageB.size() - 8);
    auto overlap = manifest(L"31-overlap.txt", "%sdata anim.rpf %llx 10 packages/b.o6mod 0\n", anim, pieces[2].place + 16);
    auto overOwn = manifest(L"31-overown.txt", "%sdata anim.rpf 1000 10 packages/b.o6mod 0\n", anim);
    auto noVersion = manifest(L"31-noversion.txt", "data anim.rpf 90000 10 packages/b.o6mod 0\n");
    auto otherSize = manifest(L"31-othersize.txt", "archive data.rpf %zx %llx\narchive anim.rpf %zx %llx\ndata data.rpf 90000 10 packages/b.o6mod 0\n",
        other.size(), Mark(other), original.size() - 16, Mark(original));
    auto otherMark = manifest(L"31-othermark.txt", "# owner edits\narchive anim.rpf %zx %llx\ndata anim.rpf 90000 10 packages/b.o6mod 0\n", original.size(), Mark(other));
    auto escapes = manifest(L"31-escapes.txt", "%sdata anim.rpf 90000 10 ../../anim.rpf 0\n", anim);
    auto noArchive = manifest(L"31-noarchive.txt", "archive levels.rpf 10 10\ndata levels.rpf 90000 10 packages/b.o6mod 0\n");

    // Archives with a copy in the mods folder: one that an older OpenSix has added data to since, and one just as the game's.
    const size_t otherEnd = 5000;
    Bytes grown(other.begin(), other.begin() + otherEnd), laid = grown, added = Made(4096, 8);
    grown.insert(grown.end(), added.begin(), added.end());
    laid.resize(0x1400);
    laid.insert(laid.end(), packageB.begin(), packageB.begin() + 0x10);
    for (Bytes* copy : { &grown, &laid })
        copy->insert(copy->end(), other.begin() + otherEnd, other.end());
    for (const wchar_t* name : { L"\\grown.rpf", L"\\same.rpf", L"\\mods\\same.rpf" })
        Write(game + name, other.data(), other.size());
    Write(game + L"\\mods\\grown.rpf", grown.data(), grown.size());
    auto grownCopy = manifest(L"32-grown.txt", "archive grown.rpf %zx %llx\ndata grown.rpf 1400 10 packages/b.o6mod 0\n", other.size(), Mark(other));
    auto sameCopy = manifest(L"32-same.txt", "archive same.rpf %zx %llx\ndata same.rpf 1400 10 packages/b.o6mod 0\n", other.size(), Mark(other));

    Check("the mods redirect starts", StartModsRedirect(game, work + L"\\log.txt", L"test", false));
    auto usable = StartOverlayFiles(game, { a, b, plain, missing, changed, shortFile, overlap, overOwn, noVersion, otherSize, otherMark, escapes, noArchive,
        grownCopy, sameCopy });
    Check("only the manifests whose data is there are used", usable == std::vector<std::wstring>{ a, b, plain, sameCopy });
    Check("each manifest and loose file left out is a problem", g_problems == 11 + 3);
    g_problems = 0;

    HANDLE file = Open(game + L"\\anim.rpf");
    LARGE_INTEGER size{};
    GetFileSizeEx(file, &size);
    Check("the archive's size counts the pieces", static_cast<size_t>(size.QuadPart) == expected.size());
    BY_HANDLE_FILE_INFORMATION info{};
    GetFileInformationByHandle(file, &info);
    Check("its size by handle does too", info.nFileSizeLow == expected.size() && info.nFileSizeHigh == 0);
    WIN32_FILE_ATTRIBUTE_DATA byPath{};
    GetFileAttributesExW((game + L"\\ANIM.rpf").c_str(), GetFileExInfoStandard, &byPath);
    Check("its size and time by path agree", byPath.nFileSizeLow == expected.size() && CompareFileTime(&byPath.ftLastWriteTime, &info.ftLastWriteTime) == 0);
    FILE_STANDARD_INFO standard{};
    FILE_BASIC_INFO basic{};
    GetFileInformationByHandleEx(file, FileStandardInfo, &standard, sizeof(standard));
    GetFileInformationByHandleEx(file, FileBasicInfo, &basic, sizeof(basic));
    WIN32_FIND_DATAW real{};
    FindClose(FindFirstFileW((game + L"\\anim.rpf").c_str(), &real));
    ULARGE_INTEGER realTime{ { real.ftLastWriteTime.dwLowDateTime, real.ftLastWriteTime.dwHighDateTime } };
    Check("its time differs from the game's own file", static_cast<ULONGLONG>(basic.LastWriteTime.QuadPart) > realTime.QuadPart
        && static_cast<size_t>(standard.EndOfFile.QuadPart) == expected.size());

    Check("the whole archive in one read", Same(file, expected, 0, static_cast<DWORD>(expected.size())));
    Check("a read past the end is cut", Same(file, expected, expected.size() - 100, 4096));
    Check("a read at the end gives the end of the file", Same(file, expected, expected.size(), 16));
    bool all = true;
    std::vector<uint64_t> edges = { data, expected.size() - trailer, expected.size() };
    for (const auto& piece : pieces)
        edges.insert(edges.end(), { piece.place, piece.place + piece.length });
    for (uint64_t edge : edges)
        for (int before : { 0, 1, 16, 900 })
            for (DWORD length : { 1u, 15u, 16u, 4096u, 100000u })
                all &= Same(file, expected, edge - before, length);
    Check("reads across every edge", all);

    // Reads without an offset go on from the last one, as fread and the game's own reads do.
    LARGE_INTEGER to{};
    to.QuadPart = -static_cast<LONGLONG>(trailer);
    SetFilePointerEx(file, to, &size, FILE_END);
    Check("seeking from the end counts the pieces", static_cast<size_t>(size.QuadPart) == expected.size() - trailer);
    to.QuadPart = 199000;
    SetFilePointerEx(file, to, nullptr, FILE_BEGIN);
    Bytes stream;
    for (DWORD read = 1; read;)
    {
        uint8_t part[777];
        read = 0;
        if (!ReadFile(file, part, sizeof(part), &read, nullptr))
            break;
        stream.insert(stream.end(), part, part + read);
    }
    Check("reading on to the end", stream == Bytes(expected.begin() + 199000, expected.end()));

    HANDLE again = ReOpenFile(file, GENERIC_READ, FILE_SHARE_READ, 0);
    Check("a reopened handle reads the pieces", Same(again, expected, 279000, 9000));
    HANDLE uncached = ReOpenFile(file, GENERIC_READ, FILE_SHARE_READ, FILE_FLAG_NO_BUFFERING);
    void* aligned = VirtualAlloc(nullptr, 65536, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    DWORD read = 0;
    Check("an uncached handle reads the pieces", ReadAt(uncached, 204800 - 8192, aligned, 65536, read) && read == 65536
        && memcmp(aligned, expected.data() + 204800 - 8192, 65536) == 0);
    CloseHandle(uncached);

    HANDLE overlapped = Open(game + L"\\anim.rpf", FILE_FLAG_OVERLAPPED), event = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    Check("an overlapped handle reads the pieces", Same(overlapped, expected, 279000, 9000, event) && Same(overlapped, expected, 1000, 9000, event));
    OVERLAPPED at{};
    at.Offset = 284096;
    Bytes callback(5000);
    bool started = ReadFileEx(overlapped, callback.data(), 5000, &at, &Completed);
    SleepEx(1000, TRUE);
    Check("a completion routine is called", started && g_apc == 5000 && memcmp(callback.data(), expected.data() + 284096, 5000) == 0);

    HANDLE looseFile = Open(game + L"\\A.ttpf");
    GetFileSizeEx(looseFile, &size);
    all = Same(looseFile, joined, 0, static_cast<DWORD>(joined.size())) && Same(looseFile, joined, joined.size() - 9, 4096) && Same(looseFile, joined, joined.size(), 8);
    for (size_t edge : { size_t(1300), size_t(1300 + 0x20000), size_t(1307 + 0x20000), joined.size() - tail.size() })
        for (int before : { 0, 1, 700 })
            for (DWORD length : { 1u, 5u, 4096u, 140000u })
                all &= Same(looseFile, joined, edge - before, length);
    Check("a loose file is put together from its parts", all && static_cast<size_t>(size.QuadPart) == joined.size());
    CloseHandle(looseFile);
    auto whole = [&](const wchar_t* name, const Bytes& expectedBytes)
    {
        HANDLE one = Open(game + name);
        LARGE_INTEGER length{};
        GetFileSizeEx(one, &length);
        bool same = static_cast<size_t>(length.QuadPart) == expectedBytes.size() && Same(one, expectedBytes, 0, static_cast<DWORD>(expectedBytes.size()));
        CloseHandle(one);
        return same;
    };
    Check("a copy of an archive that was added to since is read as it is", whole(L"\\grown.rpf", grown));
    Check("a copy like the game's archive has the pieces in it", whole(L"\\same.rpf", laid));
    Check("a loose file's copy goes before its parts", whole(L"\\copied.ttpf", tail));
    Check("a loose file the game changed is its own", whole(L"\\updated.ttpf", loose));
    Check("a loose file the game changed at the same size is its own", whole(L"\\moved.ttpf", moved));
    Check("a loose file with a part that is gone is the game's own", whole(L"\\short.ttpf", loose));

    // The same handle numbers for other files: none of them may be taken for the archive.
    CloseHandle(again);
    bool clean = true;
    for (int i = 0; i < 2000; i++)
    {
        HANDLE one = Open(game + L"\\anim.rpf");
        CloseHandle(one);
        HANDLE two = Open(game + L"\\data.rpf");
        clean &= Same(two, other, 4000, 5000);
        CloseHandle(two);
    }
    Check("a closed handle's number is another file's again", clean);

    // As the runner's workers: a handle each, and all on one, while other threads open and close files.
    std::atomic<int> wrong = 0;
    std::vector<std::thread> threads;
    for (uint32_t t = 0; t < 8; t++)
        threads.emplace_back([&, t]
        {
            HANDLE mine = t % 2 ? file : ReOpenFile(file, GENERIC_READ, FILE_SHARE_READ, 0);
            uint32_t seed = t + 1;
            for (int i = 0; i < 3000; i++)
            {
                seed = seed * 1664525 + 1013904223;
                uint64_t offset = seed % expected.size();
                DWORD length = 1 + (seed >> 12) % 70000;
                if (!Same(mine, expected, offset, length))
                    wrong++;
                if (i % 16 == 0)
                {
                    HANDLE plainFile = Open(game + L"\\data.rpf");
                    if (!Same(plainFile, other, 0, 5064))
                        wrong++;
                    CloseHandle(plainFile);
                }
            }
            if (mine != file)
                CloseHandle(mine);
        });
    for (auto& thread : threads)
        thread.join();
    Check("eight threads read at once", wrong == 0);

    // What the hooks cost: reads of the game's own data and of a piece, cached.
    auto time = [&](HANDLE handle, uint64_t offset)
    {
        LARGE_INTEGER start, end, frequency;
        uint8_t block[4096];
        QueryPerformanceFrequency(&frequency);
        QueryPerformanceCounter(&start);
        for (int i = 0; i < 10000; i++)
            ReadAt(handle, offset, block, sizeof(block), read);
        QueryPerformanceCounter(&end);
        return (end.QuadPart - start.QuadPart) * 1e6 / frequency.QuadPart / 10000;
    };
    HANDLE untouched = Open(own + L"\\packages\\a.o6mod");
    std::printf("4 KB reads: another file %.2f us, the archive's own data %.2f us, a piece %.2f us\n", time(untouched, 8192), time(file, 8192), time(file, 208896));
    CloseHandle(untouched);
    CloseHandle(file);
    CloseHandle(overlapped);
    std::printf("%d wrong\n", g_failures);
    return g_failures ? 1 : 0;
}
