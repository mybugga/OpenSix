// The runner opens an archive once, asks its length and time, reopens the handle for each of its workers (ReOpenFile) and
// reads with NtReadFile at explicit offsets. So handles are followed from CreateFile* through ReOpenFile to NtClose, and
// reads, lengths and times of the followed ones are answered for the archive with the mods' data in it. Everything else
// in the process pays one table lookup per call.
#include "larp_overlay_files.h"

#include <windows.h>
#include <winternl.h>

#include <MinHook.h>

#include "../opensix_asi/mods_redirect.h"
#include "larp_manifest.h"
#include "larp_status.h"

#include <algorithm>
#include <atomic>
#include <cstdint>
#include <cstring>
#include <cwctype>

namespace
{
constexpr NTSTATUS kSuccess = 0;
constexpr NTSTATUS kPending = 0x00000103;
constexpr NTSTATUS kEndOfFile = static_cast<NTSTATUS>(0xC0000011);
constexpr NTSTATUS kBufferOverflow = static_cast<NTSTATUS>(0x80000005);
constexpr NTSTATUS kNoResources = static_cast<NTSTATUS>(0xC000009A);
constexpr uint32_t kRpf9 = 0x52504639;

struct Piece
{
    uint64_t place = 0, length = 0, offset = 0;
    HANDLE source = nullptr;        // a file of mods\opensix, or the archive itself
};

struct Archive
{
    std::wstring name;              // relative to the game folder, lower case, backslashes
    HANDLE base = nullptr;          // the archive itself: the mods copy when there is one
    uint64_t size = 0, dataEnd = 0; // of the file itself; its trailer follows dataEnd
    uint64_t mark = 0;              // tells its version from others (kMarked)
    uint64_t newDataEnd = 0, newSize = 0;
    uint64_t stamp = 0;             // added to the file's time, so what is cached for other pieces isn't used
    std::vector<Piece> pieces;      // by place
    bool whole = false;             // a loose file put together from its pieces, some of them ranges of base: dataEnd is 0
};

struct Source
{
    std::wstring file;
    HANDLE handle = nullptr;
    uint64_t size = 0, time = 0;
};

std::vector<Archive>* g_archives;
std::vector<Source>* g_sources;

// The archive (its number from 1) each handle is open on, by handle / 4.
constexpr size_t kHandles = 1 << 20;
uint8_t g_open[kHandles];

using ReadFn = NTSTATUS(NTAPI*)(HANDLE, HANDLE, PVOID, PVOID, PIO_STATUS_BLOCK, PVOID, ULONG, PLARGE_INTEGER, PULONG);
using CloseFn = NTSTATUS(NTAPI*)(HANDLE);
using InformationFn = NTSTATUS(NTAPI*)(HANDLE, PIO_STATUS_BLOCK, PVOID, ULONG, ULONG);
using QueueApcFn = NTSTATUS(NTAPI*)(HANDLE, PVOID, PVOID, PVOID, PVOID);
ReadFn g_read;
CloseFn g_close;
InformationFn g_query;
InformationFn g_set;    // not hooked
QueueApcFn g_queueApc;  // not hooked
decltype(&ReOpenFile) g_reopen;

constexpr ULONG kPositionInformation = 14;

uint8_t* Slot(HANDLE handle)
{
    auto index = reinterpret_cast<uintptr_t>(handle) >> 2;
    return index < kHandles ? &g_open[index] : nullptr;
}

const Archive* Followed(HANDLE handle)
{
    uint8_t* slot = Slot(handle);
    uint8_t number = slot ? std::atomic_ref(*slot).load(std::memory_order_acquire) : 0;
    return number ? &(*g_archives)[number - 1] : nullptr;
}

void Follow(HANDLE handle, const Archive* archive)
{
    if (uint8_t* slot = Slot(handle))
        std::atomic_ref(*slot).store(static_cast<uint8_t>(archive - g_archives->data() + 1), std::memory_order_release);
    else
        ModsLogLine(L"Direct data: handle %p of %s is out of range; its mods' data can't be read", handle, archive->name.c_str());
}

// Reads all of a range from one of our own handles. They are overlapped, so threads don't wait for each other's reads.
NTSTATUS ReadFrom(HANDLE file, uint64_t offset, uint8_t* buffer, ULONG length, HANDLE event)
{
    while (length)
    {
        IO_STATUS_BLOCK io{};
        LARGE_INTEGER at;
        at.QuadPart = static_cast<LONGLONG>(offset);
        NTSTATUS status = g_read(file, event, nullptr, nullptr, &io, buffer, length, &at, nullptr);
        if (status == kPending)
        {
            WaitForSingleObject(event, INFINITE);
            status = io.Status;
        }
        if (status < 0)
            return status;
        if (io.Information == 0)
            return kEndOfFile;
        offset += io.Information;
        buffer += io.Information;
        length -= static_cast<ULONG>(io.Information);
    }
    return kSuccess;
}

NTSTATUS ReadJoined(const Archive& archive, uint64_t offset, uint8_t* buffer, ULONG length, HANDLE event)
{
    while (length)
    {
        HANDLE file = archive.base;
        uint64_t from = offset, until;
        if (offset < archive.dataEnd)
            until = archive.dataEnd;
        else if (offset >= archive.newDataEnd)
        {
            from = offset - archive.newDataEnd + archive.dataEnd;
            until = archive.newSize;
        }
        else
        {
            auto next = std::upper_bound(archive.pieces.begin(), archive.pieces.end(), offset,
                [](uint64_t at, const Piece& piece) { return at < piece.place; });
            until = next == archive.pieces.end() ? archive.newDataEnd : next->place;
            file = nullptr;
            if (next != archive.pieces.begin())
            {
                const Piece& piece = *(next - 1);
                if (offset < piece.place + piece.length)
                {
                    file = piece.source;
                    from = piece.offset + (offset - piece.place);
                    until = piece.place + piece.length;
                }
            }
        }
        ULONG part = static_cast<ULONG>(std::min<uint64_t>(length, until - offset));
        if (file)
        {
            NTSTATUS status = ReadFrom(file, from, buffer, part, event);
            if (status < 0)
                return status;
        }
        else
            memset(buffer, 0, part);
        offset += part;
        buffer += part;
        length -= part;
    }
    return kSuccess;
}

NTSTATUS NTAPI ReadDetour(HANDLE file, HANDLE event, PVOID apc, PVOID context, PIO_STATUS_BLOCK io, PVOID buffer, ULONG length,
    PLARGE_INTEGER offset, PULONG key)
{
    const Archive* archive = Followed(file);
    if (!archive)
        return g_read(file, event, apc, context, io, buffer, length, offset, key);

    bool usesPosition = !offset || (offset->HighPart == -1 && offset->LowPart == 0xFFFFFFFE);
    if (!usesPosition && static_cast<uint64_t>(offset->QuadPart) + length <= archive->dataEnd)
        return g_read(file, event, apc, context, io, buffer, length, offset, key);
    LARGE_INTEGER position{};
    IO_STATUS_BLOCK ignored{};
    // Only a handle opened for synchronous reads has a position; an overlapped one gives an error or 0 here.
    bool hasPosition = g_query(file, &ignored, &position, sizeof(position), kPositionInformation) >= 0;
    uint64_t at = static_cast<uint64_t>(usesPosition ? position.QuadPart : offset->QuadPart);
    if (at + length <= archive->dataEnd)
        return g_read(file, event, apc, context, io, buffer, length, offset, key);

    ULONG count = at >= archive->newSize ? 0 : static_cast<ULONG>(std::min<uint64_t>(length, archive->newSize - at));
    if (event)
        ResetEvent(event);
    NTSTATUS status = length && !count ? kEndOfFile : kSuccess;
    if (count)
    {
        HANDLE wait = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        status = wait ? ReadJoined(*archive, at, static_cast<uint8_t*>(buffer), count, wait) : kNoResources;
        if (wait)
            g_close(wait);
    }
    if (status < 0)
        return status;
    if (hasPosition)
    {
        position.QuadPart = static_cast<LONGLONG>(at + count);
        g_set(file, &ignored, &position, sizeof(position), kPositionInformation);
    }
    io->Status = kSuccess;
    io->Information = count;
    if (event)
        SetEvent(event);
    if (apc)
        g_queueApc(GetCurrentThread(), apc, context, io, nullptr);
    return kSuccess;
}

NTSTATUS NTAPI CloseDetour(HANDLE handle)
{
    // Before the close: right after it, another thread may get the same handle for another file.
    if (uint8_t* slot = Slot(handle); slot && std::atomic_ref(*slot).load(std::memory_order_relaxed))
        std::atomic_ref(*slot).store(0, std::memory_order_release);
    return g_close(handle);
}

HANDLE WINAPI ReopenDetour(HANDLE original, DWORD access, DWORD share, DWORD flags)
{
    HANDLE handle = g_reopen(original, access, share, flags);
    if (handle != INVALID_HANDLE_VALUE)
        if (const Archive* archive = Followed(original))
        {
            DWORD error = GetLastError();
            Follow(handle, archive);
            SetLastError(error);
        }
    return handle;
}

uint64_t RoundedSize(const Archive& archive)
{
    return (archive.newSize + 0xFFF) & ~0xFFFull;
}

// Where each kind of file information keeps what changes; -1 where it has none.
struct Fields
{
    ULONG kind;
    int writeTime, allocation, size;
};
constexpr Fields kFields[] = {
    {4, 16, -1, -1},   // FileBasicInformation
    {5, -1, 0, 8},     // FileStandardInformation
    {18, 16, 40, 48},  // FileAllInformation
    {34, 16, 32, 40},  // FileNetworkOpenInformation
    {68, 24, 40, 48},  // FileStatInformation
    {70, 24, 40, 48},  // FileStatLxInformation
    {77, 24, 40, 48},  // FileStatBasicInformation
};

NTSTATUS NTAPI QueryDetour(HANDLE file, PIO_STATUS_BLOCK io, PVOID information, ULONG length, ULONG kind)
{
    NTSTATUS status = g_query(file, io, information, length, kind);
    // FileAllInformation without room for the name gives an "overflow" with everything else filled in.
    if (status != kSuccess && status != kBufferOverflow)
        return status;
    const Archive* archive = Followed(file);
    if (!archive)
        return status;
    for (const Fields& fields : kFields)
    {
        if (fields.kind != kind)
            continue;
        auto put = [&](int at, uint64_t value, bool add)
        {
            if (at < 0 || static_cast<ULONG>(at) + 8 > length)
                return;
            auto* field = static_cast<uint8_t*>(information) + at;
            uint64_t old;
            memcpy(&old, field, 8);
            value += add ? old : 0;
            memcpy(field, &value, 8);
        };
        put(fields.writeTime, archive->stamp, true);
        put(fields.allocation, RoundedSize(*archive), false);
        put(fields.size, archive->newSize, false);
    }
    return status;
}

const Archive* Find(const wchar_t* relative)
{
    for (const Archive& archive : *g_archives)
        if (_wcsicmp(archive.name.c_str(), relative) == 0)
            return &archive;
    return nullptr;
}

void Opened(HANDLE handle, const wchar_t* relative)
{
    if (const Archive* archive = Find(relative))
        Follow(handle, archive);
}

void Described(const wchar_t* relative, WIN32_FILE_ATTRIBUTE_DATA* data)
{
    const Archive* archive = Find(relative);
    if (!archive)
        return;
    data->nFileSizeHigh = static_cast<DWORD>(archive->newSize >> 32);
    data->nFileSizeLow = static_cast<DWORD>(archive->newSize);
    ULARGE_INTEGER time{ { data->ftLastWriteTime.dwLowDateTime, data->ftLastWriteTime.dwHighDateTime } };
    time.QuadPart += archive->stamp;
    data->ftLastWriteTime = { time.LowPart, time.HighPart };
}

std::vector<std::string> Split(const std::string& line)
{
    std::vector<std::string> fields;
    for (size_t start = 0; start < line.size();)
    {
        size_t space = line.find(' ', start);
        if (space == std::string::npos)
            space = line.size();
        if (space != start)
            fields.push_back(line.substr(start, space - start));
        start = space + 1;
    }
    return fields;
}

bool Number(const std::string& text, uint64_t& value)
{
    char* end = nullptr;
    value = _strtoui64(text.c_str(), &end, 16);
    return !text.empty() && isxdigit(static_cast<unsigned char>(text[0])) && *end == 0;
}

// A plain relative path as the manifests give it, in lower case with backslashes; empty when it isn't one.
std::wstring Relative(const std::string& text)
{
    wchar_t wide[512];
    if (!MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, text.c_str(), -1, wide, ARRAYSIZE(wide)))
        return {};
    std::wstring path = wide;
    for (wchar_t& c : path)
        c = c == L'/' ? L'\\' : static_cast<wchar_t>(std::towlower(c));
    if (path.empty() || path[0] == L'\\' || path.find(L':') != std::wstring::npos || (L"\\" + path + L"\\").find(L"\\..\\") != std::wstring::npos)
        return {};
    return path;
}

