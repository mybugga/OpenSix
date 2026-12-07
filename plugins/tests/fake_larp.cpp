// Stand-in for larp.exe when testing the larp plugin (see run.ps1). Like larp it imports XINPUT1_4.dll, so the
// xinput1_4.dll beside it loads with it. It reads each path given on the command line through the Windows file
// functions and prints "<path> => <first line>" so the test can see which copy was opened, then checks that the
// controller functions still reach the system's xinput1_4.dll.
#include <windows.h>

#include <xinput.h>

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
    for (int i = 1; i < argc; i++)
    {
        HANDLE file = CreateFile2(argv[i], GENERIC_READ, FILE_SHARE_READ, OPEN_EXISTING, nullptr);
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
    // No pad is connected in the test, so the system's answer is "not connected".
    XINPUT_STATE state = {};
    DWORD result = XInputGetState(0, &state);
    wprintf(L"xinput => %s\n", result == ERROR_DEVICE_NOT_CONNECTED || result == ERROR_SUCCESS ? L"system" : L"broken");
    return 0;
}
