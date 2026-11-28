# Docker Desktop Extended

A desktop app for managing **several Docker engines at once**. It reads the same
[docker contexts](https://docs.docker.com/engine/manage-resources/contexts/) the `docker` CLI
uses, so every engine you can reach with `docker --context <name>` shows up here: local Docker
Desktop, remote hosts over SSH, TCP/TLS daemons and Unix sockets. You can view them one at a
time or merged into a single list.

Built with C# / .NET 10 and [Avalonia](https://avaloniaui.net/), so it targets Windows, Linux and
macOS. Day-to-day development and testing has been on Windows.

## Features

- **Contexts.** A sidebar picker switches between one context and *All contexts*. Each context
  shows its connection state (online, offline or checking), the docker CLI's current context, and
  its running/total containers. Two contexts that point at the same engine are detected and shown
  only once in merged views.
- **Manage contexts.** Use **Settings → Contexts** to add, edit or remove contexts, make one the
  docker CLI's current context, or reload them from disk. Changes go through the `docker` CLI, so
  your terminals see them too, and changes made in a terminal show up here on their own.
- **Containers.** Compose projects are grouped as collapsible rows. Columns show CPU %, memory
  usage/limit and memory %. You can start, stop, restart and remove containers, one at a time or
  in bulk with checkboxes. Columns can be sorted, resized and reordered.
- **Logs, shell and files.** The bottom pane has three tabs for the selected container:
  - **Logs:** a live log stream.
  - **Shell:** an interactive terminal (`docker exec`).
  - **Files:** a file browser where you can upload, create, edit, rename, download and delete.
    Edits keep each file's owner and permissions.
- **Images.** Pull and remove images, and prune dangling ones. Click an image to see its layers
  and the Dockerfile step that created each one.
- **Volumes.** Calculate volume sizes on demand, see which containers use each volume, remove
  volumes and prune anonymous ones.
- **Networks.** Create, remove and prune networks, and see which containers are attached to each.
- **Builds.** Build history from `docker buildx history`, the full log of any build, build-cache
  size per engine, and cache pruning.
- **Logs page.** Combine the logs of up to 12 containers, across contexts, into one time-ordered,
  colour-tagged stream with a filter box.
- **Live updates.** Lists update from Docker events as things change. CPU and memory refresh every
  10 seconds.
- **Remembers your layout.** Window size and position, sidebar width, column widths and order,
  sorting, the last page and the last context are restored on the next run.
- Light and dark themes that follow the system setting.

## Requirements

- **.NET 10 SDK** to build and run.
- **The `docker` CLI on your `PATH`.** It's used to add, edit, remove and switch contexts. Build
  history also needs **buildx 0.23 or newer**.
- **An OpenSSH client** for `ssh://` contexts. Connections run
  `ssh -o BatchMode=yes -T <host> docker system dial-stdio`, so key-based login must already work
  without a prompt, the same as for `docker --context <name>`.

Everything else (listing, logs, exec, files, images, volumes, networks, events) talks to each
engine's API directly.

## Build and run

```powershell
dotnet build DockerDesktopExtended.slnx
```

```powershell
dotnet run --project src/DockerDesktopExtended.App
```

```powershell
dotnet test DockerDesktopExtended.slnx
```

## Downloads

Each [GitHub release](https://github.com/jerhemy/docker-desktop-extended/releases) has
self-contained builds (no .NET install needed):

| Platform | File |
| --- | --- |
| Windows x64 / Arm64 | `DockerDesktopExtended-<version>-win-x64.zip` / `-win-arm64.zip` |
| Linux x64 / Arm64 | `DockerDesktopExtended-<version>-linux-x64.tar.gz` / `-linux-arm64.tar.gz` |
| macOS Apple silicon / Intel | `DockerDesktopExtended-<version>-osx-arm64.zip` / `-osx-x64.zip` (an `.app` bundle) |

The macOS app is only ad-hoc signed, not notarized, so Gatekeeper blocks the first launch.
Right-click the app and choose **Open**, or run `xattr -dr com.apple.quarantine "Docker Desktop Extended.app"`.

To build the same packages locally (macOS packages only build on a Mac):

```powershell
./build/package.ps1 -Version 0.0.0-local -Runtime win-x64
```

## Commits and releases

Commit messages follow [Conventional Commits](https://www.conventionalcommits.org/), and
[semantic-release](https://semantic-release.gitbook.io/) turns them into versions:

| Commit | Release |
| --- | --- |
| `fix: ...`, `perf: ...` | patch (1.2.**3**) |
| `feat: ...` | minor (1.**3**.0) |
| `feat!: ...` or a `BREAKING CHANGE:` footer | major (**2**.0.0) |
| `docs:`, `chore:`, `refactor:`, `test:`, `ci:`, `build:`, `style:` | no release |

Run `npm install` once after cloning. It installs a git hook that rejects commit messages that
don't follow the format (needs Node.js 22.14 or newer).

On every push to `main`, the [Release workflow](.github/workflows/release.yml) works out the next
version, tests and packages the app on Windows, Linux and macOS, then tags `v<version>`, publishes
a GitHub release with the archives and release notes, and commits the updated `CHANGELOG.md`.
Pull requests run the same build plus a check of their commit messages and title.

## Where things are read and stored

| What | Where |
| --- | --- |
| Contexts | The docker CLI's config folder: `$DOCKER_CONFIG`, else `~/.docker` (`contexts/meta`, `contexts/tls`, `config.json`) |
| Current context | Same rules as the CLI: `DOCKER_CONTEXT`, then `currentContext` in `config.json`, then `default` |
| The `default` context | `DOCKER_HOST`, or the platform's local engine |
| App settings | `%APPDATA%\DockerDesktopExtended\settings.json` on Windows, `~/.config/DockerDesktopExtended/` on Linux, `~/Library/Application Support/DockerDesktopExtended/` on macOS |

The app doesn't keep its own list of engines: what's in your docker config is what you see.

## Project layout

```
DockerDesktopExtended.slnx
src/
  DockerDesktopExtended.Core/      Engine and context logic, no UI
    Contexts/                      Reading the context store; docker context create/update/rm/use
    Engine/                        Engine API client, transports (named pipe, Unix socket,
                                   TCP/TLS, SSH), models, logs, exec, files, build history
    Settings/                      settings.json load/save
  DockerDesktopExtended.App/       Avalonia desktop app (MVVM with CommunityToolkit.Mvvm)
    ViewModels/                    One view model per context, page and row type
    Views/                         Main window, title bar, Settings and other dialogs
    Terminal/                      Connects the terminal control to a docker exec session
tests/
  DockerDesktopExtended.Core.Tests/   xUnit tests for the Core library
```

## Built with

- [Avalonia](https://avaloniaui.net/) 12 with the Fluent theme and DataGrid
- [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet)
- [Iciclecreek.Avalonia.Terminal](https://www.nuget.org/packages/Iciclecreek.Avalonia.Terminal)
  for the shell tab
- Icons from [Material Design Icons](https://pictogrammers.com/library/mdi/) (Apache 2.0)

## Not yet tested

These work in principle but haven't been checked against a real setup:

- TLS (`tcp://` with certificates) contexts
- Reconnecting after a remote engine restarts
- Creating overlay networks
- Pulling from private registries that need a login
- Running prune from the app

Docker and Docker Desktop are trademarks of Docker, Inc. This project is not affiliated with
Docker, Inc.
