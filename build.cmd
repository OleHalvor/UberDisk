@echo off
rem Builds UberDisk (Release) into .\publish and starts it.
rem   build.cmd            quick build (needs the .NET 10 desktop runtime to run)
rem   build.cmd release    the GitHub downloads: one self-contained UberDisk.exe (portable) in dist\UberDisk,
rem                        and the installer dist\UberDisk-Setup.exe that puts it in %LOCALAPPDATA%\Programs
rem   build.cmd new        quick build of the new (Avalonia) UI into .\publish-new and starts it
rem   build.cmd release-new  the same two downloads built from the new UI, into dist\new, for testing before
rem                        it replaces the WPF app in "release"
setlocal
cd /d "%~dp0"
where dotnet >nul 2>nul || (echo The .NET SDK is not installed. Get it from https://dot.net & exit /b 1)
if /i "%1"=="release" goto release
if /i "%1"=="release-new" goto releasenew
if /i "%1"=="new" goto new
dotnet publish src\UberDisk.App\UberDisk.App.csproj -c Release -o publish || exit /b 1
echo.
echo Built: %CD%\publish\UberDisk.exe
if /i not "%1"=="--no-run" start "" "%CD%\publish\UberDisk.exe"
exit /b 0

:release
dotnet test -c Release || exit /b 1
if exist dist rmdir /s /q dist
dotnet publish src\UberDisk.App\UberDisk.App.csproj -c Release -p:UberDiskRelease=true -o dist\UberDisk || exit /b 1
dotnet build installer\UberDisk.Setup.proj -c Release || exit /b 1
echo.
echo Built: %CD%\dist\UberDisk\UberDisk.exe   (portable)
echo        %CD%\dist\UberDisk-Setup.exe      (installer)
exit /b 0

:new
dotnet publish src\UberDisk.Avalonia\UberDisk.Avalonia.csproj -c Release -r win-x64 --self-contained false -o publish-new || exit /b 1
echo.
echo Built: %CD%\publish-new\UberDisk.exe
if /i not "%2"=="--no-run" start "" "%CD%\publish-new\UberDisk.exe"
exit /b 0

:releasenew
dotnet test -c Release || exit /b 1
if exist dist\new rmdir /s /q dist\new
dotnet publish src\UberDisk.Avalonia\UberDisk.Avalonia.csproj -c Release -r win-x64 -p:UberDiskRelease=true -o dist\new\UberDisk || exit /b 1
dotnet build installer\UberDisk.Setup.proj -c Release -p:SourceExe="%CD%\dist\new\UberDisk\UberDisk.exe" -p:SetupOutDir="%CD%\dist\new" || exit /b 1
echo.
echo Built: %CD%\dist\new\UberDisk\UberDisk.exe   (portable, new UI)
echo        %CD%\dist\new\UberDisk-Setup.exe      (installer, new UI)
