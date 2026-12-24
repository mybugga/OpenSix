@echo off
rem Builds MyScript.asi (main.cpp) with Visual Studio's C++ tools, no CMake needed. Copy it into the game's asi folder.
setlocal
cd /d "%~dp0"
where cl >nul 2>nul
if errorlevel 1 for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do call "%%i\VC\Auxiliary\Build\vcvarsall.bat" x64 >nul 2>nul
where cl >nul 2>nul
if errorlevel 1 (
    echo Visual Studio with "Desktop development with C++" is needed: https://visualstudio.microsoft.com/
    exit /b 1
)
cl /nologo /std:c++20 /O2 /MT /EHsc /W3 /LD /I..\inc main.cpp ..\lib\ScriptHookVI.lib /Fe:MyScript.asi /link /NOLOGO
if errorlevel 1 exit /b 1
del /q main.obj MyScript.exp MyScript.lib >nul 2>nul
echo Built MyScript.asi: copy it into the game's asi folder.
