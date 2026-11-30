#!/bin/bash
# Starts the local prototype: dashboard, log watch and hotkey; Ctrl-C ends all.
# Why one script: the three parts are separate programs. An untested prototype, macOS only.
# [Claude Opus 5.5, 2026-11-30]
cd "$(dirname "$0")" || exit 1
PORT="${PORT:-8000}"; export PORT
bin="$PWD/headless/bin/Debug/net9.0"
[ -f "$bin/WFInfo.Headless.dll" ] || dotnet build headless/WFInfo.Headless.csproj -v q || exit 1
pids=()
trap 'kill "${pids[@]}" 2>/dev/null; wait; exit 0' INT TERM
(cd dashboard && exec deno task start) & pids+=($!)
dotnet "$bin/WFInfo.Headless.dll" --scan --watch & pids+=($!)
"$bin/wfinfo-mac" hotkey --key ctrl+option+s --url "http://127.0.0.1:$PORT/scan/run" & pids+=($!)
echo "Dashboard: http://localhost:$PORT   overlay: http://localhost:$PORT/overlay   hotkey: ctrl+option+s   stop: Ctrl-C"
wait