// FNV-1a.
uint64_t Hash(const void* data, size_t size, uint64_t hash = 0xCBF29CE484222325)
{
    for (auto* byte = static_cast<const uint8_t*>(data); size--; byte++)
        hash = (hash ^ *byte) * 0x100000001B3;
    return hash;
}

HANDLE OpenOverlapped(const std::wstring& path, uint64_t& size, uint64_t& time)
{
    HANDLE file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, nullptr);
    if (file == INVALID_HANDLE_VALUE)
        return nullptr;
    LARGE_INTEGER length{};
    FILETIME written{};
    if (!GetFileSizeEx(file, &length) || !GetFileTime(file, nullptr, nullptr, &written))
    {
        CloseHandle(file);
        return nullptr;
    }
    size = static_cast<uint64_t>(length.QuadPart);
    time = static_cast<uint64_t>(written.dwHighDateTime) << 32 | written.dwLowDateTime;
    return file;
}

const Source* OpenSource(const std::wstring& own, const std::wstring& file)
{
    for (const Source& source : *g_sources)
        if (source.file == file)
            return source.handle ? &source : nullptr;
    Source source{ file };
    source.handle = OpenOverlapped(own + file, source.size, source.time);
    g_sources->push_back(source);
    return source.handle ? &g_sources->back() : nullptr;
}

