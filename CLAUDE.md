# CLAUDE.md

Guidance for Claude Code when working in this repository.

## What this is

**Shiny.Extensions** — a set of standalone .NET libraries (most ship as source generators) that are independent of the main Shiny client stack. Repo: `https://github.com/shinyorg/extensions`. Packages are AOT/trim-clean where possible (`IsAotCompatible` is on for shipping libraries; source generators target `netstandard2.0`).

- Target framework: `net10.0` (see `Directory.Build.props`, `BaseTargetFramework`).
- Versioning: from git tags, not the repo - there is no `version.json` / Nerdbank.GitVersioning. See [Releasing](#releasing).
- Packages are produced on `Release` builds (`GeneratePackageOnBuild`).

## Layout

- `src/` — shipping libraries (each has a matching `*.SourceGenerators` project where relevant)
- `tests/` — xUnit test projects (`*.Tests`) plus Reflector benchmarks
- `samples/` — runnable samples (`Sample`, `Sample.Maui`, `Sample.CopilotConsole`, `Reflector`)
- `skills/` — Claude Code skills shipped by this repo's plugin (`.claude-plugin/`)
- `readme.md` — the NuGet/GitHub readme (also packed via `PackageReadmeFile`)

## Build & test

```bash
dotnet build Build.slnf          # build the shipping set
dotnet test Extensions.slnx      # run all test projects
```

## Library ↔ docs ↔ skill map

Every shipping library has a documentation area and (almost always) a local skill. When you change a library, the readme, its skill, and its docs must move together — see the workflow rules below.

| `src/` project | Docs area (`~/Desktop/dev/documentation/src/content/docs/`) | Skill (`skills/`) |
| --- | --- | --- |
| `Shiny.Extensions.DependencyInjection` | `di/` | `shiny-di` |
| `Shiny.Extensions.Reflector` | `reflector/` | `shiny-reflector` |
| `Shiny.Extensions.Serialization` | `serialization/` | `shiny-serialization` |
| `Shiny.Extensions.Stores` | `stores/` | `shiny-stores` |
| `Shiny.Extensions.MauiHosting` | `mauihost/` | `shiny-maui-hosting` |
| `Shiny.Extensions.BlazorHosting` | `blazorhost/` | `shiny-blazor-hosting` |
| `Shiny.Extensions.Reactive` | — | — |

The docs live in an Astro/Starlight site at `~/Desktop/dev/documentation` (source, not the built `shinyorg.github.io`). The sidebar/menu is defined in `~/Desktop/dev/documentation/src/sidebar-topics.mjs`.

## Workflow rules (always apply when changing a library)

When you fix or add behavior in any `src/` library, do **all** of the following as part of the same change — do not stop at the code:

1. **Update `readme.md`** — keep the repo/NuGet readme accurate for the change.
2. **Update the local skill** in `skills/<skill>/SKILL.md` for the matching library (see map above) so the generated guidance matches the new behavior, attributes, APIs, and triggers.
3. **Update the Shiny docs** at `~/Desktop/dev/documentation` — edit the matching docs area's `.mdx` content to reflect the fix/behavior.
4. **New feature → add a menu node** in `~/Desktop/dev/documentation/src/sidebar-topics.mjs` under the correct library entry (a new page link). Existing-behavior fixes don't need a new node.
5. **Add a release note** in the matching `…/release-notes.mdx` — rules below.

## Release notes

Release notes live at `~/Desktop/dev/documentation/src/content/docs/<area>/release-notes.mdx`.

**Format** (newest first):

```mdx
## v5                                  ← grouped by major version
### 5.1 - June 14, 2026                ← Major.Minor (append .Patch only when non-zero, e.g. 1.3.1)
<RN type="feature">Description</RN>
<RN type="enhancement">Description</RN>
<RN type="fix" breaking={true}>Description</RN>
<RN type="fix" githubNumber={1}>Description (links the GitHub issue/PR)</RN>
```

`type` is one of `feature | enhancement | fix | chore`. Add `breaking={true}` for breaking changes. The `<RN>` component is imported at the top of each file: `import RN from '/src/components/ReleaseNote.astro';`.

**Which version to use:** the next release - the one that hasn't been tagged yet. Its heading is `### <Major.Minor> - TBD` (append `.Patch` only when non-zero) and it sits at the top, under `## v{major}`.

**Where to put the note:**

- If a `### <version> - TBD` heading exists at the top of the file → append the new `<RN>` line to it.
- If not (the top entry already has a date, so it shipped) → create the next version's entry with the date set to **`TBD`**: bump the patch for fixes, the minor for features, and the major only when that's the planned release (currently **v7**).
- Create the `## v{major}` group heading too if this is the first entry for a new major version.
- When a release is tagged, its `TBD` headings (in every area that has one) get promoted to the release date (`2026-06-14` form → `June 14, 2026`).

## Releasing

`main` is the only working branch (`v6` and older are left as they are). Versions come from git tags:

- Push a `v7.0.0` (or `v7.0.0-beta.1`) tag on a `main` commit, or run the **Release** workflow by hand with a version (it creates the tag). `release.yml` runs every `tests/*.Tests` project, builds `Build.slnf` with `-p:Version=<tag>`, pushes every package (`.nupkg` + `.snupkg`) to NuGet (trusted publishing) and creates a GitHub release with generated notes. A `-suffix` makes both prerelease. Every package ships at the same version.
- **CI** (`ci.yml`) tests and builds every push / PR to `main` the way a release does, and publishes nothing. Its runner and toolchain pins match `release.yml` - bump them together.
- Both run on GitHub's `windows-latest` image: `Directory.Build.props` only produces the `-windows` targets on a Windows host, and nothing here needs Xcode.
- `skills/` syncs to shinyorg/skills only as the last job of a release (`release.yml` calls `sync-skills.yml`), so the published skills always match a shipped version. Run **Sync Skills** by hand to re-sync without releasing.
- Untagged builds are `0.0.0-dev` (`Directory.Build.props`).
