# InstanceWindow

BepInEx 5 preloader patcher for game instances made with [`tools/win32/game-instance.ps1`](../../tools/win32/README.md#game-instanceps1).

An instance has its own product name (`Stronghold Crusader Definitive Edit_K1`) so its registry key and LocalLow
folder are separate. Unity titles the game window with that name. UU-ImGUI (part of the Script Extender) looks for
the game window by the exact title `Stronghold Crusader Definitive Edition`; without it it gets no window
(`GAME WINDOW HWND: 0`, then `RetrieveD3D11: D3D11CreateDeviceAndSwapChain: Error`) and the ImGui overlay is missing.

The patcher waits in the background for the game's Unity window (class `UnityWndClass`) and sets its title back to
the original before the plugins load. It logs `window title '...' -> '...'` once the chainloader's log is open.
In the original game folder the title already matches and nothing is changed. It patches no assembly.

Build: `dotnet build -c Release` (output `build/InstanceWindow/bin/Release/net481`). Install:
`game-instance.ps1 -WindowPatcher <dll>` or copy `Testkit.InstanceWindow.dll` to `<instance>\BepInEx\patchers`.