// The first bytes of a file that OpenOverlapped opened; none when it can't give that many.
std::vector<uint8_t> ReadStart(HANDLE file, uint64_t length)
{
    std::vector<uint8_t> bytes(static_cast<size_t>(length));
    OVERLAPPED at{};
    at.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    DWORD read = 0;
    bool ok = at.hEvent && (ReadFile(file, bytes.data(), static_cast<DWORD>(length), nullptr, &at) || GetLastError() == ERROR_IO_PENDING)
        && GetOverlappedResult(file, &at, &read, TRUE) && read == length;
    if (at.hEvent)
        CloseHandle(at.hEvent);
    if (!ok)
        bytes.clear();
    return bytes;
}

// The bytes at the start of an archive that make its mark (Rpf9Overlay.MarkOf): the header and the signed start of the
// table, which no two versions of an archive share.
constexpr DWORD kMarked = 0x1B0;

Archive* OpenArchive(const std::wstring& game, const std::wstring& name)
{
    for (Archive& archive : *g_archives)
        if (archive.name == name)
            return &archive;
    if (g_archives->size() >= 255)
        return nullptr;
    Archive archive;
    archive.name = name;
    uint64_t time = 0;
    archive.base = OpenOverlapped(game + L"\\" + name, archive.size, time);
    if (!archive.base)
        return nullptr;
    std::vector<uint8_t> start = ReadStart(archive.base, kMarked);
    auto* header = reinterpret_cast<const uint32_t*>(start.data());
    if (start.empty() || header[0] != kRpf9 || header[3] > archive.size)
    {
        CloseHandle(archive.base);
        return nullptr;
    }
    archive.dataEnd = archive.size - header[3];
    archive.mark = Hash(start.data(), start.size());
    g_archives->push_back(std::move(archive));
    return &g_archives->back();
}

