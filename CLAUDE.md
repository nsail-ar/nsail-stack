# NSail Stack

A framework for modular monoliths on .NET 11: messaging, data, security, and the Blazor and
React clients, with Roslyn source generation deriving the endpoints, wiring and typed clients
from each message. Products build on it from the NuGet packages this repository publishes; the
Stack names no product and references none.

The architecture is strict and it is written down, in this repository's own Claude Code plugin:
[plugins/nsail-stack/doctrine/](plugins/nsail-stack/doctrine/). **Read the page for the area you
are about to touch before you edit anything** — the routing table is
[plugins/nsail-stack/skills/doctrine/SKILL.md](plugins/nsail-stack/skills/doctrine/SKILL.md),
and it is the same table a product's builder reads through the plugin. A change to a rule
changes its page here, in the same pull request as the code.

## The plugin

`plugins/nsail-stack/` is what a product installs to read this doctrine and use the Stack's
skills (`doctrine`, `new-message`, `new-mapping`, `new-icon`, `convert-to-nsload`,
`test-harness`); [.claude-plugin/marketplace.json](.claude-plugin/marketplace.json) lists it. A
product pins it at the same `v*` tag as the packages it compiles against, so the pages it reads
describe the code it runs — which is why a page changes in the pull request that changes the
code, and why a merge that touches only pages publishes nothing on its own: the next release
carries it. Pages and skills name kit and app files as examples: those live in the products, not
here, and a page about the products' own entities (the org map) lives with them.

## Non-negotiables

- **Concision.** Comments and docs say what carries weight and stop.
- **Docs state the current rule and its why** — never who ruled it or when (git has that), and
  never a value that lives in config: name the file that holds it instead.
- **Comments.** Never narrative or temporal — nothing about how the code used to be, what a
  change did, or a session decision. XML `<summary>` only on the public API and only where the
  name is not enough. Inline comments only for invisible constraints. Full rule in
  [structure.md](plugins/nsail-stack/doctrine/structure.md).
- **Method bodies use braces, never `=>`.** Properties may keep `=>`.
- **No vendor types in a public NSail API.** A page never names a `Mud*` type.
- **An area's README is its configuration reference** (`src/Stack/<Area>/README.md`, linked from
  the root README): a change to a package's registration calls or options changes it in the same
  pull request.
- **Nothing is written that can be derived** — routes, localization keys and URLs come from the
  route table and `MetadataProvider`.
- **No product in the Stack.** Nothing here references a kit or an app, or names one in code.
- **New source files carry the license header** (`SPDX-License-Identifier: MIT` and the
  copyright line every file here opens with).

## Build, test, release

```
npm install
dotnet build NSail.sln
dotnet test NSail.sln
```

The data tests need PostgreSQL on `localhost`, user `postgres` or the one `PGUSER` names,
password in `PGPASSWORD`. The browser tests install the Chromium of their Playwright pin themselves.
`src/Stack/Sample` is the example app ([sample.md](src/Stack/Sample/docs/sample.md)).

Every merge to `main` publishes every Stack project to the organization's GitHub Packages feed
and tags the commit `v<version>` ([.github/workflows/ci.yml](.github/workflows/ci.yml)); a
product takes a change by bumping its pin, and restores from that feed. nuget.org and npm are the
public shelf: the same workflow puts a version there once a product has released on it, so no
build of ours waits for them, and then opens a story in the monorepo when its Site has fallen
behind npm ([.github/react-packages-behind.sh](.github/react-packages-behind.sh)). Pull requests
build, test and pack, and publish nothing; one that changes only `.md` files reports the check
without building, and a push of only `.md` files to `main` does not release.
