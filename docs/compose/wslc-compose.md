# wslc-compose

Compose files on WSLC from the command line. `wslc-compose` is a client of
the agent, as the web UI and the MCP tools are: it reads the command line,
asks the agent over [`/api/v1`](../api-v1.md) and prints what the agent
answers. It decides nothing itself, so a project brought up from a terminal
is the same project the Containers page shows, with its group, its line and
its verbs. How a Compose file becomes containers on WSLC is in
[emulate.md](emulate.md). A first project, step by step, from the file to
another machine: [the counter](examples/counter/README.md).

Its command line is Compose's own, so a script written for it needs its
first word changed and nothing else:

```
wslc-compose up -d
wslc-compose -f deploy\compose.yaml -p shop up --remove-orphans
wslc-compose ps
wslc-compose down
```

## Where it is

The agent's installer puts `wslc-compose.exe` in the agent's folder
(`%LOCALAPPDATA%\WSLC-AI-Agent`), on the agent's own .NET runtime, and puts
that folder on the user's `PATH`: it is a command in any terminal opened
after the install. The project is `src/Berpiztu.Wslc.Compose`.

A machine with no agent of its own takes the command as one file:
`build-wslc-compose.ps1` writes `dist\wslc-compose.exe`, with the .NET
runtime inside it, to copy wherever it is wanted and aim at another
machine's agent (below).

## Which agent, and who is calling

Without being told, it talks to this user's agent on this machine: the port
the installer wrote (`HKCU\Software\Berpiztu\wslc-agent\Agent`, 8069 unless
changed), on the loopback. The agent asks whoever calls it from its own
machine for no login, so there is nothing to configure and no token to keep.