struct Manifest
{
    const std::wstring &game, &own, &path;
    bool isMod = true;                                          // not the files the user changed (Gta6ModsEdits)
    std::vector<std::wstring> archives;                         // those it names the version of
    std::vector<std::pair<std::wstring, Piece>> planned;        // what it adds, once all of it can be used
};

enum class Outcome
{
    Good,
    Bad,        // not a line this plugin knows
    LeftOut,    // the manifest can't be used, and the user knows why
};

Outcome LeftOut(const Manifest& manifest, const wchar_t* reason, const std::wstring& file)
{
    wchar_t text[1024];
    _snwprintf_s(text, _TRUNCATE, reason, file.c_str());
    StatusProblem(manifest.isMod ? L"%s, so the mod is left out (%s). Install the mod again."
        : L"%s, so the files you changed are left out (%s). In OpenSix, Tools > Changed GTA VI files puts them in again.", text, manifest.path.c_str());
    return Outcome::LeftOut;
}

// archive <archive> <size> <mark>
Outcome ReadArchive(Manifest& manifest, const std::vector<std::string>& fields)
{
    uint64_t size = 0, mark = 0;
    std::wstring name = fields.size() == 4 ? Relative(fields[1]) : std::wstring();
    if (name.empty() || !Number(fields[2], size) || !Number(fields[3], mark))
        return Outcome::Bad;
    const Archive* archive = OpenArchive(manifest.game, name);
    if (!archive)
        return LeftOut(manifest, L"The game's %s can't be read", name);
    if (archive->size != size || archive->mark != mark)
        return LeftOut(manifest, L"The game's %s is another version now (a game update?)", name);
    manifest.archives.push_back(name);
    return Outcome::Good;
}

