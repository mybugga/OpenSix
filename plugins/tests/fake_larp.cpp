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
    // With larp-image-test.dll beside it, maps that as larp maps the game image, a moment after start-up, then gives the
    // ASI loader time to load asi\test.asi.
    wchar_t image[MAX_PATH];
    DWORD length = GetModuleFileNameW(nullptr, image, ARRAYSIZE(image));
    wchar_t* slash = wcsrchr(image, L'\\');
    if (length && slash && wcscpy_s(slash + 1, ARRAYSIZE(image) - (slash + 1 - image), L"larp-image-test.dll") == 0 &&
        GetFileAttributesW(image) != INVALID_FILE_ATTRIBUTES)
    {
        Sleep(300);
        LoadLibraryW(image);
        for (int i = 0; i < 100 && !GetModuleHandleW(L"test.asi"); i++)
            Sleep(50);
    }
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
    // OPENSIX_TEST_WAIT_MS keeps it running a while, for what the plugins do on their own threads.
    wchar_t wait[16];
    DWORD waitLength = GetEnvironmentVariableW(L"OPENSIX_TEST_WAIT_MS", wait, ARRAYSIZE(wait));
    if (waitLength && waitLength < ARRAYSIZE(wait))
        Sleep(wcstoul(wait, nullptr, 10));
    if (auto who = reinterpret_cast<void (*)()>(GetProcAddress(GetModuleHandleW(L"test.asi"), "WhoAnswersForKeys")))
        who();
    HMODULE answers = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
        reinterpret_cast<LPCWSTR>(&GetAsyncKeyState), &answers);
    wprintf(L"larp keys => %s\n", answers == GetModuleHandleW(L"xinput1_4.dll") ? L"xinput1_4.dll" : L"the system");
    // No pad is connected in the test, so the system's answer is "not connected".
    XINPUT_STATE state = {};
    DWORD result = XInputGetState(0, &state);
    wprintf(L"xinput => %s\n", result == ERROR_DEVICE_NOT_CONNECTED || result == ERROR_SUCCESS ? L"system" : L"broken");
    auto consoleOpen = reinterpret_cast<int (*)()>(GetProcAddress(GetModuleHandleW(L"xinput1_4.dll"), "opensixConsoleOpen"));
    wprintf(L"console open => %d\n", consoleOpen ? consoleOpen() : -1);
    return 0;
}
