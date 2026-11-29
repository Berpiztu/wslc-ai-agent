# AGENTS.md

Instructions for AI coding agents (Claude Code, Codex, Copilot and others)
working in this repository. People: the same rules are in
[CONTRIBUTING.md](CONTRIBUTING.md).

## What this is

WSLC AI Agent: a Windows agent for WSLC (Microsoft's `wslc` container CLI)
that serves a web UI, Windows and Android clients, a tray icon and an MCP
server. .NET 10, ASP.NET Core minimal APIs, Blazor WebAssembly with
MudBlazor, .NET MAUI Blazor Hybrid, the official MCP C# SDK.
[docs/architecture.md](docs/architecture.md) maps the projects.

## Alex's memory

The memory and working rules of Alex, the AI agent, for this project are in
the repository `iosub/alex`, folder `projects/wslc-ai-agent`. On the owner's
computer: `C:\IA\iosub-gabiges\alex`.

- At the start of a session, read its `README.md` and what it names.
- A new memory of this project is written there, as a file in its `memory`
  folder and a line in `memory/INDEX.md`, and committed and pushed there when the owner says "push"; not
  in a folder of the user or of the program.

## Build, run, test

- `.\check-prereqs.ps1`: what the machine lacks. `.\install-prereqs.ps1`
  installs it.
- `.\build.ps1`: restore, build, test, as CI does, and the plugins under
  `plugin/`, which CI does not build. Run it before proposing a change.
- `.\start-agent.ps1`: the agent in Development on http://127.0.0.1:8070.
- Tests are quick smoke tests per area, in `tests/`.

## Rules

- **English** for code, comments, docs and commit messages.
- **WSLC, never Docker.** The agent runs `wslc`. Never call `docker`, never
  name anything after Docker.
- **Branches.** Work happens on `develop`, which follows the newest WSL,
  previews included; `main` is what works with the official WSL, and takes
  `develop` when it does. What a WSL preview brings is used when the agent's
  `wslc` has it, and the official one keeps working as before. Releases:
  [docs/developer/releasing.md](docs/developer/releasing.md).
- **One UI.** The Razor components in `src/WslcAgent.UI` are the only user
  interface; the web app, the clients and the tray host them. Native code
  only for what a WebView cannot do.
- **MudBlazor with its own look.** Use its components and idioms. No visual
  restyling in CSS; the stylesheets hold layout MudBlazor lacks.
- **One API.** A new capability is an endpoint in `/api/v1`, documented in
  [docs/api-v1.md](docs/api-v1.md), and a matching MCP tool where it makes
  sense, both over the same service interface.
  Every change to it raises `ApiCompatibility.Level`
  (`src/WslcAgent.ApiClient/ApiCompatibility.cs`); one that breaks older
  clients (something removed, renamed or made required) also raises
  `MinimumClientLevel`, and one a client cannot do without on an older agent
  raises `MinimumAgentLevel`. A change that only adds raises neither. Native
  clients check these against `/health` and stop, or warn, when either side
  is behind.
- **Destructive MCP tools** (remove, prune, kill, exec, publish, stop a
  session) go through the approval gate and are off unless the user switches
  them on. Keep it that way for any new one.
- **Work under way shows everywhere, the same way.** A job of the agent's
  (run, save, verb, recreate, update, patch, transfer, backup, restore) is
  drawn wherever its object is: card ring, table bar, window list wheel,
  dashboard object; a project's work as a job per container, every one
  turning. The checklist: [docs/ui-controls.md](docs/ui-controls.md#work-under-way-everywhere-its-object-is-shown-the-same-way).
- **Reuse.** One component per concept: one list-page shell
  ([docs/list-pages.md](docs/list-pages.md)), one picker and one creator per
  resource. Extract duplicated logic before it appears a third time. One
  value per meaning: a colour, a size or a text that means something is
  defined once (a `--wslc-…` variable, a constant) and everything that shows
  it reads it from there; never a copy of the value.
- **Controls** take the parameters in [docs/ui-controls.md](docs/ui-controls.md).
  Type sizes and form fields follow [docs/RULES.md](docs/RULES.md); do not
  change that scale or the CSS behind fields without an agreed issue.
- **One design for every screen size.** Fluid layouts; no second set of
  paddings behind a breakpoint.
- **Back is navigation.** What a screen shows (tab, search, view, page) lives
  in the URL.
- **Unsaved work asks before leaving** (a location-changing handler).
- **Clean code.** Small units, names that say what they do, comments that
  explain why, no dead or commented-out code, no temporary hacks.
- **A vulnerable dependency is patched at once.** A package with a known
  high or critical vulnerability stops every restore (NU1903, NU1904), the
  Audit workflow checks main and develop every morning, and every build asks
  [security-watch](docs/developer/security-watch.md) first and sends it its
  list of libraries after. The fix is a
  patch on `main` straight away, the .NET SDK raised too when the runtime it
  bundles is the vulnerable part, then taken into `develop`
  ([releasing.md](docs/developer/releasing.md#a-security-patch)).
- **No secrets, nothing machine-specific.** Keys and Firebase files live in
  `private/`, which git ignores.

## Before you finish

Build and test with `.\build.ps1`, update the docs the change touches, and
keep the change to one concern. A release carries its notes,
`docs/release-notes/<version>.md`, with everything its minor version brings.
