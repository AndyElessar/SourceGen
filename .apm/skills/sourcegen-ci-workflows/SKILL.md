---
name: sourcegen-ci-workflows
description: "Use when: creating or modifying SourceGen GitHub Actions workflows (`.github/workflows/`) — CI build/test, pack, NuGet Trusted Publishing (OIDC), GitHub releases, or nbgv versioning configuration."
argument-hint: "workflow change: add workflow, fix pipeline, update publish config, etc."
user-invocable: true
---

# SourceGen CI Workflows

To run an actual release (set version, tag, push, monitor), use the `sourcegen-release-commands` skill instead.

## Workflows

| Workflow | Type | Trigger |
|---|---|---|
| `ioc.ci.yml`, `ioc.cli.ci.yml` | CI | push to `main` + `paths` filters (`*.md` excluded), `workflow_dispatch` |
| `ioc.publish.yml`, `ioc.cli.publish.yml` | Publish | tags `ioc-v*`, `ioc-cli-v*` |
| `docs.yml` | Docs site (GitHub Pages) | push to `main` + `paths: docs/**`, `workflow_dispatch` |
| `ioc.benchmark.nativeaot.yml` | Native AOT runtime benchmark, shaped like the generator benchmark: a `plan` job picks the base (merge commit's first parent for pull requests, the previous commit on `main`, the previous `ioc-v*` tag for a release tag, `main`'s merge base for a manual run) and skips updates of unused packages, one `measure` job per benchmark class runs the base and head on its runner, and `nativeaot-benchmark` compares them with the generator benchmark's comparer, using the `*_MSDI` baselines as runner drift control; fails on >5% allocation regression or a removed benchmark unless the PR has the `benchmark-accept-nativeaot-allocation` label | `pull_request` (incl. `labeled`/`unlabeled`) + push to `main` with `paths` filters (`*.md` excluded), tags `ioc-v*`, `workflow_dispatch` |
| `ioc.benchmark.generator.yml` | Generator and analyzer benchmark: a `plan` job skips updates of packages the benchmarks do not use, one `measure` job per benchmark class (three shards of scenario groups for `GeneratorBenchmarks`) runs the base (merge commit's first parent) and head on its runner, alternating by scenario group, and `generator-benchmark` compares them; fails on >5% allocation regression (>10% for `AnalyzerBenchmarks`) or a removed benchmark unless the PR has the `benchmark-accept-allocation` label, or on a failed or allocation-less head result | `pull_request` (incl. `labeled`/`unlabeled`) + push to `main` with `paths` filters (`*.md` excluded), `workflow_dispatch` |
| `ioc.benchmark.generator.comment.yml` | Posts one comment per benchmark (generator, NativeAOT) and pull request head commit, updates it on re-runs, and collapses that benchmark's comments of earlier commits as outdated | `workflow_run` of the generator and NativeAOT benchmarks |

Read the existing workflow (and a sibling of the same type) before editing; mirror its structure.

## Key Configuration

| Setting | Value |
|---|---|
| Runner | `ubuntu-latest` |
| .NET SDK | Build jobs (except the CLI build jobs): `actions/setup-dotnet` with `global-json-file: global.json` (.NET 11) and `dotnet-version: '10.0.x'` for the .NET 10 test runtime; publish-only jobs use .NET 10. The benchmark comment job runs only a file-based script on the `global.json` SDK's runtime, so it has no `dotnet-version` |
| Workflow env | `DOTNET_NOLOGO`, `DOTNET_SKIP_FIRST_TIME_EXPERIENCE`, `DOTNET_CLI_TELEMETRY_OPTOUT` = `true` |
| Artifact retention | `retention-days: 7` |
| Target frameworks | Projects target `net10.0` and `net11.0` (samples, `SourceGen.Ioc.Cli` and its tests `net11.0` only, so the CLI build jobs have no `dotnet-version`), so `dotnet run` and `dotnet publish` need `-f <tfm>`. Tests and AOT tests run on both; benchmarks run on `net10.0` |
| Tests | `dotnet run --project <test.csproj> -c Release --no-build -f <tfm>` for each target framework (TUnit) |

## Rules

- **Triggers**: CI workflows use `paths`; publish workflows use project tag prefixes.
- **Action versions**: pin an explicit stable **major** tag (e.g. `@v7`) and match the major already used elsewhere in the repo; never `@latest`, a branch ref, or mixed majors for the same action.
- **Publish shape**: jobs `build -> publish -> release`. `ioc.publish.yml` also has `aot-test`, which runs beside `build`.
  - `build`: restore, build `-c Release`, run tests, pack to `./artifacts`, upload artifact.
  - `aot-test` (`ioc.publish.yml` only): publishes and runs the AOT tests for each target framework, the same as in `ioc.ci.yml`. Change both together.
  - `publish`: `needs: build` (`needs: [build, aot-test]` in `ioc.publish.yml`), `if: startsWith(github.ref, 'refs/tags/')`, `permissions: id-token: write`, `environment: nuget-publish`, `NuGet/login@v1` with `user: ${{ secrets.NUGET_USER }}`, then `dotnet nuget push ... --skip-duplicate` using the login step's temporary key.
  - `release`: `needs: publish`, `contents: write`, `gh release create` from the downloaded artifacts.
- **Permissions**: least privilege per job (`contents: read` by default).

## Security Red Lines

- Use NuGet [Trusted Publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing) (OIDC) only — never long-lived API keys. `NUGET_USER` is the nuget.org profile name, not a key.
- Never remove the tag-based publish gate, `id-token: write`, `NuGet/login@v1`, or `environment: nuget-publish` from publish jobs.
- Never use `pull_request_target`. Pull request feedback that needs a write token goes through a separate `workflow_run` workflow that only reads artifacts from the pull request run as data, validates them, and requires the pull request head SHA and repository to match the triggering run.

## Changes That Need User Confirmation

New workflows; trigger, tag, or branch changes; environment, runner, or SDK changes; `NUGET_USER` changes.

## Versioning

Tag prefixes, `version.json`, and `publicReleaseRefSpec` rules live in the `sourcegen-release-commands` skill.

## Verification Checklist

- [ ] YAML parses; path filters and tag patterns are correct
- [ ] Action versions pinned to stable majors consistent with the repo
- [ ] Publish job: OIDC, `id-token: write`, `NuGet/login@v1`, `environment: nuget-publish`, `--skip-duplicate`
- [ ] Job dependencies (`needs`) and per-job permissions are correct
- [ ] Manual follow-ups listed (nuget.org Trusted Publisher, GitHub environment, secrets, tags)
