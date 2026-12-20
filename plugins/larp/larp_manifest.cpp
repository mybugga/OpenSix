#include "larp_manifest.h"

#include <windows.h>

#include "../opensix_asi/mods_redirect.h"
#include "larp_status.h"

#include <algorithm>

namespace
{
// Files whose bad lines were already shown to the user (manifests load from DllMain, one thread).
std::vector<std::wstring>* g_reported;
} // namespace

std::vector<ManifestLine> ReadManifest(const std::wstring& path)
{
    std::vector<ManifestLine> lines;
    HANDLE file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr);
    if (file == INVALID_HANDLE_VALUE)
        return lines;
    LARGE_INTEGER size{};
    GetFileSizeEx(file, &size);
    std::string text(static_cast<size_t>(size.QuadPart), '\0');
    DWORD read = 0;
    ReadFile(file, text.data(), static_cast<DWORD>(text.size()), &read, nullptr);
    CloseHandle(file);
    text.resize(read);
    if (text.size() >= 2 && (text.compare(0, 2, "\xFF\xFE") == 0 || text.compare(0, 2, "\xFE\xFF") == 0))
    {
        StatusProblem(L"%s is saved as UTF-16 (\"Unicode\"), which the plugin can't read, so it was ignored. Save it as UTF-8.",
            path.c_str());
        return lines;
    }
    size_t at = text.compare(0, 3, "\xEF\xBB\xBF") == 0 ? 3 : 0;
    for (int number = 1; at < text.size(); number++)
    {
        size_t end = text.find('\n', at);
        std::string line = text.substr(at, end == std::string::npos ? std::string::npos : end - at);
        at = end == std::string::npos ? text.size() : end + 1;
        if (!line.empty() && line.back() == '\r')
            line.pop_back();
        size_t start = line.find_first_not_of(" \t");
        lines.push_back({ number, start == std::string::npos ? std::string() : line.substr(start) });
    }
    return lines;
}

void ReportBadLine(const wchar_t* what, const std::wstring& path, const ManifestLine& line)
{
    ModsLogLine(L"%s: line %d of %s is not valid and was skipped: %.200S", what, line.number, path.c_str(), line.text.c_str());
    if (!g_reported)
        g_reported = new std::vector<std::wstring>();
    if (std::find(g_reported->begin(), g_reported->end(), path) != g_reported->end())
        return;
    g_reported->push_back(path);
    StatusProblem(L"Line %d of %s is not valid, so the plugin skipped it (the log lists any others). Reinstall the mod "
        L"that wrote it, or fix the line.", line.number, path.c_str());
}
