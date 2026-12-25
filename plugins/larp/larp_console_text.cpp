#include "larp_console_text.h"

#include <algorithm>
#include <cwctype>
#include <utility>

namespace
{
struct NamedKey
{
    const wchar_t* name;
    UINT vk;
};

constexpr NamedKey kNamedKeys[] = {
    {L"TILDE", VK_OEM_3}, {L"INSERT", VK_INSERT}, {L"DELETE", VK_DELETE}, {L"HOME", VK_HOME}, {L"END", VK_END},
    {L"PAGEUP", VK_PRIOR}, {L"PAGEDOWN", VK_NEXT}, {L"UP", VK_UP}, {L"DOWN", VK_DOWN}, {L"LEFT", VK_LEFT},
    {L"RIGHT", VK_RIGHT}, {L"PAUSE", VK_PAUSE}, {L"SCROLLLOCK", VK_SCROLL}, {L"MULTIPLY", VK_MULTIPLY}, {L"ADD", VK_ADD},
    {L"SUBTRACT", VK_SUBTRACT}, {L"DIVIDE", VK_DIVIDE}, {L"DECIMAL", VK_DECIMAL},
};

std::wstring Trim(std::wstring_view text)
{
    size_t start = text.find_first_not_of(L" \t\r\n");
    if (start == std::wstring_view::npos)
        return {};
    size_t end = text.find_last_not_of(L" \t\r\n");
    return std::wstring(text.substr(start, end - start + 1));
}
} // namespace

std::vector<std::wstring> SplitCommands(std::wstring_view line)
{
    std::vector<std::wstring> commands;
    std::wstring current;
    bool quoted = false;
    for (wchar_t c : line)
    {
        if (c == L'"')
            quoted = !quoted;
        if (c == L';' && !quoted)
        {
            if (std::wstring command = Trim(current); !command.empty())
                commands.push_back(command);
            current.clear();
        }
        else
            current += c;
    }
    if (std::wstring command = Trim(current); !command.empty())
        commands.push_back(command);
    return commands;
}

std::vector<std::wstring> SplitLines(std::wstring_view text)
{
    std::vector<std::wstring> lines;
    while (!text.empty())
    {
        size_t end = std::min(text.find(L'\n'), text.size());
        std::wstring_view line = text.substr(0, end);
        lines.emplace_back(line.substr(0, line.size() - line.ends_with(L'\r')));
        text.remove_prefix(std::min(end + 1, text.size()));
    }
    return lines;
}

std::vector<std::wstring> SplitWords(std::wstring_view command)
{
    std::vector<std::wstring> words;
    std::wstring current;
    bool quoted = false, inWord = false;
    for (wchar_t c : command)
    {
        if (c == L'"')
        {
            quoted = !quoted;
            inWord = true;
        }
        else if ((c == L' ' || c == L'\t') && !quoted)
        {
            if (inWord)
                words.push_back(current);
            current.clear();
            inWord = false;
        }
        else
        {
            current += c;
            inWord = true;
        }
    }
    if (inWord)
        words.push_back(current);
    return words;
}

std::wstring QuoteWord(const std::wstring& word)
{
    if (!word.empty() && word.find_first_of(L" \t;\"") == std::wstring::npos)
        return word;
    std::wstring quoted = L"\"";
    for (wchar_t c : word)
        if (c != L'"')
            quoted += c;
    return quoted + L"\"";
}

UINT KeyFromName(std::wstring_view name)
{
    std::wstring upper = Trim(name);
    std::transform(upper.begin(), upper.end(), upper.begin(), [](wchar_t c) { return static_cast<wchar_t>(std::towupper(c)); });
    if (upper.size() == 1 && ((upper[0] >= L'A' && upper[0] <= L'Z') || (upper[0] >= L'0' && upper[0] <= L'9')))
        return upper[0];
    if (upper.size() >= 2 && upper.size() <= 3 && upper[0] == L'F' && std::all_of(upper.begin() + 1, upper.end(), iswdigit))
    {
        int number = std::stoi(upper.substr(1));
        if (number >= 1 && number <= 24)
            return VK_F1 + number - 1;
    }
    if (upper.size() == 7 && upper.compare(0, 6, L"NUMPAD") == 0 && iswdigit(upper[6]))
        return VK_NUMPAD0 + (upper[6] - L'0');
    for (const NamedKey& key : kNamedKeys)
        if (upper == key.name)
            return key.vk;
    return 0;
}

