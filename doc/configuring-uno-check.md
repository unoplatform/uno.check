---
uid: UnoCheck.Configuration
---

# Configuring Uno-Check

## Running Uno-Check in a CI environment

It is possible to run Uno-Check to setup your build environment in a repeatable way by using the following commands:

## [**Windows**](#tab/windows)

```bash
dotnet tool install --global Uno.Check --version 1.29.4
uno-check -v --ci --non-interactive --fix --skip vswin --skip androidemulator --skip androidsdk
```

## [**macOS**](#tab/macos)

```bash
dotnet tool install --global Uno.Check --version 1.29.4
uno-check -v --ci --non-interactive --fix --skip xcode --skip androidemulator --skip androidsdk
```

## [**Linux**](#tab/linux)

```bash
dotnet tool install --global Uno.Check --version 1.29.4
uno-check -v --ci --non-interactive --fix --skip androidemulator
```

***

Pinning uno.check to a specific version will allow to keep a repeatable build over time, regardless of the updates done to Uno Platform or .NET. Make sure to regularly update to a more recent version of Uno.Check.

> [!TIP]
> You can use `dotnet package search uno.check` to search for the latest version of uno.check.

## Running in read-only mode on Windows

In restricted environments, it may be required to run uno-check to determine what needs to be installed without privileges elevation, without fixing the issues found.

In order to do so, use the following command:

```bash
cmd /c "set __COMPAT_LAYER=RUNASINVOKER && uno-check"
```

## Command line arguments

The following command line arguments can be used to customize the tool's behavior.

### `--target` Choose target platforms

Uno Platform supports a number of platforms, and you may only wish to develop for a subset of them. By default, the tool runs checks for all supported platforms. If you use the `--target` argument, it will only run checks for the nominated target or targets.

So, for example, the following will only check your environment for web and Linux development:

```bash
uno-check --target wasm --target linux
```

> [!NOTE]
> When specifying multiple target platforms, each element must be preceded by --target.
> It is not possible to list multiple values without this prefix.

Supported target platforms and their `--target` values:

| Target Platform  | Input Values                                  |
|------------------|-----------------------------------------------|
| WebAssembly      | `web`, `webassembly`, `wasm`                  |
| iOS              | `ios`                                         |
| tvOS             | `tvos`                                        |
| Android          | `android`, `droid`                            |
| Mac Catalyst     | `macos`                                       |
| SkiaDesktop      | `skiadesktop`, `skia`, `desktop`, `linux`     |
| WinAppSDK        | `winappsdk`, `wasdk`                          |
| Windows          | `windows`, `win32desktop`, `win32`            |
| All Platforms    | `all`                                         |

> [!NOTE]
> `macos` selects the Mac Catalyst head, which Uno Platform 7 removed. With Uno Platform 7, macOS apps use the desktop head: use `--target desktop`.

### `-m <FILE_OR_URL>`, `--manifest <FILE_OR_URL>` Manifest File or Url

The manifest file is used by the tool to fetch the latest versions and requirements.
The default manifest is hosted at: `https://raw.githubusercontent.com/unoplatform/uno.check/main/manifests/uno.ui.manifest.json`

Use this option to specify an alternative file path or URL to use.

```bash
uno-check --manifest /some/other/file
```

### `-f`, `--fix` Fix without prompt

You can try using the `--fix` argument to automatically enable solutions to run without being prompted.

```bash
uno-check --fix
```

### `-n`, `--non-interactive` Non-Interactive

If you're running on CI, you may want to run without any required input with the `--non-interactive` argument.  You can combine this with `--fix` to automatically fix without prompting. If a newer uno-check is available, it's reported and the run continues, without the update prompt.

```bash
uno-check --non-interactive
```

### `--pre`, `--preview`, `-d`, `--dev` Preview Manifest feed

This uses a more frequently updated manifest with newer versions of things more often. If you use the pre-release versions of Uno.UI NuGet packages, you should use this flag.