Another agent is named with `--agent URL` (or `WSLC_COMPOSE_AGENT`) and
given its API token, the one Settings shows, with `--token` (or
`WSLC_COMPOSE_TOKEN`). That agent is on another machine, where a path of
this one means nothing: it is sent the file's text, and what its services
are built from ([below](#building-on-another-machine)). Everything else the
file names by a relative path (its mounts, its `env_file`, its `.env`) is
the agent's machine's, and is read from a folder there:

- the one `--project-directory` names, a folder of the agent's machine. It
  need not be there yet: the folders the file mounts under it are made when
  its containers start;
- without it, the folder the project was last saved with on that agent. A
  project that already lives on a server is brought up again from another
  machine with no folder named: its mounts and its `.env` are the server's
  own, and only the file and the sources travel;
- for a project new to that agent, the folder the Compose file is in here,
  at the same path on the agent's machine: one folder, the same on both,
  which is what the file's relative paths were written for.

`build` and `up` say which folder of the agent it is before they do
anything.

### Building on another machine

A `build` and an `up` against an agent on another machine send it the
folders the file's services are built from, and the agent builds there: the
images are made where the containers will run, from the sources on your
desk. It is how a deployment on a server is updated from the machine that
has the new code: the build contexts go, the server's own data folders
stay where they are and are mounted as they were.

```
cd C:\src\shop
wslc-compose --agent https://server.example.com --token … --project-directory D:\apps\shop up -d --build
```

`--project-directory` is for a project that is to live somewhere else on
the server than it does here; without it a new project takes the same
path, and the agent remembers where each project lives.

```
wslc-compose --agent https://server.example.com --token … up -d --build
✔ Build context ./app: 2 of 318 files, 12.4 MB sent (9.1 KB); the agent had the rest
```

Each context (`build: ./app`, or `build.context`) is sent as `docker
build` sends it: without what its `.dockerignore` leaves out, the
Dockerfile and the `.dockerignore` themselves always in. And only as much
of it as the agent lacks: every file is hashed here, the agent, which keeps
each file once under its hash, says which it does not have, and those
alone travel. The first time that is the whole folder; after it, a
Dockerfile changed in a folder of fifty megabytes travels as a Dockerfile,
and a folder that did not change sends nothing but the questions. The line
that says so moves as it reads, packs and sends. The sending is one of the
agent's transfers while it lasts: it is in the transfers list of every
client under the project's name, with how far it has got and a cross that
stops it, and the agent does not update itself while it travels.

When the build begins the agent makes a tar archive of the context from
its list and hands it to `wslc build -`, which reads a context from its
standard input since **wslc 3.0.3**; nothing sent is ever laid out as the
folder it was on the agent's disk. Only the contexts of the services the
command takes are sent. The agent lets go of a context nobody has used in
a week, and then of the files no context names; not of the ones a project
it keeps was built from, which stay for as long as the project does, so
the project can be built again from them (the Compose window's **Use what
the server has**) when the machine that has the folder is not at hand.

What it asks for:

- **wslc 3.0.3 or later on the agent's machine.** An older one cannot read
  a context from its standard input, and the build says so, with what to
  update.
- The Dockerfile inside its context, as it nearly always is: one named
  outside it (`dockerfile: ../Dockerfile`) is not in what is sent.
- An agent of API level 19 or later. An older one names the `build` as not
  available, as before, or is said to need updating.

`config` and `--dry-run` send nothing: they say the `build` is one whose
context the client sends when it builds.

A development agent is reached the same way:
`wslc-compose --agent http://127.0.0.1:8070 ps`.

## Commands

| Command | What it does | The agent's call |
|---|---|---|
| `config` | Prints the file as Compose resolves it: its files merged, its variables read, and every value in one form (`--format json` for JSON, `-o` into a file). What WSLC cannot do of it is said on the error stream. Nothing is run. `--format annotated`, of this command's own, prints the file as it is written, each line followed by what the agent makes of it as a comment (`# converted: …`, `# NOT SUPPORTED: …`). `-q` prints nothing of the file; `--services`, `--profiles`, `--images`, `--volumes`, `--networks`, `--variables` and `--hash` print that instead, a line each | `POST /projects/plan` |
| `build` | Builds the images the file's services are built from, one after another, and makes nothing else: no network, no volume, no container. Services built from the same context and Dockerfile are built once, and the image takes each one's name. Followed line by line, with what the build prints. `--no-cache` builds every layer again; `--pull` asks the registry for the base images again; `--build-arg NAME=VALUE` gives a build argument, over the file's (by its name alone, with the value this terminal has for it) | `POST /projects/build`, `GET /projects/jobs/{id}` |
| `up` | Saves the file as a project and starts it: on a project that exists, only what changed is recreated. Followed line by line until it ends. `--force-recreate` recreates the containers of the services named, or of all of them, though nothing changed; `--no-start` creates the containers and leaves them stopped; `--remove-orphans` removes the project's containers whose service the file no longer has (they are named, and kept, without it); a project last saved from another file (two files with the same `name:`) is said, and `Replace it? [y/N]` asked: `-y` answers yes, and without a terminal to ask on nothing else does, so the up stops there; Without `-d` it then stays with the containers it brought up and shows their logs as they are written, each line said by its container, until they have all ended or Ctrl+C, which stops them; with `-d` it comes back once they are up. When one of them could not start, it stays with the ones that run all the same, and ends as the failure it was. An image is built only when it is not there, and `up` says which it did not build: after a change in the sources, `--build` builds them all, from the cache where nothing changed; `--no-build` builds none, and an image that is not there stops the up. `--attach SERVICE` shows the logs of that service alone, `--no-attach SERVICE` leaves its out, and `--attach-dependencies` adds those of the services the named ones depend on; what is brought up is the same | `POST /projects/preview`, `/projects/up`, `GET /projects/jobs/{id}` |
| `down` | Stops and removes the project's containers and its networks; `-v` its volumes too. The containers a `run` made, and those of services the file no longer has, go with `--remove-orphans` | `POST /projects/{name}/down` |
| `start`, `stop`, `restart` | The verb on the project's containers, in the order its services depend on each other. A restart is of the ones that run | `POST /projects/{name}/start`, `/stop`, `/restart` |
| `logs` | What the project's containers wrote, as one log in the order it was written, each line said by its container, the names in a column and each in its colour. `-f` goes on showing what is written, until Ctrl+C; `-n N` begins with the last N lines of each container (all of them without it); `-t` adds the moment of each line; `--since` reads from a moment on; `--no-log-prefix` prints the lines alone. With services' names, theirs alone. A container that could not start says so there | `GET /projects/{name}/logs` |
| `exec` | Runs a command in the container of a service that is running, as Compose does: `exec web bash` opens a shell in it, this console being its terminal, with its colours, its arrows and its Ctrl+C. With `-T`, or when what it reads or prints is a file or another program, there is no terminal, and its output and its errors come apart and byte for byte. `-e`, `-u`, `-w` and `-d` are Compose's; `-it` is taken. It ends with the command's own exit code. Ctrl+C without a terminal leaves the command going inside the container, and so does a lost connection | `GET /containers/{id}/exec/attach` (WebSocket) |
| `ps` | The project's containers that are running, or all of them with `-a`: name, image, service, status, ports | `GET /containers` |
| `ls` | The projects with a container running, each with how many are; with `-a`, all the projects, and how many of their containers are in each state | `GET /containers` |
| `run` | Runs one task in a new container made from a service, as Compose does: `run --rm web npm test`. It has the service's environment, volumes and networks and not its ports (`-P` for those, `-p` for others), what is written after the service in place of its command, and the services it depends on are started first (`--no-deps` for not). This console is its terminal, or its streams are this command's, as with `exec`, and it ends with the task's own code. What is made ready before is said on the error stream. `--rm` removes the container when it ends; without it, it stays stopped, in `ps -a`, and goes with a `down` | `POST /projects/up` (`without`), `POST /projects/run`, `GET /containers/{id}/start/attach` |
| `create`, `scale` | `create` makes the containers and leaves them stopped. `scale web=3`, and `up --scale web=3`, give a service that many containers (`shop-web-1`, `-2`, `-3`), and a plain `up` goes back to one. A service with a `container_name` has one and no more | `POST /projects/up` |
| `attach`, `cp`, `export` | `attach` shows what a service's container prints and types to it. `cp web:/etc/app.conf .` and `cp ./site web:/srv` copy between a container and this machine, wherever the agent is; `-` is a tar archive. `export -o web.tar web` writes the container's whole filesystem, running or not | `/containers/{id}/attach`, `/archive`, `/export` |
| `pull`, `push`, `images`, `volumes` | The images of the services pulled, the ones built here pushed, and the images and the volumes of the project listed | `/images/…`, `GET /volumes` |
| `kill`, `rm`, `wait` | `kill` ends the containers at once, or sends them `-s SIGNAL`; `rm` removes the stopped ones, after asking (`-f` for not); `wait` comes back when they stop, with the code of the last | `/containers/{id}/…` |
| `stats`, `top`, `port`, `events` | What the containers use, what runs in them, where a port is published, and what happens to them | `/containers`, `/events/recent` |
| `watch` | Follows the files a service's `develop.watch` names, and copies them in (`sync`), starts it again (`restart`, `sync+restart`), runs something in it (`sync+exec`) or builds it again (`rebuild`); `up --watch` does it beside an `up` | the calls above |
| `version` | The version of `wslc-compose` and of the agent it talks to | `GET /health` |

**Services by name.** `build`, `up`, `start`, `stop` and `restart` take the
names of services after them, and are then of those alone:

```
wslc-compose up -d web
wslc-compose stop web worker
```

`up` and `build` take with them the services the named ones depend on, and
a service that is named is taken whatever its profiles: with a file whose
default service and whose `web` both want port 5000, `up web` starts `web`
and nothing else, where `--profile web-only up` starts both, as Compose
does. The containers of the services left out are not touched, and are not
orphans. The services an `up` took are kept with the project by name, as
its profiles are, whether they were named or not (a plain `up` of a file
whose only service without a profile is `bot` keeps it with `bot`), and
each `up` adds to them: `up web` and later `up` leave the project kept with
`web` and with what the plain `up` brought. A `start` of
the whole project afterwards starts those, and the window shows them
ticked. (The window's own Save sets the choice exactly as it is ticked.) `start`, `stop` and `restart`
with names go through the containers of the
named services with each one's own verb, so the agent's rules stand: one
whose service depends on a stopped one is not started. A name the file does
not have is refused. Against an agent older than this (API level 10) a
`build` or an `up` with names is refused too: that agent would not see the
names and would bring up the whole project.

`ps web` and `config web` are of those services alone too. `down web` takes
`web` and the services that depend on it, as Compose does, and leaves the
others running; the networks go once no service of the project is left.
A `down` leaves the volumes; `down -v` after it still removes them, known from
the file, and with nothing left to remove it says so and ends well.
The list of what is missing is at the end:
[Not there yet](#not-there-yet).

## Options

| Option | |
|---|---|
| `-f`, `--file FILE` | The Compose file. Without it, the first of `compose.yaml`, `compose.yml`, `docker-compose.yaml`, `docker-compose.yml` in the current folder. Without `-f`, a `compose.override.yaml` beside it goes over it. Given several times, each file goes over the ones before, as Compose merges them; `include` and `extends` are read, `!reset` and `!override` too |
| `-p`, `--project-name NAME` | The project. Without it, the file's `name`, then its folder's. With it and no file at hand, the commands that need no file (`down`, `start`, `stop`, `restart`, `ps`) work from any folder |
| `--project-directory DIR` | The folder the file's relative paths start from; the file's own without it |
| `--profile NAME` | A profile to take the services of; may be given several times |
| `--agent URL`, `--token TOKEN` | Another agent, and its API token |
| `--ansi auto\|always\|never` | Colour on what is printed. Without it, on a terminal and not in a file or a pipe; `NO_COLOR` set to anything is `never` |

| `--env-file FILE` | A file of `NAME=value` to read the file's variables from; may be given several times, a later one winning |
| `--dry-run` | Nothing is done, and what would be is said, a line each (`DRY-RUN  would recreate container web`) |
| `--progress plain` | A build's lines as `wslc` prints them, not drawn |

The file's `${NAME}` variables take the values the terminal has for them,
then the ones of `--env-file`, then the ones in the `.env` beside the file.

### Every option Compose has

The command line is Compose's own, whole: a script written for Compose has
its first word changed and runs. So every option Compose has for these
commands is known. The line is read as Compose reads it:

- Before the command stand the options of every command (`-f`, `-p`,
  `--profile`…); after it, its own, before or after the services' names. The
  general ones are taken after the command too, which Compose does not do.
- A letter is its command's: `-v` is the volumes of a `down`, `-t` the
  timeout of a `stop` and the timestamps of a `logs`.
- Letters may be joined, and the last take its value with no space: `-dt 5`,
  `-t5`, `-t=5`. A switch may be given as `--detach=false`.
- `--` ends the options: what follows it is services' names.

Each option gets one of three things:

- **Done**: the ones in the tables above, and for the lists `ps -q`,
  `ps --services`, `ps --format json`, `ls -q`, `ls --format json`,
  `config --services`, `--profiles`, `--images`, `--volumes`,
  `--variables`, `version --short`. `config -q` is Compose's: the file is
  read and judged and nothing of it is printed.
- **Taken, with nothing to do**, since what it asks for is what happens
  anyway or is about a choice this command does not offer: `up
  --quiet-pull`; `build -q`, `--with-dependencies`; `restart --no-deps`; `ps --no-trunc`; `--compatibility`, `--parallel`.
- **Impossible on WSLC**, since `wslc` has nothing for it: said, with exit
  code `2` and nothing done. `build --check`, `--print` and `--ssh`; `exec
  --privileged`; `attach --detach-keys`; `config --resolve-image-digests`
  and `--lock-image-digests`.
- **Let go by, with a warning**, since what comes out is the same: `build
  --builder`, `--memory`, `--provenance`, `--sbom`; `ps --orphans`.

`--format` takes `table` and `json`, and in `ps`, `stats` and `volumes` a
template as Compose's: `{{.Name}}`, `table {{.Name}}\t{{.State}}`, `{{json .}}`,
`{{if eq .State "running"}}…{{else}}…{{end}}`, with `lower`, `upper`, `len`,
`truncate`, `and`, `or`, `not`, `eq` and `ne`. `range` and `with` are refused.

What is refused is what Compose refuses: an option it does not have, one
of another command (`ps --no-cache`), or a command's own before the command
(`-d up`). `--dry-run` is done by every command
that changes something, never let go by: an option that makes a command
harmless cannot be one that is ignored.

**Stopping.** `down` stops each container before it removes it, as Compose
does, so what it runs ends as it should; `-t SECONDS`, in `up`, `down`,
`stop` and `restart`, is what each one is given before it is killed, and
without it, its own time (`stop_grace_period`).

**Only some services.** `up --no-deps web` brings up `web` without the
services it depends on, and starts it though they are not running.

**Until they are ready.** `up --wait` comes back when the services are
running, or healthy when they have a health check, and fails (exit code `1`)
as soon as one ends or is unhealthy, or when `--wait-timeout SECONDS` is over;
the containers are left as they are. One that others wait to end
(`service_completed_successfully`) is ready when it has ended well.

## What it answers

Text for a person on the output, warnings and failures on the error stream,
and an exit code for a script. On a terminal it is in colour, with a mark
before what matters: `▸` a step of the work, `✔` something done, `⚠` a
warning, `✖` a failure or what the file asks for and will not get; the
command a step ran in grey, a table's state in the colour of the state, and
`config` with the file's keys and each line's verdict in theirs. Sent to a
file or to another program, the same words with no colour and no mark.

A build, in a `build` or in an `up`, is drawn on a terminal as Compose
draws it: on the first line how long the builds have taken and how many
steps are done; then a line a step, said by its service (`=> [backend base
2/12] RUN …`); the step under way in bold with its time running and the
last lines it printed in grey under it; a finished one in blue with the
time it took, `CACHED` before one taken from an earlier build; a failed one
in red, followed by what it printed; and at the end each image with its
tick. While the builds last they are a piece of the screen drawn again in
its place, the first line and under it the last ones the window has room
for; once they are over the whole of it is printed, to scroll back through. It is made from what
`wslc build --progress plain` prints, which says when a step begins and
not when it ends or how long it took: the times are counted by
`wslc-compose` between one step's line and the next, as it reads the job's
log four times a second. Sent to a file, the build's lines go as `wslc`
printed them.

The exit code: `0` done, `1` the agent refused, failed or
did not answer, `2` the command line asks for something it does not have,
`130` stopped with Ctrl+C.

Ctrl+C during an `up` cancels the work on the agent, as the cross of the
project's row does, and waits for the agent to say it stopped; a second one
comes back at once and leaves it to the agent. Once the containers are up
and their logs are being shown (an `up` without `-d`), Ctrl+C stops the
containers, as it does under Compose, and a second one leaves them running
and comes back. During a `logs -f` it only ends the following.

While logs are followed (an `up` without `-d`, a `logs -f`), an answer the
agent fails to give is asked for again every second. After five failures in
a row the command gives up with exit code `1`, and says that it stopped no
container and that `wslc-compose logs -f` goes back to the logs.

An `up` without `-d` that could not start every container says which one
and why, and then shows the logs of the ones that are running, the failed
one's line among them, as it would have had they all come up. It comes back
only when none of them runs. Its exit code is still `1` when those
containers end by themselves, and `130` when Ctrl+C stopped them. A project that fails to come
up leaves no row behind on the Containers page: its whole log was printed
where it was asked for.

## Not there yet

Compose on WSLC is new, and this is what it still lacks. We are working on
it; none of it fails in silence, each is said where it is met.

**Commands.** `bridge`, `commit`, `pause`, `publish` and `unpause` cannot be
done on WSLC, and each says why. All the others are there.

**Options.** The ones listed above
([Every option Compose has](#every-option-compose-has)).

**In the file.** `secrets` and `configs`, `pull_policy`, and a `volumes`
entry of type `tmpfs` in the long form (the short `tmpfs:` key is taken).
`config` names each of them on its line, as it does everything else that is
not taken.

**From an AI agent.** Over MCP a Compose file can be read and judged
(`parse_compose`); bringing a project up or down (`compose_up`,
`compose_down`, `list_projects`, behind the approval gate) is not written
yet.

**On the Containers page.** A project's group can be cut by the pager, the
list sorted by a column is flat, the group's tick does not tick its
containers, and there is no Export of a project.

What will not come from us is what `wslc run` has no flag for
(`privileged`, `devices`, `network_mode: host` and the others): the list,
and why, is in [emulate.md](emulate.md#cannot-be-done). `config` names them
before anything runs.
