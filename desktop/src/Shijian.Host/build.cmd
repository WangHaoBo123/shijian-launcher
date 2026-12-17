@echo off
setlocal
pushd "%~dp0"
set "out=%~f1"
set "extra="
if /i "%~2"=="test" set "extra=/DSHIJIAN_TEST"
if /i "%~2"=="smoke" set "extra=/DSHIJIAN_SMOKE"
if not exist "%out%" mkdir "%out%"
for /f "usebackq tokens=*" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VSROOT=%%i"
if not defined VSROOT exit /b 1
call "%VSROOT%\VC\Auxiliary\Build\vcvars64.bat" >nul
if errorlevel 1 exit /b 1
fxc /nologo /O3 /T vs_5_0 /E VSMain /Fo "%out%\Glass.vs.cso" "..\Shijian.App\Glass\Blur.hlsl"
if errorlevel 1 exit /b 1
fxc /nologo /O3 /T ps_5_0 /E PSMain /Fo "%out%\Glass.ps.cso" "..\Shijian.App\Glass\Blur.hlsl"
if errorlevel 1 exit /b 1
rc /nologo /fo "%out%\Host.res" Host.rc
if errorlevel 1 exit /b 1
cl /nologo /std:c++20 /EHsc /utf-8 /O2 /MT /W4 /DUNICODE /D_UNICODE %extra% /Fo"%out%\Host.obj" Host.cpp "%out%\Host.res" /link /SUBSYSTEM:WINDOWS /OUT:"%out%\Shijian.exe" user32.lib windowsapp.lib
if errorlevel 1 exit /b 1
cl /nologo /std:c++20 /EHsc /utf-8 /O2 /MT /W4 /DUNICODE /D_UNICODE /LD /Fo"%out%\ShellLaunch.obj" ShellLaunch.cpp /link /OUT:"%out%\Shijian.Shell.dll" /IMPLIB:"%out%\ShellLaunch.lib" ole32.lib oleaut32.lib uuid.lib
exit /b %errorlevel%
