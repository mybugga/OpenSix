// Stand-in for GTA5.exe when testing the ASI loader and OpenSix.asi (see run.ps1). Like the game it imports
// VERSION.dll, DINPUT8.dll and GetSystemTimeAsFileTime; the C runtime's start-up calls the latter, which is when the
// loader loads the plugins. Then it reads each path given on the command line through the Windows file functions and
// prints "<path> => <first line>" so the test can see which copy was opened.
#include <windows.h>

#include <dinput.h>

#include <cstdio>
#include <string>

static std::string FirstLine(HANDLE file)
{
    char buffer[128] = {};
    DWORD read = 0;
    ReadFile(file, buffer, sizeof(buffer) - 1, &read, nullptr);
    std::string text(buffer, read);
    return text.substr(0, text.find_first_of("\r\n"));
}

int wmain(int argc, wchar_t** argv)
{
    // The game reads the time early on. (The C runtime would too, but Windows now sets the stack cookie itself,
    // so the runtime skips that call.)
    FILETIME now;
    GetSystemTimeAsFileTime(&now);

    // Keep both proxy imports in the executable, as the game has them.
    volatile auto keepVersion = &GetFileVersionInfoSizeW;
    volatile auto keepDinput = &DirectInput8Create;
    (void)keepVersion;
    (void)keepDinput;

    for (int i = 1; i < argc; i++)
    {
        HANDLE file = CreateFileW(argv[i], GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
        WIN32_FILE_ATTRIBUTE_DATA data = {};
        BOOL attributes = GetFileAttributesExW(argv[i], GetFileExInfoStandard, &data);
        if (file == INVALID_HANDLE_VALUE)
        {
            wprintf(L"%s => (not found)\n", argv[i]);
            continue;
        }
        std::string line = FirstLine(file);
        CloseHandle(file);
        wprintf(L"%s => %S [size %lu%s]\n", argv[i], line.c_str(), data.nFileSizeLow, attributes ? L"" : L", no attributes");
    }
    return 0;
}
