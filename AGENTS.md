# Instructions for all agents working on Orbit

This project is a public fork that other people install on their own computers. These rules apply to every agent and
every change.

## A fix only counts if it works for everyone who installs Orbit

A problem that is solved only on the developer's computer is **not solved**. Whatever makes the fix work has to be in
this repository and reach users through a normal installation.

- **No local workarounds.** Don't solve a problem by adding scripts, services, KWin scripts, config files, packages or
  settings by hand on the development computer. What is needed belongs in Orbit's code, or in
  `linux/packaging/install.sh` (and is removed again by `uninstall.sh`).
- **Same result on every path.** If a feature can be set up in more than one way (`install.sh`, `install.sh --default`,
  the switch in Settings), each of them must set up the same thing.
- **Nothing tied to one computer.** No fixed user names, home paths, process ids or assumptions about what else is
  installed or running. Other desktops also differ the other way round: a clean test session can hide problems that
  only show up on a desktop with other scripts and apps running. Test both.
- **New dependencies** are bundled in the release, or listed in `linux/README.md` with a sensible fallback when missing.
- **Limits are stated.** If something works only on certain desktops (for example KDE Plasma), say so to the user and
  in the README, and make sure it does no harm elsewhere.

## Before calling something fixed

1. Build the release from the repository's content only (a fresh clone or `git archive`) with
   `linux/build-release.sh`.
2. Install that archive with its own `install.sh` into an empty home folder, in an isolated session, never over the
   developer's own settings. `install.sh` ends running Orbit processes, so use a separate PID namespace (`bwrap`).
3. Reproduce the original problem there and check that it is gone.
4. Tell the user what was tested this way and what was not.