// source <file> <size>
Outcome ReadSource(Manifest& manifest, const std::vector<std::string>& fields)
{
    uint64_t size = 0;
    std::wstring file = fields.size() == 3 ? Relative(fields[1]) : std::wstring();
    if (file.empty() || !Number(fields[2], size))
        return Outcome::Bad;
    const Source* source = OpenSource(manifest.own, file);
    if (!source)
        return LeftOut(manifest, L"%s is missing or can't be opened", manifest.own + file);
    return source->size == size ? Outcome::Good : LeftOut(manifest, L"%s is not the file that was installed", manifest.own + file);
}

// data <archive> <place> <length> <file> <offset>
Outcome ReadData(Manifest& manifest, const std::vector<std::string>& fields)
{
    Piece piece;
    std::wstring name = fields.size() == 6 ? Relative(fields[1]) : std::wstring(), file = fields.size() == 6 ? Relative(fields[4]) : std::wstring();
    if (std::find(manifest.archives.begin(), manifest.archives.end(), name) == manifest.archives.end() || file.empty()
        || !Number(fields[2], piece.place) || !Number(fields[3], piece.length) || !Number(fields[5], piece.offset)
        || piece.length == 0 || piece.place >> 48 || piece.length >> 40 || piece.offset >> 48)
        return Outcome::Bad;
    const Archive* archive = OpenArchive(manifest.game, name);
    if (piece.place < archive->dataEnd)
        return Outcome::Bad;
    uint64_t end = archive->dataEnd;
    piece.source = archive->base;
    if (file != L"-")
    {
        const Source* source = OpenSource(manifest.own, file);
        if (!source)
            return LeftOut(manifest, L"%s is missing or can't be opened", manifest.own + file);
        end = source->size;
        piece.source = source->handle;
    }
    if (piece.offset + piece.length > end)
        return LeftOut(manifest, L"%s is not the file that was installed", file == L"-" ? name : manifest.own + file);
    bool shared = false, taken = false;
    auto compare = [&](const Piece& other)
    {
        // Mods may share a piece, such as the same texture.
        if (piece.place == other.place && piece.length == other.length && piece.offset == other.offset && piece.source == other.source)
            shared = true;
        else if (piece.place < other.place + other.length && other.place < piece.place + piece.length)
            taken = true;
    };
    for (const Piece& other : archive->pieces)
        compare(other);
    for (const auto& [otherName, other] : manifest.planned)
        if (otherName == name)
            compare(other);
    if (taken)
        return LeftOut(manifest, L"Its place in %s is taken by another mod's data", name);
    if (!shared)
        manifest.planned.emplace_back(name, piece);
    return Outcome::Good;
}