std::wstring KeyName(UINT vk)
{
    if ((vk >= 'A' && vk <= 'Z') || (vk >= '0' && vk <= '9'))
        return std::wstring(1, static_cast<wchar_t>(vk));
    if (vk >= VK_F1 && vk <= VK_F24)
        return L"F" + std::to_wstring(vk - VK_F1 + 1);
    if (vk >= VK_NUMPAD0 && vk <= VK_NUMPAD9)
        return L"NUMPAD" + std::to_wstring(vk - VK_NUMPAD0);
    for (const NamedKey& key : kNamedKeys)
        if (vk == key.vk)
            return key.name;
    return {};
}

UINT ConsoleKeyFromSettings(std::string_view utf8)
{
    std::wstring text = FromUtf8(utf8);
    if (!text.empty() && text[0] == 0xFEFF)
        text.erase(0, 1);
    UINT key = 0;
    for (const std::wstring& written : SplitLines(text))
    {
        std::wstring line = Trim(written);
        size_t equals = line.find(L'=');
        if (line.empty() || line[0] == L';' || line[0] == L'#' || equals == std::wstring::npos || !SameText(Trim(line.substr(0, equals)), L"key"))
            continue;
        key = KeyFromName(line.substr(equals + 1));
    }
    return key;
}

std::vector<std::wstring> Matches(std::wstring_view typed, const std::vector<std::wstring>& candidates)
{
    std::wstring start = Lower(typed);
    // Each in small letters only once: there can be some ten thousand.
    std::vector<std::pair<std::wstring, const std::wstring*>> found;
    for (const std::wstring& candidate : candidates)
        if (std::wstring lower = Lower(candidate); lower.starts_with(start))
            found.emplace_back(std::move(lower), &candidate);
    std::sort(found.begin(), found.end());
    found.erase(std::unique(found.begin(), found.end(), [](const auto& a, const auto& b) { return a.first == b.first; }), found.end());
    std::vector<std::wstring> names;
    for (const auto& [lower, name] : found)
        names.push_back(*name);
    return names;
}

std::wstring CommonStart(const std::vector<std::wstring>& words)
{
    if (words.empty())
        return {};
    size_t length = words[0].size();
    for (const std::wstring& word : words)
    {
        size_t same = 0;
        while (same < length && same < word.size() && std::towlower(word[same]) == std::towlower(words[0][same]))
            same++;
        length = same;
    }
    return words[0].substr(0, length);
}

bool ParseFloat(const std::wstring& word, float& value)
{
    wchar_t* end = nullptr;
    value = wcstof(word.c_str(), &end);
    return end != word.c_str() && *end == 0;
}

bool ParseBits(const std::wstring& word, uint64_t& value)
{
    wchar_t* end = nullptr;
    value = wcstoull(word.c_str(), &end, 0);
    return !word.empty() && std::iswdigit(word[0]) && *end == 0;
}

std::wstring Lower(std::wstring_view text)
{
    std::wstring lower(text);
    std::transform(lower.begin(), lower.end(), lower.begin(), [](wchar_t c) { return static_cast<wchar_t>(std::towlower(c)); });
    return lower;
}

bool SameText(std::wstring_view a, std::wstring_view b)
{
    return a.size() == b.size() && Lower(a) == Lower(b);
}

std::wstring FromUtf8(std::string_view text)
{
    if (text.empty())
        return {};
    int length = MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), nullptr, 0);
    std::wstring wide(static_cast<size_t>(length), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), wide.data(), length);
    return wide;
}

std::string ToUtf8(std::wstring_view text)
{
    if (text.empty())
        return {};
    int length = WideCharToMultiByte(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), nullptr, 0, nullptr, nullptr);
    std::string narrow(static_cast<size_t>(length), '\0');
    WideCharToMultiByte(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), narrow.data(), length, nullptr, nullptr);
    return narrow;
}
