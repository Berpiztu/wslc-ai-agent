# Debugging the iOS client from Windows

The iOS client builds and runs only on a Mac. From Windows there are three ways
to work with it, from the most complete:

| Way | What you get |
|---|---|
| **Visual Studio, Pair to Mac** | Build, start and debug from Visual Studio: breakpoints, stepping, variables. Visual Studio copies the sources to the Mac on every build |
| **VS Code over Remote-SSH** | The same debugging from VS Code, with the code kept on the Mac |
| **`debug-ios.ps1` and `view-ios.ps1`** | Build on the Mac, run on a simulator there, and see and use it in a browser on Windows. No breakpoints |

Tried with a Mac that is an Intel virtual machine, macOS 26.7 and Xcode 26.0,
Visual Studio 2026 and VS Code on Windows 11.

## The iOS target

`src/WslcAgent.App/WslcAgent.App.csproj` pins iOS to `net10.0-ios26.0`
(`WslcAgentIosTarget`): an Intel Mac cannot run Xcode 27, which the newest iOS
workload asks for. It also sets `ValidateXcodeVersion` to false for iOS.

- On a Mac, iOS is the only target framework.
- On Windows, iOS is a target only when the environment variable
  `WSLC_AGENT_IOS` is `true`. **CI and the packaging scripts never set it**, so
  they build Android and Windows as before, and need no Mac and no iOS workload.
  Set it, for your user, only on the PC that pairs Visual Studio with a Mac:

  ```powershell
  [Environment]::SetEnvironmentVariable('WSLC_AGENT_IOS', 'true', 'User')
  ```

  Close Visual Studio before, and open it after: it reads the variable at start.
  `debug-ios.ps1` does not need it: it builds on the Mac.

## Visual Studio, Pair to Mac

1. The Mac needs Xcode 26.0 (opened once) with its iOS simulator, and Remote
   Login on (System Settings, General, Sharing).
2. Set `WSLC_AGENT_IOS` as above, then open `WslcAgent.slnx`.
3. **Tools, iOS, Pair to Mac, Add Mac**: the Mac's address on your network and
   your Mac user's password. The first time, Visual Studio installs its own .NET
   and iOS workload on the Mac.
4. Make **WslcAgent.App** the startup project, choose **net10.0-ios26.0**, iOS
   Simulators, a simulator, and press F5.

A build started while Visual Studio is still connecting to the Mac runs
"offline" and can fail with *Failed to find the application manifest*: build
again once it is connected.

## VS Code over Remote-SSH

VS Code on Windows opens a folder of the Mac over SSH; the Uno Platform
extension builds, starts and debugs the app there.

### What the Mac needs

| What | Version | Note |
|---|---|---|
| Xcode, opened once | The one the .NET for iOS workload asks for | 26.0, for `net10.0-ios26.0`. Xcode 27 runs only on Apple silicon |
| An iOS simulator | Its universal variant on an Intel Mac | `xcodebuild -downloadPlatform iOS -architectureVariant universal` |
| The .NET SDK | The one `global.json` names | Installed in `~/.dotnet` works |
| The `maui-ios` workload | One that builds iOS 26.0 | `microsoft.net.sdk.ios` 26.5.10284 here; its iOS 26.0 pack asks for Xcode 26.0 |
| Remote Login | System Settings, General, Sharing | Your SSH key in `~/.ssh/authorized_keys` |

When .NET lives in `~/.dotnet`, VS Code finds it only if your login shell does.
Add this to `~/.zprofile` on the Mac:

```sh
export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$HOME/.dotnet:$HOME/.dotnet/tools:$PATH"
```

To install one workload version and no other, pin it with a rollback file,
`rollback.json`:

```json
{"microsoft.net.sdk.ios":"26.5.10284/10.0.100","microsoft.net.sdk.maccatalyst":"26.5.10284/10.0.100","microsoft.net.sdk.macos":"26.5.10284/10.0.100","microsoft.net.sdk.tvos":"26.5.10284/10.0.100","microsoft.net.sdk.maui":"10.0.110/10.0.100"}
```

```sh
dotnet workload install maui-ios --from-rollback-file rollback.json
```

