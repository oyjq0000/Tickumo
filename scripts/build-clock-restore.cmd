@echo off
setlocal
set "vswhere=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
for /f "usebackq tokens=*" %%i in (`"%vswhere%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "vsroot=%%i"
if not defined vsroot (
    echo Install Visual Studio Build Tools with MSVC x64 and Windows SDK.
    exit /b 1
)
call "%vsroot%\VC\Auxiliary\Build\vcvars64.bat" >nul
if errorlevel 1 exit /b 1
cl /nologo /utf-8 /O1 /W4 /WX /MT /guard:cf /DUNICODE /D_UNICODE ^
    /Fo"%~1\TickumoClockRestore.obj" /Fe"%~1\TickumoClockRestore.exe" ^
    "%~dp0..\windows\Taskbar\TickumoClockRestore.c" user32.lib delayimp.lib ^
    /link /DELAYLOAD:user32.dll /SUBSYSTEM:WINDOWS /DYNAMICBASE /NXCOMPAT /guard:cf
exit /b %errorlevel%
