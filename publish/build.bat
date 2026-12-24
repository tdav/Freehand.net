@echo off
setlocal
pushd "%~dp0.." || exit /b 1
set "out=%~dp0Freehand-win-x64"
dotnet publish "src\Freehand.Agents.Avalonia\Freehand.Agents.Avalonia.csproj" -c Release -r win-x64 --self-contained true -p:PublishAot=false -o "%out%" --disable-build-servers -m:2
if errorlevel 1 goto fail
if not exist "%out%\freehand-desktop.exe" goto fail
if not exist "%out%\onnxruntime.dll" goto fail
if not exist "%out%\appsettings.json" goto fail
if exist "%out%\appsettings.Local.json" goto fail
echo Freehand Desktop: "%out%\freehand-desktop.exe"
popd
exit /b 0
:fail
echo Freehand Desktop publish failed.
popd
exit /b 1
