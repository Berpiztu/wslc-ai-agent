#!/bin/sh
# The Mac's side of debug-ios.ps1, which feeds it to the Mac's shell:
#   devices            the iOS simulators, one "udid|name|state" a line
#   boot <udid>        starts a simulator, its window on the screen
#   prune              removes the copied sources that no longer exist on the PC
#   build <dotnet...>  builds the client for this Mac's simulator
#   run <udid> <url>   installs the client and launches it on an agent
#   build-mac <dotnet...>  builds the Mac app (Mac Catalyst)
#   run-mac <url>      opens the Mac app on this Mac's desktop, on an agent
root="$HOME/wslc-agent-ios"
project="src/WslcAgent.App/WslcAgent.App.csproj"
bundle="ai.berpiztu.wslcaiagent"
framework="net10.0-ios26.0"   # WslcAgentIosTarget in the client's csproj
macframework="net10.0-maccatalyst26.0"   # WslcAgentMacTarget
case "$(uname -m)" in arm64) arch=arm64 ;; *) arch=x64 ;; esac
rid="iossimulator-$arch"
macrid="maccatalyst-$arch"
app="$root/src/WslcAgent.App/bin/Debug/$framework/$rid/wslc-ai-client.app"
# The Mac app is named after the client's ApplicationTitle, not its assembly.
macdir="$root/src/WslcAgent.App/bin/Debug/$macframework/$macrid"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

find_dotnet() {
    for d in "$HOME/.dotnet" /usr/local/share/dotnet; do
        if [ -x "$d/dotnet" ]; then
            export DOTNET_ROOT="$d" PATH="$d:$PATH"
            return
        fi
    done
    echo "The .NET SDK is not on this Mac (~/.dotnet or /usr/local/share/dotnet)" >&2
    exit 1
}

step="$1"
[ $# -gt 0 ] && shift
case "$step" in
devices)
    xcrun simctl list devices available | sed -nE \
        -e '/^-- /h' \
        -e '/^    /{G;/\n-- iOS /s/^    (.*) \(([0-9A-F-]{36})\) \(([A-Za-z ]+)\).*\n.*/\2|\1|\3/p;}'
    ;;
boot)
    # Booted before its window opens: with none booted, Simulator starts the last one used too.
    xcrun simctl bootstatus "$1" -b >/dev/null || exit 1
    open -a Simulator --args -CurrentDeviceUDID "$1"
    ;;
prune)
    cd "$root" || exit 1
    [ -s .files ] || { echo "No list of files: nothing pruned" >&2; exit 1; }
    sort .files >.files.sorted
    find src -type f ! -path '*/bin/*' ! -path '*/obj/*' | sort | comm -23 - .files.sorted | while IFS= read -r gone; do
        echo "Removed on the PC: $gone"
        rm -- "$gone"
    done
    ;;
build | build-mac)
    find_dotnet
    cd "$root" || exit 1
    # MAUI's icon generator caches under obj/**/resizetizer and misses metadata changes.
    find src/WslcAgent.App/obj -type d -name resizetizer -prune -exec rm -rf {} + 2>/dev/null
    if [ "$step" = build-mac ]; then f="$macframework"; r="$macrid"; else f="$framework"; r="$rid"; fi
    dotnet build "$project" -c Debug -f "$f" -p:WslcAgentIosOnly=true -p:RuntimeIdentifier="$r" -nologo "$@" </dev/null
    ;;
run)
    [ -d "$app" ] || { echo "Not built yet: $app" >&2; exit 1; }
    xcrun simctl terminate "$1" "$bundle" 2>/dev/null
    xcrun simctl install "$1" "$app" && xcrun simctl launch "$1" "$bundle" --agent-url "$2"
    ;;
run-mac)
    macapp=$(ls -d "$macdir"/*.app 2>/dev/null | head -1)
    [ -n "$macapp" ] || { echo "Not built yet: no app in $macdir" >&2; exit 1; }
    # The one already open, by its process id: a new build only shows in a new process.
    for pid in $(pgrep -f "$macapp/Contents/MacOS/"); do kill "$pid"; done
    sleep 1
    open -n "$macapp" --args --agent-url "$1"
    ;;
*)
    echo "Unknown step: $step" >&2
    exit 1
    ;;
esac
