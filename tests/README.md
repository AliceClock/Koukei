# Koukei test suites

Koukei keeps tests close to the layer whose public behavior they verify:

| Suite | Scope | Default automation |
|---|---|---|
| `Koukei.Metadata/Tests` | Metadata parsing, matching, merge policy, image storage, and provider clients | Yes |
| `tests/Koukei.Core.Tests` | Data schema, migrations, persistence, media files, collections, organization, playback state, audio, and video helpers | Yes |
| `tests/Koukei.Application.Tests` | Application services, import and management workflows, playback coordination, and build isolation | Yes, except native and device categories |
| `tests/Koukei.UI.Tests` | UI/XAML contracts, localization, accessibility, responsive helpers, and UI adapters | Yes, except `Category=UIAutomation` |
| `Category=UIAutomation` | Interactive WinUI launch and navigation smoke coverage | Opt-in on an unlocked Windows desktop |

Run all deterministic suites:

```powershell
pwsh -File .\scripts\test.ps1 -Configuration Debug -SkipUiAutomation
```

Run the interactive smoke suite as well:

```powershell
pwsh -File .\scripts\test.ps1 -Configuration Debug
```

## Maintenance rules

The isolated cross-process credit validation starts two competing writers, then kills a third writer
after its SQL has executed but before its explicit transaction commits. It checks persisted identities,
revision, protection fields, SQLite integrity and foreign keys. Each run creates a new database directory;
it does not accept an existing database. Run it separately from timing benchmarks:

```powershell
dotnet run --project tests/Koukei.Data.Benchmarks/Koukei.Data.Benchmarks.csproj -c Release --no-restore -- --validate-credit-concurrency .benchmark/credit-processes
```

Append `first` or `second` to force that writer to commit before the other attempts its stale draft.
Both processes still read the original revision before either writes. Without this argument they race.

The reported writer durations include JIT and transaction work; they are not isolated lock-wait or
large-dataset P95 measurements. The internal `--credit-writer` mode is only for child processes created
by this validation, not a database maintenance command.

The isolated location-switch validation uses the production `DataLocationSettings` source with a
file-backed settings adapter, plus the production archive, restore and database initializer. It kills
owned child processes after candidate validation, pending-request consumption and active-pointer
persistence. Source, candidate and restored archive must retain origin, work ID and referenced asset
bytes and pass schema, SQLite integrity and foreign-key checks. It never uses Windows LocalSettings,
the developer profile or an existing database. It does not verify the WinUI restart sequence, WinRT
settings persistence, power loss, interruption inside an atomic OS write or actual image/media decoding.

```powershell
dotnet run --project tests/Koukei.Data.Benchmarks/Koukei.Data.Benchmarks.csproj --no-restore -- --validate-location-interruption .benchmark/location-processes
```

The internal `--location-worker` mode requires a run-owned nonce and is not a maintenance command.

- Prefer observable behavior and public contracts over assertions about private method text.
- Parse XAML or resource XML when validating structure; avoid whitespace-sensitive source snippets.
- Keep a negative assertion only when the removed surface would create a real compatibility, security, migration, or architecture regression. Delete historical “the old file is gone” assertions after the transition is complete.
- A UI contract should verify stable semantics: bindings, commands, automation IDs, focus/selection state, localization keys, and responsive structure. It should not freeze incidental layout markup.
- Put Data behavior in `Koukei.Core.Tests`, Application services and workflows in `Koukei.Application.Tests`, metadata algorithms in `Koukei.Metadata.Tests`, and WinUI contracts and adapters in `Koukei.UI.Tests`.
- Shared test fixture sources live in `tests/Shared`; each test still owns its database, scopes and temporary directory.
- Unpackaged UI tests use `KoukeiBuildFlavor=UnpackagedTests` and `BaseOutputPath=bin/UnpackagedTests/` to isolate generated files and NuGet assets from packaged builds.
- Tests must not use the developer database or profile. Use the temporary-directory and SQLite fixtures in each test project.
- Keep interactive UI automation separately filterable so deterministic CI failures are not hidden by desktop timing or focus instability.

## Audio device acceptance

`NativeIntegration` requires real libmpv. `DeviceIntegration` requires Windows WASAPI and
an available endpoint; these categories are excluded from the deterministic script.
`DeviceAcceptance` additionally requires an explicitly configured endpoint and supported rates:

```powershell
$env:KOUKEI_AUDIO_ACCEPTANCE_ENDPOINT = "wasapi/<endpoint-id>"
$env:KOUKEI_AUDIO_ACCEPTANCE_RATES = "44100,48000,96000,192000"
dotnet test tests/Koukei.Application.Tests/Koukei.Application.Tests.csproj --filter 'Category=DeviceAcceptance'
```

Declare only rates supported by the chosen device. A declared rate that fails exclusive playback
fails the test; missing configuration or an undeclared rate is explicitly skipped. The test checks
mpv's submitted PCM format, not the physical DAC chain or bit-perfect output.

## Database fixtures

Ordinary behavior tests can opt into `TestDatabase.CreateFromTemplateAsync` or copy the template
into their own open connection before creating fixture data. Copies retain independent connections,
DbContexts, transactions and fresh `DatabaseIdentities.OriginId` values. Migration, schema mutation,
archive, restore and identity-specific tests continue to create or migrate their own databases.

The `Performance` category reports initialization timings without a pass threshold and is excluded
from the deterministic script:

```powershell
dotnet test tests/Koukei.Core.Tests/Koukei.Core.Tests.csproj --filter 'Category=Performance'
```