### 1. The Mac as an SSH host

On Windows, in `%USERPROFILE%\.ssh\config`, one entry for the Mac. Change the
address, port, user and key to yours:

```text
Host mac
    HostName 192.168.1.20
    Port 22
    User you
    IdentityFile C:/Users/you/.ssh/id_ed25519
    IdentitiesOnly yes
    StrictHostKeyChecking accept-new
```

Check it: `ssh mac whoami` answers your Mac user without asking a password.

Two hosts behind the same address and port (a tunnel or a port forward to
`127.0.0.1:2222`) must not share a known-hosts entry: give each its own
`HostKeyAlias`, or ssh refuses the second one as a changed host.

### 2. The repository on the Mac

```sh
git clone -b develop https://github.com/Berpiztu/wslc-ai-agent.git ~/wslc-ai-agent
```

On a Mac the client's only target framework is `net10.0-ios26.0`
(`WslcAgent.App.csproj`), so neither the Android nor the Windows workload is
needed there.

### 3. VS Code

1. Install **Remote - SSH** (`ms-vscode-remote.remote-ssh`) on Windows.
2. F1, **Remote-SSH: Connect to Host...**, **mac**. Answer **macOS** when it
   asks. The first time it installs its server on the Mac.
3. **File, Open Folder**: `~/wslc-ai-agent`.
4. In the Extensions view of that window, install **Uno Platform**
   (`unoplatform.vscode`, free) with **Install in SSH: mac**. It brings C# and
   C# Dev Kit with it. It debugs .NET MAUI apps too.
5. Add `.vscode/launch.json` in the Mac's checkout:

   ```json
   {
     "version": "0.2.0",
     "configurations": [
       {
         "name": "iOS simulator (Uno debugger)",
         "type": "Uno",
         "request": "launch",
         "preLaunchTask": "Uno: net10.0-ios26.0 | Debug | iossimulator-x64"
       }
     ]
   }
   ```

   On an Apple silicon Mac, `iossimulator-arm64`.

### 4. Debug

1. In the status bar at the bottom, choose the project (**WslcAgent.App**), the
   target framework (**net10.0-ios26.0**) and the simulator. With several projects
   in the folder, nothing starts until the project is chosen. F1 has the same
   three: **Uno Platform: Select Active Project**, **Select Target Framework**,
   **Select Device**.
2. Set a breakpoint and press **F5**.

The simulator is the one chosen in the status bar: the extension builds the
launch configuration itself and ignores a device written in `launch.json`.
Click it there to change simulator; the choice is remembered.

The simulator opens on the Mac's screen. To see it on Windows:
[`view-ios.ps1`](../../README.md).

## The Mac app

The same client builds as a Mac app with Mac Catalyst
(`net10.0-maccatalyst26.0`, `WslcAgentMacTarget`), a target on a Mac and on
Windows with `WSLC_AGENT_IOS`. Visual Studio on Windows builds it but cannot
start it; build it on the Mac and open it there:

```powershell
.\debug-ios.ps1 -MacApp -AgentUrl http://10.0.2.2:8069/
```

The Mac needs the `maui-maccatalyst` workload beside `maui-ios`. The app is
`WSLC AI Client.app`, in
`~/wslc-agent-ios/src/WslcAgent.App/bin/Debug/net10.0-maccatalyst26.0/maccatalyst-x64`
on the Mac; an alias of it on the desktop opens it again. `-NoBuild` opens the
one already built.

## The agent the client talks to

Started from VS Code, the client gets no `--agent-url`: it uses the agent saved
in it, or `http://127.0.0.1:8069/`, which on a simulator is the Mac itself. Add
your agent once in the app (**This client**, **Add an agent**): from a Mac
that is a QEMU virtual machine on your PC, `http://10.0.2.2:8069/`; from any
other Mac, your PC's LAN address. iOS cannot restart the app on the new agent:
stop it (Shift+F5) and start it again (F5); it keeps the choice.

## What does not work here

- **C# Hot Reload with the debugger**: the Uno extension does not offer it in
  VS Code. XAML Hot Reload is documented for Uno projects only.
- The iOS client has no pushed notifications, file saving and picking, or
  self-update.
