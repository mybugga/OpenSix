#include "larp_image.h"

#include <psapi.h>

#include <cwchar>

std::wstring ModuleName(HMODULE module)
{
    wchar_t path[MAX_PATH * 2];
    DWORD length = GetModuleFileNameW(module, path, ARRAYSIZE(path));
    if (length == 0 || length >= ARRAYSIZE(path))
        return {};
    std::wstring full(path, length);
    size_t slash = full.find_last_of(L"\\/");
    return slash == std::wstring::npos ? full : full.substr(slash + 1);
}

HMODULE FindModule(const std::function<bool(HMODULE module, const std::wstring& name)>& match)
{
    HMODULE modules[1024];
    DWORD needed = 0;
    if (!EnumProcessModules(GetCurrentProcess(), modules, sizeof(modules), &needed))
        return nullptr;
    size_t count = needed / sizeof(HMODULE);
    if (count > ARRAYSIZE(modules))
        count = ARRAYSIZE(modules);
    for (size_t i = 0; i < count; i++)
        if (match(modules[i], ModuleName(modules[i])))
            return modules[i];
    return nullptr;
}

bool IsLarpImageName(const std::wstring& name)
{
    return _wcsnicmp(name.c_str(), L"larp-image-", 11) == 0;
}
