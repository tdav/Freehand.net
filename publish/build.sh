#!/bin/bash
# Сборка Freehand для текущего Mac. Нужны .NET 11 SDK и Xcode с Icon Composer.
set -euo pipefail

out="$(cd "$(dirname "$0")" && pwd -P)"
root="$(dirname "$out")"
project="$root/src/Freehand.Agents.Avalonia/Freehand.Agents.Avalonia.csproj"
cd "$root"

case "$(uname -s)-$(uname -m)" in
    Darwin-arm64) rid=osx-arm64 ;;
    Darwin-x86_64) rid=osx-x64 ;;
    *) echo "Этот скрипт собирает Freehand.app на macOS." >&2; exit 1 ;;
esac

command -v dotnet >/dev/null || { echo "Установите .NET 11 SDK." >&2; exit 1; }
xcrun --find actool >/dev/null
if ! sdk="$(dotnet --version 2>/dev/null)"; then
    # На этом Mac доступен 11.0.100 вместо 11.0.101. Не меняем global.json проекта.
    cd /
    sdk="$(dotnet --version)"
    if [[ "$sdk" != 11.0.100 ]]; then
        echo "Не найден SDK из $root/global.json" >&2
        exit 1
    fi
    echo "Используется установленный .NET SDK $sdk вместо версии из global.json." >&2
fi

stage="$(mktemp -d "$out/.build.XXXXXXXX")"
cleanup_release() {
    if [[ -d "$stage/previous.app" && ! -e "$out/Freehand.app" ]]; then
        mv "$stage/previous.app" "$out/Freehand.app" || return 1
    fi
    rm -r "$stage"
}
trap cleanup_release EXIT
app="$stage/Freehand.app"
archive="Freehand-$rid.zip"
echo "Freehand Avalonia · Release · $rid · SDK $sdk"
dotnet publish "$project" -c Release -r "$rid" --self-contained true \
    -p:PublishProfile=macOS -p:BundleDir="$app" -p:PublishAot=false \
    --disable-build-servers -m:2

# До замены предыдущей сборки проверяем комплектность, подпись и старт приложения.
bin="$app/Contents/MacOS"
cmp "$root/src/Freehand.Agents.Host/appsettings.json" "$bin/appsettings.json"
if [[ -e "$bin/appsettings.Local.json" ]]; then
    echo "В сборку попали локальные настройки. Публикация отменена." >&2
    exit 1
fi
test -s "$app/Contents/Resources/Freehand.icns"
test -s "$app/Contents/Resources/Assets.car"
test -s "$bin/libFreehandMic.dylib"
codesign --verify --deep --strict "$app"
"$bin/freehand-desktop" --help >/dev/null
ditto -c -k --sequesterRsrc --keepParent "$app" "$stage/$archive"
unzip -tq "$stage/$archive"

if [[ -e "$out/Freehand.app" ]]; then
    if [[ "$(plutil -extract CFBundleIdentifier raw "$out/Freehand.app/Contents/Info.plist")" != net.freehand.desktop ]]; then
        echo "Путь занят другим приложением: $out/Freehand.app" >&2
        exit 1
    fi
    mv "$out/Freehand.app" "$stage/previous.app"
fi
mv "$app" "$out/Freehand.app"
mv -f "$stage/$archive" "$out/$archive"
printf 'Готово\n%s\n%s\n' "$out/Freehand.app" "$out/$archive"
