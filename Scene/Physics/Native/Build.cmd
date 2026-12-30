@echo off
setlocal
set "locator=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if exist "%locator%" for /f "usebackq delims=" %%i in (`"%locator%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "install=%%i"
if not defined install goto build
call "%install%\VC\Auxiliary\Build\vcvars64.bat" >nul
if errorlevel 1 exit /b 1
set "tools=%install%\Common7\IDE\CommonExtensions\Microsoft\CMake"
set "PATH=%tools%\CMake\bin;%tools%\Ninja;%PATH%"
:build
cmake -G Ninja -S "%~dp0." -B . -DCMAKE_BUILD_TYPE=release
if errorlevel 1 exit /b 1
cmake --build . --target Toy3D.PhysX --parallel 12
exit /b %errorlevel%