// Adds one manifest's data to the archives; false, with none of it added, when it can't all be used.
bool Load(const std::wstring& game, const std::wstring& own, const std::wstring& path, bool& hasData)
{
    Manifest manifest{ game, own, path };
    for (const ManifestLine& line : ReadManifest(path))
    {
        auto starts = [&](const char* word) { return line.text.rfind(word, 0) == 0; };
        if (line.text == "# owner edits" || line.text == "# owner legacy")
            manifest.isMod = false;
        auto read = starts("archive ") ? &ReadArchive : starts("source ") ? &ReadSource : starts("data ") ? &ReadData : nullptr;
        if (!read)
            continue;
        hasData = true;
        Outcome outcome = read(manifest, Split(line.text));
        if (outcome == Outcome::Good)
            continue;
        if (outcome == Outcome::Bad)
            ReportBadLine(L"Direct data", path, line);
        return false;
    }
    for (const auto& [name, piece] : manifest.planned)
        OpenArchive(game, name)->pieces.push_back(piece);
    return true;
}

bool ReadPart(const std::wstring& own, const std::vector<std::string>& fields, Archive& file)
{
    Piece piece;
    if (fields.size() != 4 || !Number(fields[2], piece.offset) || !Number(fields[3], piece.length) || piece.length == 0
        || piece.length >> 40 || piece.offset >> 48)
        return false;
    uint64_t size = file.size;
    piece.source = file.base;
    if (fields[1] != "-")
    {
        const Source* source = OpenSource(own, L"textures\\" + Relative(fields[1]));
        if (!source)
            return false;
        size = source->size;
        piece.source = source->handle;
    }
    if (piece.offset + piece.length > size)
        return false;
    piece.place = file.pieces.empty() ? 0 : file.pieces.back().place + file.pieces.back().length;
    file.pieces.push_back(piece);
    return true;
}

// The mark of a texture database (Gta6LooseFile.MarkOf): the hash of its header and the table of its blocks, which says
// where each lies and how far it is filled.
uint64_t MarkOfTextures(const Archive& file)
{
    constexpr uint64_t kHeader = 16, kRow = 8, kMost = 1 << 24;
    std::vector<uint8_t> start = ReadStart(file.base, kHeader);
    if (start.empty())
        return 0;
    uint64_t table = reinterpret_cast<const uint32_t*>(start.data())[1] * kRow;
    start = ReadStart(file.base, (std::min)({ kHeader + table, file.size, kMost }));
    return Hash(start.data(), start.size());
}

// The loose files (texture databases) mods change without a copy. One that can't be used is the game's own as it is.
void LoadLooseFiles(const std::wstring& game, const std::wstring& own)
{
    std::wstring list = own + L"textures.txt";
    Archive file;
    bool usable = false;
    auto finish = [&]
    {
        if (usable && !file.pieces.empty() && g_archives->size() < 255)
            g_archives->push_back(std::move(file));
        else if (file.base)
            CloseHandle(file.base);
        file = {};
    };
    for (const ManifestLine& line : ReadManifest(list))
    {
        auto fields = Split(line.text);
        if (fields.empty() || fields[0][0] == '#')
            continue;
        if (fields[0] == "part")
        {
            if (!usable || ReadPart(own, fields, file))
                continue;
            usable = false;
            StatusProblem(L"The textures changed in %s can't be read, so the game's own are used. Put them in again in OpenSix.", file.name.c_str());
            continue;
        }
        finish();
        uint64_t size = 0, mark = 0, time = 0;
        file.name = fields.size() == 4 && fields[0] == "file" ? Relative(fields[1]) : std::wstring();
        usable = !file.name.empty() && Number(fields[2], size) && Number(fields[3], mark);
        if (!usable)
        {
            ReportBadLine(L"Direct data", list, line);
            continue;
        }
        file.whole = true;
        if (GetFileAttributesW((game + L"\\mods\\" + file.name).c_str()) != INVALID_FILE_ATTRIBUTES)
        {
            ModsLogLine(L"Direct data: the copy of %s in the mods folder is used", file.name.c_str());
            usable = false;
            continue;
        }
        file.base = OpenOverlapped(game + L"\\" + file.name, file.size, time);
        usable = file.base && file.size == size && MarkOfTextures(file) == mark;
        if (!usable)
            StatusProblem(L"The game's %s is another version now (a game update?), so the textures changed in it are left out. Put them in again in OpenSix.",
                file.name.c_str());
    }
    finish();
}

