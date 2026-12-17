# Quest Range from source

When the owner of this PC asks to install Quest Range, build the Windows package first. For other tasks, do not run the installer or start the game.

1. Check `dotnet --list-sdks` for the .NET 9 SDK. If missing, install the x64 SDK from [Microsoft](https://dotnet.microsoft.com/download/dotnet/9.0) and verify that the shell can find it.
2. Run `.\Pack.ps1` in PowerShell at the repository root. Stop on build errors. The package is `out\Quest-Range-Windows-x64.zip`.
3. Extract that archive into a new folder outside the Steam library. Continue from that folder using the packaged `agent.md` and `START.txt`. The EXE includes the runtime and the addon.
4. Keep the regular Dota installation intact. Never modify base game files, Steam launch options, or firewall settings. Leave account sign-in, consent prompts and headset pairing to the owner.
