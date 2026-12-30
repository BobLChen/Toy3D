@echo off
setlocal
where cl.exe >nul 2>nul
if not errorlevel 1 goto compile
set "locator=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist "%locator%" goto clang
for /f "usebackq delims=" %%i in (`"%locator%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "install=%%i"
if not defined install goto clang
call "%install%\VC\Auxiliary\Build\vcvars64.bat" >nul
if errorlevel 1 exit /b 1
:compile
cl.exe /nologo /std:c11 /utf-8 /O2 /MT /LD /DNDEBUG /D_CRT_SECURE_NO_WARNINGS "%~dp0Bridge.c" "%~dp0ufbx\ufbx.c" /Fe:Toy3D.Fbx.dll /link /DYNAMICBASE /NXCOMPAT
exit /b %errorlevel%
:clang
clang -std=c11 -O2 -DNDEBUG -shared "%~dp0Bridge.c" "%~dp0ufbx\ufbx.c" -o Toy3D.Fbx.dll
exit /b %errorlevel%
