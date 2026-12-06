#pragma once

#define OPENSIX_WIDEN2(x) L##x
#define OPENSIX_WIDEN(x) OPENSIX_WIDEN2(x)
// File name of the system DLL this build stands in for, e.g. L"version.dll".
#define PROXY_FILE_NAME_W OPENSIX_WIDEN(PROXY_FILE_NAME)

// Hooks the game's start-up so the plugins load once its code runs. Called from DllMain.
void AsiLoaderAttach();
