# Change Log:

## 0.1.0
- Feature: Play-mode lock with a first-come queue shared by agents and people, with runs that start and end by themselves
- Feature: Play Mode Queue window, with drag to reorder the line
- Feature: Toolbar pill showing which AI holds play mode, with Stop and Take over for people
- Feature: Shared refreshes that wait until nobody is editing, and compile status by the session that claimed each file
- Feature: Play mode waits for scripts on disk to be imported and for compile errors to be fixed
- Feature: Crash recovery script: tells a crash from a quit, gathers the evidence, and starts the Editor again
- Feature: Play sessions end by themselves when their agent is gone, or when asked from a shell
- Feature: Safe scene and asset saves through SceneEdits, and a project guard for several open Editors
- Feature: Agent instructions kept in sync in AGENTS.md, CLAUDE.md, GEMINI.md and a skill
- Feature: Settings page with the best Editor settings for agents
