<h1 align="center">Agent Coordination</h1>
<p align="center">
  <a href="https://unity.com/releases/editor/archive"><img src="https://img.shields.io/badge/unity-6000.5%20or%20later-green.svg" alt="Unity 6000.5 or later"></a>
  <a href="./LICENSE.md"><img src="https://img.shields.io/badge/License-MIT-yellow.svg" alt="License: MIT"></a>
  <a href="./package.json"><img src="https://img.shields.io/badge/version-1.2.0-blue" alt="version"></a>
</p>
<p align="center">
  <strong>Agent Coordination</strong> lets several AI agent sessions and people share one open Unity Editor at the same time, without stepping on each other's play mode, compiles or scenes.
</p><br>

<p align="center">
  <img src="Documentation~/Images/toolbar-pills.png" width="434" alt="The toolbar pill: sessions of Claude, Gemini, Cursor, GitHub Copilot and other AIs playing, testing, compiling, importing and editing">
</p>
<p align="center">
  <img src="Documentation~/Images/play-mode-queue.png" width="434" alt="The Play Mode Queue window: one session playing, the others waiting by priority, each with a menu">
</p><br>

# Features
- **One play session at a time**, with one line for runs, tests and recompiles that every agent and person shares, **by priority**
- Runs that **start by themselves** on their turn and end themselves before their lock runs out
- A **Play Mode Queue** window, and a toolbar pill showing what is going on and whose it is
- People stay in charge: **Stop** or **Take over** any agent's run, drag a block to change its priority, and **pause the line** until they say so
- **Shared refreshes** that wait until nobody is mid-edit, with compile errors traced to the session that claimed the file
- Play mode waits for scripts to **settle** and for compile errors to be fixed, so nobody's half-written change breaks a run
- **Crash recovery**: the first agent to notice works out the cause, tells whoever caused it, fixes it and starts the Editor again
- A fallback for **agents that go away** (out of usage, closed): their play session ends by itself
- **Edit claims every agent keeps**: a pre-edit guard for Claude Code, Copilot, Gemini CLI, Codex, Cursor, Devin, Kiro and Antigravity, plus a git pre-commit check, keeps each session off files, prefabs and scenes another has claimed
- **Messages between sessions**, whatever AI each one is, and a lasting journal of who did what
- **Safe saves** that never save another session's half-done scene or asset
- Agent instructions **kept up to date** in `AGENTS.md`, `CLAUDE.md`, `GEMINI.md` and a skill, without touching your own rules

# Supported versions
- Unity 6000.5.10f1 or newer
- Windows; the macOS and Linux parts are untested

# Other support
- Unity - AI Assistant (its MCP bridge and `RunCommand`), optional
- Any other bridge that runs C# in the Editor

# Getting started with **Agent Coordination**

1. Add the **Agent Coordination** through the package manager
> [Install via git](Documentation~/Manual.md#install-and-requirements) with this URL: 
>```
>https://github.com/maraudical/AgentCoordination-Unity.git
>```
2. Open **Preferences > AI > Coordination** and press **Apply Best Settings for Agents**
3. Check the **agent instructions** the package added to `AGENTS.md`, and put your own rules outside its section
4. Open **Window > AI > Play Mode Queue** to see who's playing and who's waiting
5. Ask your agents to run anything in play mode: it's **automatically** routed through the **PlayModeLock**

Check the [documentation](Documentation~/Manual.md) for more information.

# Author
**Grady Milligan** - *Game Designer*

[LinkTree](https://linktr.ee/gradymilligan) - [GitHub](https://github.com/maraudical)

# License
[MIT](./LICENSE.md), except the AI product logos.

AI product names and logos are trademarks of their respective owners. They're shown only to say which AI is using the Editor, they aren't covered by the MIT license, and this project isn't affiliated with or endorsed by any of those companies. See [TRADEMARKS](./TRADEMARKS.md) for details.
