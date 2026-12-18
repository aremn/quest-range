# Quest Range from source

When the owner of this PC asks to install Quest Range, build the Windows package first. For other tasks, do not run the installer or start the game.

1. Check `dotnet --list-sdks` for the .NET 9 SDK. If missing, install the x64 SDK from [Microsoft](https://dotnet.microsoft.com/download/dotnet/9.0) and verify that the shell can find it.
2. Run `.\Pack.ps1` in PowerShell at the repository root. Stop on build errors. The package is `out\Quest-Range-Windows-x64.zip`.
3. Extract that archive into a new folder outside the Steam library. Continue from that folder using the packaged `agent.md` and `START.txt`. The EXE includes the runtime and the addon.
4. Keep the regular Dota installation intact. Never modify base game files, Steam launch options, or firewall settings. Leave account sign-in, consent prompts and headset pairing to the owner.

# Several agents, one project

Codex, Gemini, Claude and Neon work on this repository at the same time. Git is the only task board.

## Branches

- `codex/quest-range` is the stable branch. The desktop shortcut runs its build. Only work that ran in the real game goes there.
- `codex/vr-hands` collects the next version: VR hands, sword, native stereo. `codex/vr-swing` is already merged into it. Do not continue `codex/vr-swing`.
- One task, one branch, one worktree. Never switch branches or edit files in another agent's worktree.

## Start a task

1. Run `git fetch` and look at the unfinished work and the files it touches:
   ```powershell
   git branch -r --no-merged origin/codex/quest-range --sort=-committerdate --format='%(committerdate:relative) %(refname:short) %(subject)'
   git diff --name-only origin/codex/quest-range...origin/<branch>
   ```
2. If another branch changed the same files in the last day, continue from that branch or take another task. Two agents once wrote the same hands in parallel, and it took a merge with six conflicts.
3. Branch from `origin/codex/vr-hands` and claim the task at once, so others can see it: `git commit --allow-empty -m "WIP: <task>, files: <paths>"`, then push.

## While you work

- Commit and push after every finished step, and always before your limits run out. Unpushed work does not exist for the others.
- Change both sides of a protocol in one commit: `quest_range.js` with `Pose.cs`, Lua commands with `Stage.cs`, `Native/src/pose_ring.hpp` with `NativePoseBridge.cs`.
- Run `Checks`, `Checks/addon.lua` and `bun test Checks/panorama.test.ts` before you merge.
- Merge `origin/codex/vr-hands` into your branch, resolve conflicts there, then push the result to `codex/vr-hands` without force. Never rewrite a pushed branch.
- End with the handoff: what works, how it was checked, what was not checked, what comes next. `HANDOFF.md` is for the game client, `HANDOFF-NATIVE-STEREO.md` for `Native/` and the OpenXR layer.

## One PC for everyone

- There is one Dota, one headset and one VConsole port (29000). Start Dota only when the owner says so in your chat. Check `Get-Process dota2` first. If it runs, another agent or the owner is using it.
- Close only what you started. Do not rebuild `out\single` while the client runs.
- The hook DLL from `Native/` belongs only in the isolated copy, under a separate Steam account. Its source may be pushed to this private repository. Never commit or share the built DLL, the game copy or a package with them.
