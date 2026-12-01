# SSH tunnels: a plugin of the WSLC AI Agent

Keeps this machine's reverse SSH tunnels to the VPS up. A tunnel run once by a
scheduled task stays down when its `ssh` ends: the network not ready at logon,
a line that dropped, a new IP from DHCP (which cuts every open connection), the
VPS restarted. This plugin starts each `ssh` again a few seconds after it ends,
whatever ended it, as `autossh` does, and keeps a history of every start, every
drop and every failure, with what `ssh` said.

## Build and install

The agent's installer carries it: the agent installs it at its start,
switched off and with no tunnels; Settings → Plugins switches it on. To try a
build of your own:

```powershell
.\build.ps1
```

Then Settings → Plugins in the agent: install `out\Berpiztu.SshTunnels.dll`. It
is loaded at once; **Open** on its row opens its page, `/plugins/ssh-tunnels`.

**Switch off the scheduled tasks that ran the same tunnels** (`ssh 8070`,
`SSHReverseTunnel`): two `ssh` for one port fight, and the second fails with
`remote port forwarding failed` at every try.

## The page

- **Each tunnel**: its destination and forward, its state (`up`, `connecting`,
  `waiting` before its next start, `off`, `invalid`) and since when, how many times
  it was started, how many times it **dropped** (it ended after being up) and
  **failed** (it ended before), in the last 24 hours and in all, and its last end
  with its reason. Restart, On/Off, Edit and remove on its row.
- **Events**: every start, up, drop, failure and stop, the newest first, with how
  long that `ssh` ran, its exit code and why it ended. A click on a tunnel's row
  shows its own; again, all. **Save log**, at the end of its title, downloads
  every event kept (not only those shown), oldest first, of the tunnel picked
  or of all, as a text file.
- **Load JSON** and **Save JSON**, at the end of the tunnels' title: Save
  downloads every tunnel as written, `ssh-tunnels.json`; Load puts such a file in
  place of every tunnel, after asking, and keeps nothing of it unless every
  tunnel in it is right.
- Read again every 3 seconds.

## How a tunnel runs

```
ssh -v -N -R <forward> -p <port> -o BatchMode=yes -o ExitOnForwardFailure=yes
    -o ServerAliveInterval=30 -o ServerAliveCountMax=3 -o ConnectTimeout=15
    [-i <key> -o IdentitiesOnly=yes] <destination>
```

A tunnel's **key** (optional, as `~/.ssh/id_tunnel`) is the private key it
enters with, and no other is tried; `~` and `%VARIABLES%` are this user's.
Empty, ssh chooses as it does by itself.

**No ssh outlives the agent.** Switched off, removed, the plugin unloaded or
the agent stopped: each tunnel ends its own ssh. The agent killed or crashed:
every ssh is in a Windows job that ends it with the agent's process; one that
could not be put there is ended at the plugin's next start.

Each value is one argument of `ssh`, never a shell. It is **up** once the VPS took
the forward (`remote forward success`). When it ends it waits 5 seconds and starts
again; one that keeps failing waits twice as long each time, up to a minute, and
one that was up for a minute starts again after 5 seconds. Its key must let it in
with no prompt, and the VPS's host key must be in `known_hosts` already.

## Where it keeps things

`%LOCALAPPDATA%\Berpiztu\SSH Tunnels`: `tunnels.json`, the tunnels as written on
the page, and `events.jsonl`, the last 2000 events, which outlive a new start of
the agent. Every event is also a line of the agent's log, under
`Plugin Berpiztu.SshTunnels/…` (Logs → Plugins).

## Its API

Behind the agent's login: `GET /api/v1/plugins/ssh-tunnels/state`,
`GET …/tunnels` (every tunnel), `PUT …/tunnels` (every tunnel replaced by the
body's list), `GET …/events[?tunnel=name]` (every event kept, as a text file),
`PUT /api/v1/plugins/ssh-tunnels/tunnels/{name}` (body `{ name, destination, port,
forward, enabled, key }`), `DELETE …/tunnels/{name}`, `POST …/tunnels/{name}/restart`.