The manifest is hosted by default here: [uno.ui-preview.manifest.json](https://raw.githubusercontent.com/unoplatform/uno.check/main/manifests/uno.ui-preview.manifest.json)

```bash
uno-check --pre
```

### `--pre-major`, `--preview-major`

This generally uses the preview builds of the next major version of .NET available.

It currently installs the same .NET 11 SDK and workload versions as the default channel, without Mac Catalyst. Only Uno Platform 7 and later support the next .NET major, and Uno Platform 7 removed the Mac Catalyst head, so this channel installs no Mac Catalyst workload and uses `maui-android` and `maui-ios` instead of `maui`, which also installs Mac Catalyst. uno-check doesn't uninstall workloads, so a machine set up by an earlier version of this channel keeps `maui` and `maccatalyst`. Since `maui` includes `maui-android` and `maui-ios`, a machine that has `maui`, such as one set up by the default channel, passes this channel's checks for them. For Uno Platform 7 projects, use the default channel.

The manifest is hosted by default here: [uno.ui-preview-major.manifest.json](https://raw.githubusercontent.com/unoplatform/uno.check/main/manifests/uno.ui-preview-major.manifest.json)

```bash
uno-check --pre-major
```

### `--dev-manifest` (alias: `--main`) Development manifest channel

This uses the latest manifest from the `main` branch of the
`uno.check` repository.

The manifest is hosted by default here:
[uno.ui.manifest.json](https://raw.githubusercontent.com/unoplatform/uno.check/main/manifests/uno.ui.manifest.json)

If the remote manifest cannot be loaded (for example due to network
restrictions), `uno-check` falls back to the embedded stable manifest and prints a warning.

```bash
uno-check --dev-manifest
```

### `--ci` Continuous Integration

Uses the dotnet-install powershell / bash scripts for installing the dotnet SDK version from the manifest instead of the global installer.

In CI mode, manifest/tool support validation runs in strict mode. In this mode,
the command fails fast if the manifest omits `check.toolVersion`, if
`check.toolVersion` has an invalid format, or if the current `uno-check`
version is older than the manifest minimum tool version, and prints an explicit
error or update message.

```bash
uno-check --ci
```

### `--dotnet-sdk-version <VERSION>` .NET SDK used for workloads

uno-check checks and installs the .NET workloads with a single installed .NET SDK, because workloads are recorded per SDK feature band. The SDK is, in order:

1. The one given with `--dotnet-sdk-version`. It must be installed and of the same .NET version (major and minor) as the manifest's SDK, otherwise uno-check reports an error.
2. The one the `global.json` that applies to the working directory resolves to, as `dotnet --version` reports it there (also for a `global.json` without `sdk.version`, such as one with only `allowPrerelease`). It must be in the SDK root uno-check manages (`--dotnet`), as workloads are recorded per installation. If it is of another .NET version than the manifest (for example a `global.json` for .NET 10 with a manifest for .NET 11), uno-check warns and uses the manifest's SDK instead: update `global.json` to the .NET version of the manifest, or use a manifest that targets the .NET version of `global.json` (`--manifest`).
3. The newest installed SDK that is of the manifest's .NET version and not older than the manifest's SDK. If there is none, the newest installed SDK, with a warning.

The `DOTNET_SDK` and `DOTNET_SDK_VERSION` variables that uno-check sets for the checkups that follow are outputs; setting them beforehand has no effect. Run uno-check from the directory of the project to honor its `global.json`.

```bash
uno-check --dotnet-sdk-version 10.0.404
```

### `-s <ID_OR_NAME>`, `--skip <ID_OR_NAME>` Skip Checkup

Skips a checkup by name or ID as listed in `uno-check list`.

> [!NOTE]
> If any other checkups depend on a skipped checkup, they will be skipped too.

```bash
uno-check --skip openjdk --skip androidsdk
```

### `--only <CHECKUP_ID>` Run only specific checkups

Runs only the nominated checkup(s), plus any checkups they require. Use the argument multiple times for multiple checkups. Checkup ids (not display names) are listed by `uno-check list`; ids match exactly, case-insensitively.

```bash
uno-check --only openjdk
uno-check --fix --only androidsdk --non-interactive
```

> [!NOTE]
> An id that matches no checkup fails the run: the unknown ids are listed on stderr and the exit code is non-zero, so a typo can never produce a passing empty run.

> [!NOTE]
> With `--fix --non-interactive`, only the checkups named by `--only` are auto-fixed. Dependency checkups pulled into the run are examined for context but never fixed — a fix (and any elevation it needs) always corresponds to the checkup the caller requested. Interactive runs still confirm each fix individually.
> Consequently, a host fixing several items in one child must name every selected id (`--only a --only b …`) instead of relying on a dependency to pull the rest in — which also keeps authorization prompts to exactly the items the user selected. A full-run `--fix` without `--only` still fixes everything it examines.

### `--json` Structured JSONL output

Emits machine-readable JSONL on stdout — one JSON event per line (`run_started`, `checkup_started`, `checkup_progress`, `checkup_result`, `fix_started`, `fix_progress`, `fix_result`) ending with a final `report` event containing the full results and summary. The `report` event is emitted on every exit path — including cancellation and early failures — so consumers can treat it as the end-of-stream marker. Human-readable output moves to stderr so stdout stays pure JSONL. Implies `--non-interactive`.

Intended for host applications, CI pipelines, and AI agents that embed uno-check. The event schema is documented in the repository under `specs/003-structured-json-output`.

A failing check that can be repaired carries a `fix` object: `auto_fixable` says the fix can be run, `args` is the argument vector to run it with, and `requires_elevation` says whether running it needs administrator/root rights — so a host only elevates the fixes that actually need it (installing workloads into a machine-wide SDK, enabling Hyper-V, the long-path registry key) and leaves user-scoped ones (templates, the Uno SDK restore, a user-local SDK, Android SDK packages) unelevated. It is conservative: anything not known to be user-scoped reports `true`.

```bash
uno-check --json --target wasm > results.jsonl
```

### `--json-file <PATH>` Structured output to a file

Writes the same JSONL events to a file. Useful when stdout cannot be captured — for example an elevated child process on Windows, whose stdout cannot be redirected across the elevation boundary. Can be combined with `--json` or used alone. Implies `--non-interactive`.

The path must not already exist: uno-check only writes files it creates itself (`FileMode.CreateNew`), refusing pre-existing files and symlinks (junctions or links in parent directories are not detected, which is why the directory should be private to the launching user). If the path cannot be created and no other sink was requested, the run exits immediately with `-1` rather than running without output. Pass a fresh path per run — ideally in a directory only the launching user can write — and delete it when done.

```cmd
uno-check --fix --only androidsdk --json-file "%TEMP%\uno-check-run-1234.jsonl"
```

### `--correlation-id <ID>` Correlate structured-output runs

Structured-output events carry a `correlation_id`, newly generated per run by default. A host that launches uno-check child processes (for example an elevated per-item fix) passes its own id so the parent run and the child report as one logical run.

```cmd
uno-check --fix --only androidsdk --json-file "%TEMP%\uno-check-fix-1234.jsonl" --correlation-id 6f2c1b6e
```

### `--caller <NAME>` Name the host that launched the run

A host application that runs uno-check for its users, such as an IDE extension or Uno Platform Studio, can name itself so that its runs can be told apart from runs a developer typed. The name is used for telemetry only and changes nothing about the checks.

The name is sent to Uno Platform telemetry as given, so use a product name, never a user, machine or organisation name. It is lowercased, and must start with an ASCII letter or digit and contain only ASCII letters, digits, `.`, `_` and `-`, up to 32 characters. Any other value (for example `_studio` or `studio-é`), and the reserved names `none`, `other` and `unknown`, is recorded as `other`. When `--caller` is omitted, the `UNO_CHECK_CALLER` environment variable is used.

```
uno-check --json --non-interactive --caller my-extension
```

Fix arguments in structured output replay the caller, whether it came from `--caller` or `UNO_CHECK_CALLER`, so a fix the host launches reports the same caller even when it runs elevated without the environment. A value recorded as `other` is not replayed.

### `--allow-elevation-prompt` Allow macOS / Linux authorization dialogs

Allows a structured macOS or Linux fix run to display the system authorization dialog when an individual solution needs to modify a protected location. Uno.Check itself remains in the current user's context; only the underlying command is authorized:

- **macOS** shows the system administrator authorization dialog.
- **Linux** shows the polkit authentication dialog via `pkexec` (a polkit authentication agent must be running, as on any desktop session). If `pkexec` is not installed, the fix fails with a message naming the missing tool.

Declining either dialog produces a failed `fix_result` (`Administrator approval was declined.`) and the check remains unresolved.

This option is opt-in because `--json` is also used by unattended consumers. It is ignored with `--ci`, and it does not change the existing interactive terminal `sudo` flow.

```bash
uno-check --fix --only xcode --json --allow-elevation-prompt
```

### Exit codes

| Code | Meaning |
|------|---------|
| `0`  | All checks passed (warnings possible) |
| `1`  | One or more checks failed, or `--only` named an unknown checkup id |
| `-1` (`255` in most shells) | The tool could not run — e.g. manifest validation failed |
| `130` | Canceled (Ctrl+C) |

In structured mode, prefer the final `report` event over the exit code for check results — the exit code cannot distinguish which checks failed.

### `list` List Checkups

Lists possible checkups in the format: `checkup_id (checkup_name)`.
These can be used to specify `--skip checkup_id` and `-s checkup_name` arguments.

With `--json`, emits the catalog as a single JSON line on stdout (`checkup_catalog` event with `id`, display `name`, and `type_name` per checkup; `name` matches the `name` in `checkup_result` events and `type_name` is the class name accepted by `--skip`) — for host applications building checkup-selection UIs that feed `--only`/`--skip`. Honors `--target` filtering and implies `--non-interactive`.

```bash
uno-check list --json
```

### `config` Configure global.json and NuGet.config in Working Dir

This allows you to quickly synchronize your `global.json` and/or `NuGet.config` in the current working directory to utilize the values specified in the manifest.

Arguments:

- `--dotnet` or `--dotnet-version`: Use the SDK version in the manifest in `global.json`.
- `--dotnet-pre true|false`: Change the `allowPrerelease` value in the `global.json`.
- `--dotnet-rollForward <OPTION>`: Change the `rollForward` value in `global.json` to one of the allowed values specified.
- `--nuget` or `--nuget-sources`: Adds the nuget sources specified in the manifest to the `NuGet.config` and creates the file if needed.

Example:

```bash
uno-check config --dev --nuget-sources --dotnet-version --dotnet-pre true
```