void Finish(Archive& archive)
{
    std::sort(archive.pieces.begin(), archive.pieces.end(), [](const Piece& a, const Piece& b) { return a.place < b.place; });
    uint64_t last = archive.pieces.back().place + archive.pieces.back().length;
    archive.newDataEnd = archive.whole ? last : (last + 15) & ~15ull;
    archive.newSize = archive.newDataEnd + (archive.whole ? 0 : archive.size - archive.dataEnd);
    uint64_t hash = Hash(&archive.size, sizeof(archive.size));
    for (const Piece& piece : archive.pieces)
    {
        uint64_t values[] = { piece.place, piece.length, piece.offset, 0, 0 };
        for (const Source& source : *g_sources)
            if (source.handle == piece.source)
            {
                values[3] = source.size;
                values[4] = source.time;
            }
        hash = Hash(values, sizeof(values), hash);
    }
    archive.stamp = 1 + (hash ^ hash >> 32) % 0x3FFFFFFF;   // under two minutes, in 100 ns
}

template <typename T>
bool Hook(const wchar_t* module, const char* name, T detour, T* original)
{
    MH_STATUS status = MH_CreateHookApi(module, name, reinterpret_cast<LPVOID>(detour), reinterpret_cast<LPVOID*>(original));
    if (status != MH_OK)
        ModsLogLine(L"Direct data: unable to hook %S (%S)", name, MH_StatusToString(status));
    return status == MH_OK;
}

bool InstallHooks()
{
    HMODULE ntdll = GetModuleHandleW(L"ntdll");
    g_set = reinterpret_cast<InformationFn>(GetProcAddress(ntdll, "NtSetInformationFile"));
    g_queueApc = reinterpret_cast<QueueApcFn>(GetProcAddress(ntdll, "NtQueueApcThread"));
    if (!g_set || !g_queueApc)
        return false;
    return Hook(L"ntdll", "NtReadFile", &ReadDetour, &g_read) && Hook(L"ntdll", "NtClose", &CloseDetour, &g_close)
        && Hook(L"ntdll", "NtQueryInformationFile", &QueryDetour, &g_query) && Hook(L"kernelbase", "ReOpenFile", &ReopenDetour, &g_reopen)
        && MH_EnableHook(MH_ALL_HOOKS) == MH_OK;
}
} // namespace

std::vector<std::wstring> StartOverlayFiles(const std::wstring& game, const std::vector<std::wstring>& manifests)
{
    g_archives = new std::vector<Archive>();
    g_sources = new std::vector<Source>();
    std::wstring own = game + L"\\mods\\opensix\\";
    std::vector<std::wstring> usable, plain;
    for (const std::wstring& manifest : manifests)
    {
        bool hasData = false;
        if (!Load(game, own, manifest, hasData))
        {
            ModsLogLine(L"Direct data: %s is left out", manifest.c_str());
            continue;
        }
        usable.push_back(manifest);
        if (!hasData)
            plain.push_back(manifest);
    }
    LoadLooseFiles(game, own);
    for (size_t i = g_archives->size(); i-- > 0;)
        if ((*g_archives)[i].pieces.empty())
        {
            CloseHandle((*g_archives)[i].base);
            g_archives->erase(g_archives->begin() + i);
        }
    if (g_archives->empty())
        return usable;
    for (Archive& archive : *g_archives)
    {
        Finish(archive);
        ModsLogLine(archive.whole ? L"Direct data: %s is put together from %zu part(s), %lld bytes longer"
            : L"Direct data: %s has %zu piece(s) of changed data, %lld bytes longer", archive.name.c_str(), archive.pieces.size(),
            static_cast<long long>(archive.newSize - archive.size));
    }
    if (!InstallHooks())
    {
        StatusProblem(L"The plugin could not hook the game's file reads, so mods read from their packages and your changes to the game's files are left out.");
        return plain;
    }
    SetModsFileSinks(&Opened, &Described);
    return usable;
}
