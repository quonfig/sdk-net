# Changelog

## Unreleased

## 3.1.0 - 2026-12-17

### Added

- **Reads qf2 secrets** (qfg-71so0.8; `project/plans/secrets-qf2-spec.md`). A `qf2:` value (the
  X-Wing KEM: X25519 together with ML-KEM-768, then HKDF-SHA256 and AES-256-GCM as qf1) decrypts
  with a `qf2-priv-` entry from the keyset env var, which may hold qf1 and qf2 entries in any
  order. Lookup is by keyset, format and fingerprint. No package is added and no runtime floor is
  raised: ML-KEM-768, SHA3-256 and SHAKE256 come from `BouncyCastle.Cryptography`, already a
  dependency for qf1, so qf2 works on .NET 8+, .NET Framework and every OS. A once-per-process
  probe tries the primitives; if it fails, a qf2 value fails that read with the new class
  `qf2 unsupported_runtime`, and qf1 values keep working. CI pins integration-test-data at
  `v2026.12.16.3`, runs the generated qf2 eval suite (`--with=qf2`), and adds an `xwing` job that cross-checks the qf2 vectors against the BCL's
  `MLKem` (.NET 10 on Alpine, OpenSSL 3.5).

### Changed

- **A malformed `qf2-priv-` entry now fails its keyset.** 3.0.0 skipped any `qf2-priv-` entry with
  a warning as a later format; this release parses it, so a truncated or otherwise malformed
  `qf2-priv-` paste makes the keyset `keyset_invalid` and fails its qf1 secrets too. Paste the
  entry whole and check it with `qfg keyset status` before you upgrade. `qf3-priv-` and later are
  still skipped with a warning.
- A `qf2:` string that is not a valid qf2 value now fails `qf2 malformed` (it was
  `qf1 unsupported_version`), and `qf1 keyset_invalid` text for a bad entry reads "is not a qf1 or
  qf2 private key".

## 3.0.0 - 2026-12-14

Major release (3.0.0, qfg-8seuf.29): the old `decryptWith` secret format is gone from the SDK, and
readiness and telemetry flush move onto `IQuonfig`. qf1 (`qf1:<KEYSET>:<fp>:<payload>`) is the
only secret format. CI pins integration-test-data at `v2026.12.10`.

### BREAKING

- **`decryptWith` removed** (qfg-8seuf.29.12). `Value.DecryptWith` and the
  `Value(ValueType, object?, bool, string?)` constructor are gone; use
  `Value(ValueType, object?, bool confidential)`. The obsolete `Resolver.KeyResolver` delegate and
  the `keyResolver` parameter of the `Resolver` constructor are gone. The obsolete
  `Quonfig.Sdk.Crypto.AesGcmCompat` class (the old-format `Decrypt` helper) is deleted. A stored
  value that still carries a `decryptWith` member is no longer refused with
  `QuonfigDecryptionException`: the member is an unknown field and is ignored, like any other.
- **`IQuonfig` gains `IsReady`, `WaitForReadyAsync(CancellationToken)` and
  `FlushAsync(CancellationToken)`** (qfg-8seuf.29.19). Code holding the client as `IQuonfig` (DI)
  no longer needs a cast to `Quonfig`. A hand-written class implementing `IQuonfig` (a test
  double, a decorator) must add the three members.
- **Pre-ready `Get*Details` report `ErrorCode.ProviderNotReady`** (qfg-8seuf.29.19). Before the
  first config loads (init pending, or failed under `OnInitFailure.Continue`), every
  `Get*Details` and `EvaluateDetails` call returns `Reason.Error` with the new
  `ErrorCode.ProviderNotReady` and your default; 2.x reported `FlagNotFound`. `ProviderNotReady`
  is appended after `ParseError`, so existing members keep their numeric values. Plain getters are
  unchanged: your default, or `OnNoDefault` exactly as for a missing key. After the client is
  ready, a missing key is still `FlagNotFound`.

### Added

- **`IQuonfig.FlushAsync`** sends the live telemetry window now: it waits for an in-flight POST,
  then runs one tick, so a failed send is kept and resent like any other. It never throws on a
  telemetry failure and is a no-op when telemetry is off or the client is closed.
- **Keyset env vars may hold keys of a later secret format** (qfg-0wbpl.8, qf1 spec 6.2 step 4).
  An entry matching `qfN-priv-...` with N above 1 (`qf2-priv-`, `qf10-priv-`) is skipped with one
  `Warning` naming the keyset, the entry's 1-based position and its version, never its body. The
  `qf1-priv-` entries keep working; a keyset with only later-format entries makes a qf1 value fail
  `key_not_held`. Anything else that is not a qf1 private key (`qf0-`, upper case, a public entry,
  a bad character) is still `keyset_invalid`. This is the first Quonfig.Sdk release safe to hold a
  qf2 key.

### Upgrade to 3.0

1. If you construct `Value` with four arguments, drop the last one. If you pass `keyResolver:` to
   `new Resolver(...)`, drop it. If you call `AesGcmCompat.Decrypt`, move the secret to qf1
   (`qfg secret`); there is no replacement helper.
2. If you implement `IQuonfig` yourself, add `IsReady`, `WaitForReadyAsync` and `FlushAsync`
   (delegate to the wrapped client, or return `true` / `Task.CompletedTask` in a fake).
3. If you branch on `ErrorCode.FlagNotFound` from `Get*Details` to detect a client that has not
   loaded yet, branch on `ErrorCode.ProviderNotReady` instead.

## 2.3.1 - 2026-12-10

Faster reads with the same results (qfg-hcu43.6), plus tests, a benchmark runner and CI. No public
API change and no change to any returned value or telemetry payload: the 20,000-case golden corpus
replay produces the same output hash before and after.

Measured on the cross-SDK bench workload (net8.0, .NET 8.0.27, telemetry at defaults, context
passed per call; bytes exact, times approximate):

- Targeted flag read: about 2.0 µs / 4,737 B before, about 1.0 µs / 1,560 B after.
- Log-level read (four-rule config): about 2.1 µs / 4,849 B before, about 0.7 µs / 1,368 B after.
- Static flag read: about 0.7 µs / 1,800 B before, about 0.2 µs / 144 B after.
- Missing key: about 240 ns / 768 B before, about 20 ns / 0 B after.
- With a reused context, a log-level read allocates 336 B instead of 3,840 B, and an `ILogger`
  `IsEnabled` check for a category with no config allocates nothing (was 4,752 B).

### Added

- **Golden corpus replay** (`tests/Quonfig.Sdk.Tests/Golden/`): replays integration-test-data
  `corpus/golden-v1/` (20,000 cases, every typed getter and `IsFeatureEnabled`) through the public
  client with telemetry at default settings posting to a local sink, and pins the SHA-256 of
  sdk-net's canonical output stream, produced on unmodified 2.3.0. Any change to an evaluation
  output fails it. `GOLDEN_V1_DUMP=<file>` writes the stream for diffing; differences from the
  corpus's expected outputs are written to a report (`GOLDEN_V1_REPORT`) and never fail the test.
- **Benchmark runner** for integration-test-data `bench/` (`bench/Quonfig.Sdk.Bench`,
  `scripts/bench.sh`): public typed getters, telemetry off and at defaults with a local sink,
  contexts per call and reused, one JSON line per scenario, case, telemetry and context mode,
  with exact bytes per operation. Run by hand; not a CI gate.

- **Allocation guards** (`tests/Quonfig.Sdk.Tests/Performance/AllocationGuardTests.cs`,
  `tests/Quonfig.Sdk.Companions.Tests/LoggerAllocationGuardTests.cs`): bytes allocated per read on
  the net8.0 target, telemetry off and on, for the typed getters, `IsFeatureEnabled`,
  `GetLogLevel`, a details getter and the `ILogger` filter's `IsEnabled`. A read over its ceiling
  fails the test.
- **Differential tests** (`ReadPathDifferentialTests`): the same 2,000 mixed reads on a client with
  the old code paths switched back on (test-only) and one with the new paths; every read and every
  drained telemetry window must match byte for byte.

### Changed

- **Read path.** Typed getters, `IsFeatureEnabled`, `GetLogLevel` / `ShouldLog` and the `ILogger`
  filter allocate far less per read. On the cross-SDK workload (four-rule log-level config,
  per-call request context, net8.0) a read allocates 192 to 336 bytes instead of 2,504 to 3,840.
  - The plain typed getters no longer build the variant string, metadata dictionary and
    `EvaluationDetails` they used to discard. The `Get*Details` getters return the same details.
  - Global, bound and per-call contexts are layered for the evaluation instead of deep-copied
    into a merged set on every read. A named context still replaces the whole same-named context
    below it, in the order global, bound, per-call.
  - Criterion property names are split once, the segment-resolver closure is built only for
    `IN_SEG` / `NOT_IN_SEG`, string lists are no longer copied per evaluation, and whether a
    config has targeting rules is computed once.
  - Telemetry no longer builds an evaluation observation the summary collector would drop (for
    example a log-level row), reads the config type once, and builds the example-context key
    without a `SortedSet` for one or two identifiers. Payloads are unchanged.
  - `GetLogLevel` / `ShouldLog` remember, per logger path and per installed config set, which of
    the path's keys exist, and evaluate only those. A logger category with no config anywhere now
    costs no allocation. Only key existence is cached, never a level.
  - The `ILogger` filter's re-entrancy guard is a thread-static flag instead of an `AsyncLocal`,
    so `IsEnabled` no longer copies the `ExecutionContext` twice per call.
- CI pins integration-test-data at `v2026.12.09` (adds `bench/` and `corpus/golden-v1/`; no
  existing case changed).
- CI: a weekly Bench workflow (`.github/workflows/bench.yaml`, Monday 11:30 UTC and by hand) runs
  `scripts/bench.sh`, keeps the JSON lines as an artifact for 90 days, writes them to the job
  summary and posts the headline cases to Slack (qfg-hcu43.8). Never a PR check. CI only.
- Packaging: the NuGet packages carry the Quonfig badge as their package icon, and the repo has an
  Apache-2.0 `LICENSE` file (the package license expression was already Apache-2.0).
- Tests: the net48 test host's `System.Text.Json` override is 10.0.16 (was 10.0.8). Advisory
  GHSA-jhxf-6qff-p2jg (published 2026-12-10, 10.0.0-10.0.15) made restore fail with NU1903 on every
  Test job. Test project only; the published packages keep the 8.0.6 floor.

## 2.3.0 - 2026-11-30

qf1 secrets (qfg-8seuf.13, spec `project/plans/secrets-qf1-spec.md`). The SDK now reads secrets
stored in the workspace's `secrets/` directory, encrypted with qf1, and decrypts them on read with
private keys from `QUONFIG_KEYSET*` env vars. Old-format (`decryptWith`) values no longer decrypt.
Workspaces that store secrets in `secrets/` need Quonfig.Sdk 2.3.0 or newer.

### Added

- **Reads qf1 secrets.** Datadir mode loads the workspace's `secrets/` directory, LAST (after
  `configs/`, `feature-flags/`, `segments/` and `log-levels/`), so a secret shadows a document
  with the same key in `configs/`; a document from `secrets/` is a secret because of its
  directory. Over the wire, an entry with `type: "secret"` is a secret (it used to be
  `ConfigType.Unknown`). A secret's value is a `qf1:` string decrypted on each read with the
  private keys in the env var the value names: `QUONFIG_KEYSET` or `QUONFIG_KEYSET_<NAME>`
  (comma-separated `qf1-priv-...` entries), read through `QuonfigOptions.EnvLookup` when set.
- **New `ConfigType.Secret`.** Appended after `Unknown`, so the existing members keep their
  numeric values. An exhaustive `switch` over `ConfigType` needs the new member.
- A missing, empty or invalid keyset, or a key this runtime does not hold, fails only the reads
  of the values that need it, with `QuonfigDecryptionException` (or your default), never startup.
  The message is `config "<key>": qf1 <class>: ...` and names keysets (truncated to 64
  characters) and fingerprints, never key material, the ciphertext payload or the plaintext. A
  keyset field that is not a valid keyset name is never quoted. A runtime that cannot run X25519
  or AES-GCM fails each value with a message saying so. Secrets are strings: other typed getters
  report a type mismatch without echoing the value.
- Telemetry reports a secret evaluation with type `secret`, its value redacted (`*****` plus 5
  hex characters of MD5 over the stored ciphertext), even if the stored value lacks
  `confidential: true`.

### Changed

- **Old-format (`decryptWith`) values no longer decrypt.** A value that still carries
  `decryptWith` (any non-empty value: a string, a number, a bool, an object or an array; only an
  absent, `null` or `""` field is ignored) fails with `QuonfigDecryptionException` (message
  mentions `decryptWith`) instead of being decrypted, also when the value is a secret that would
  decrypt; it is never returned as a value, so a read returns your default or throws. The
  key-config lookup and its cycle guard are removed. Workspaces move their secrets to `secrets/`
  (qf1) with the CLI. Approved as a minor by Jeff (qfg-8seuf.13, 2026-11-30; prod corpus scan
  2026-11-30: 0 customer workspaces hold decryptWith values).
- `Value.DecryptWith` (as produced by `ConfigRowParser.ParseValue`) now holds the raw JSON text of
  a non-string `decryptWith` (for example `1` or `{"a":1}`) where it used to be `null`, so the SDK
  can refuse that value too. A string `decryptWith` is unchanged; an absent, `null` or `""` one is
  still `null`.
- **Minimum version for secrets: 2.3.0.** A workspace that stores secrets in `secrets/` needs
  Quonfig.Sdk 2.3.0 or newer, in both API (delivery) mode and datadir mode. Older SDK releases
  do not fail on a secret: over the wire they return the raw `qf1:...` string as the value, and
  in datadir mode they never read `secrets/` (a secret-only key is missing; a key that also has a
  `configs/` copy serves the old copy). Upgrade every service that reads a secret first.
- **Dependency: `BouncyCastle.Cryptography` 2.7.0 is now referenced on every target framework**
  (`net8.0` as well as `netstandard2.0`, where it already provided AES-GCM): X25519 is not in the
  .NET base class library. Same package and version as before; `net8.0` keeps the BCL `AesGcm`.

### Deprecated

- `Quonfig.Sdk.Crypto.AesGcmCompat` (the old-format decryption helper, behaviour unchanged) and
  `Resolver.KeyResolver` are `[Obsolete]`. Code that uses them gets warning CS0618, which breaks
  a build that treats warnings as errors; suppress CS0618 at the call site or move off them.
  The SDK no longer calls them. `new Resolver(envLookup, keyResolver)` keeps compiling but now
  ignores its second argument. Removal needs a major version.

## 2.2.0 - 2026-10-29

Edge-case behaviour change on the details API's error path (qfg-wg1n), plus two fixes. Only the
`ErrorCode` on a failed read changes; values, reasons and exceptions do not.

### Changed

- **New `ErrorCode.ParseError`.** The typed `Get*Details` getters and `EvaluateDetails` now
  report a value that has the right type but does not parse as `ParseError` (was
  `TypeMismatch`): an ENV_VAR value that cannot be converted to the config's type (an int
  variable `"abc"`, a duration `"30s"`, a bool `"maybe"`, invalid JSON) and, on the typed
  getters, a malformed stored int, double or duration (`"twelve"`, `"30s"`). The reason
  (`Reason.Error`), the value (your default; null on `EvaluateDetails`), the variant and the
  metadata are unchanged. A config of another type (`GetStringDetails` on an int config,
  `GetLongDetails` on `3.9`, `GetIntDetails` on an int beyond `int` range) is still
  `TypeMismatch`, and an unset ENV_VAR or a decryption failure is still `General`.
  `EvaluateDetails` still returns a malformed stored value as stored with its success reason.
  The plain getters (`QuonfigCoercionException`, `QuonfigTypeMismatchException`) and
  `IsFeatureEnabled` are unchanged. `ParseError` is appended after `General`, so the existing
  members keep their numeric values. Code that compared `ErrorCode` to `TypeMismatch` to detect
  a malformed value should also accept `ParseError`, and an exhaustive `switch` over `ErrorCode`
  needs the new member. Quonfig.OpenFeature.ServerProvider 2.3.0 already maps `ParseError`
  straight through to OpenFeature's `PARSE_ERROR`. Tests: `ParseErrorCodeTests`.

### Fixed

- `CloseAsync()` during startup no longer risks `ArgumentException: The tasks argument included
  a null value` (qfg-vyq7, seen on net48). The supervisor added worker tasks without the lock its
  stop path snapshots under; it now takes that lock.

- `CloseAsync()` called from an `OnConfigChange` handler fired by an SSE update now returns
  promptly instead of after a 5 s timeout (qfg-6vno.22). The handler runs on the SSE reader task,
  and `CloseAsync` was waiting on that same task. It now skips that wait when called from the SSE
  delivery path (the cancellation still stops the loop once the handler returns) and disposes the
  SSE client and its cancellation source after the loop has unwound. Every other `CloseAsync`
  call is unchanged.

## 2.1.0 - 2026-10-29

### Added

- **`IQuonfigDetailsReader`**, a new interface with one method,
  `EvaluateDetails(string key, ContextSet? contexts = null)` (qfg-177f). `Quonfig` and
  `BoundQuonfig` implement it; on a bound view the per-call contexts layer on the bound context.
  `IQuonfig` and `IBoundQuonfig` are unchanged, so existing implementers are unaffected. Code that
  holds an `IQuonfig` reaches it with `if (client is IQuonfigDetailsReader reader)`. It is an
  untyped details read that matches sdk-go's `Client.EvaluateDetails`. It returns
  `EvaluationDetails<object?>` with the resolved value in its stored form (after ENV_VAR
  provisioning and decryption) and the same reason, variant, metadata and telemetry as the typed
  `Get*Details` getters. A duration is its ISO 8601 text exactly as stored (`"PT90S"`, not a
  rebuilt `TimeSpan`); an ENV_VAR-provided duration is the variable's text. It runs no type check,
  coercion or parse validation, so a stored value a typed getter rejects (for example `"30s"`) is
  returned as stored with a success reason. It never throws: a missing key returns a `null` value
  with `ErrorCode.FlagNotFound`, and an unresolvable value returns `null` with the error code the
  typed getters report. Existing getters are unchanged.
- **`EvaluationDetails<T>.ValueType`** (`string?`) and a constructor overload that sets it. The
  config's stored value type as its wire name (`"duration"`, `"string_list"`, ...), set by
  `EvaluateDetails` whenever the key exists and null when it is not found, matching sdk-node's
  `valueType`. The typed `Get*Details` getters leave it null.

## 2.0.0 - 2026-10-26

The typed-getter contract (qfg-zvyy), shared by every Quonfig SDK and pinned by the
integration-test-data matrix (`getter.contract.*`, tag `v2026.10.23`). In .NET this release widens
what the typed getters accept (items 1 and 5). It also changes existing behavior in four places:
a duration read as a string (item 2), a malformed stored int or double (item 3), a wrong-type read
with no default under `OnNoDefault.Throw` (item 4), and the `Get*Details` error code for a
malformed ENV_VAR value (item 7). Because those change existing behavior, this is a major
release, matching the other SDKs' majors. Apart from items 2 and 3, a call that passes a
`defaultValue` gets the same result as in 1.10.

### UPGRADE to 2.0

1. **Int and double read each other safely.** `GetDouble` on an int config now returns it
   (`30` -> `30.0`); it returned your default before. `GetLong` / `GetInt` on a double config now
   return the value when it is whole and within +/-(2^53-1) (`3.0` -> `3`). A fractional or
   out-of-range double (`3.9`, `1e300`, `2^53`) is a type mismatch and returns your default; it is
   never truncated.
2. **`GetString` on a duration config is a type mismatch.** It returned the ISO 8601 text (for
   example `PT1S`) before; it now returns your default. Read durations with `GetDuration`. The
   same applies to the OpenFeature provider's string resolution of a duration config.
3. **Malformed stored ints and doubles.** A stored int or double that does not parse (for example
   `"twelve"`) used to load as `0`, so every read silently got `0`. The config now loads with its
   raw text and a typed read returns your default (or throws `QuonfigCoercionException` under
   `OnNoDefault.Throw` with no default), the same as a malformed ENV_VAR value or duration.
4. **Wrong-type reads under `OnNoDefault.Throw` throw.** A typed getter with no `defaultValue`
   under `OnNoDefault.Throw` (the default) used to return `null` silently on a wrong-type value. It
   now throws the new `QuonfigTypeMismatchException`. Pass a `defaultValue` (or use
   `OnNoDefault.Ignore` / `Warn`) to keep getting `null`. A call with a `defaultValue` still
   returns it.
5. **One warning per key.** A type mismatch, a malformed value, an unset ENV_VAR or a decryption
   failure logs one `Warning` per key per client (it names the key, never the value). A type
   mismatch was silent before. `IsFeatureEnabled` now also logs once per key when it returns
   `false` because the key is missing, no rule matched, the value is not a bool, or the value could
   not be resolved. It still never throws.
6. **A wrong decryption key degrades to defaults.** With a `defaultValue`, a decryption failure
   returns your default and logs one warning per key, as in 1.10. If your app must fail hard on a
   bad key, read the secret with no `defaultValue` under `OnNoDefault.Throw`: it throws
   `QuonfigDecryptionException`.
7. **`Get*Details` on a malformed ENV_VAR value reports `ErrorCode.TypeMismatch`.** It reported
   `ErrorCode.General` before. A malformed stored value already reports `TypeMismatch`, so both
   kinds of malformed value now agree (sdk-go does the same). An unset ENV_VAR and a decryption
   failure still report `ErrorCode.General`.

### Added

- `Quonfig.Sdk.Exceptions.QuonfigTypeMismatchException` (a `QuonfigException`), thrown by a typed
  getter with no `defaultValue` under `OnNoDefault.Throw` when the stored value has another type.
  Maps to the `type_mismatch` error key in the cross-SDK suite.

### Changed

- Typed getters never coerce strings: `GetString` reads string and log_level configs;
  `GetBool` bool; `GetStringList` string_list; `GetJson` json; `GetDuration` duration;
  `GetLong` / `GetInt` int (and exact doubles); `GetDouble` double and int. Anything else is a
  type mismatch (`Get*Details`: `Reason = Error`, `ErrorCode = TypeMismatch`).
- Tests: the Test, Release, Chaos and Failover Chaos workflows pin integration-test-data
  `v2026.10.23` (was `v2026.10.22.2`). It adds the typed-getter contract matrix: 116 `get`, 55
  `get_or_raise` and 12 `enabled` cases, all generated against the public getters.

## 1.10.0 - 2026-10-23

- **Changed (minor): a throw from your `OnConfigChange` or `OnConnectionStateChange` handler is now logged at Error, not Warning (qfg-6vno.21).** **UPGRADE: a throw from an `OnConfigChange` or `OnConnectionStateChange` handler now logs at Error (was Warning); if you alert on SDK Error logs, catch inside the handler.** The SDK still catches it, keeps running and still calls the remaining handlers. The log line now comes at `Error` with the exception and its stack trace, and reads `quonfig: OnConfigChange callback (onConfigUpdate) threw: ...` or `quonfig: OnConnectionStateChange callback threw: ...` (was `... handler threw: ...` at `Warning`). If you alert on SDK Error logs, a handler that throws on every update will now trigger it. A caught handler throw is not a worker restart and does not change `ConnectionState` or `LastSuccessfulRefresh`. The SDK also keeps an internal count of these throws per handler (`quonfig_sdk_callback_errors_total{callback=on_config_update|on_connection_state_change}`); it is read by the test suite only and is not public API. Pinned by supervisor contract Test 5 (integration-test-data `v2026.10.22.2`), the same rule as the other backend SDKs.
- **Tests: Test 10 case 4 now also asserts that no log line or logged exception carries the non-2xx body (qfg-6vno.20.6 follow-up).** A real client is driven through failing polls and SSE attempts with a 2 MiB marked 502 body. No runtime behavior change.
- **Fixed (minor, same change): a handler that throws `OperationCanceledException` or a subclass is now caught like any other throw (qfg-6vno.21 follow-up).** Before, an `OnConfigChange` or `OnConnectionStateChange` handler that threw `OperationCanceledException` (or `TaskCanceledException`, which an `HttpClient` timeout inside the handler throws) was not counted, not logged at Error, and skipped the remaining handlers. A throw during the SSE install was logged at Warning as an install failure; a throw during the init install was swallowed with no log line. These now follow the same rule as every other handler exception.
- **Tests: the Test, Release, Chaos and Failover Chaos workflows pin integration-test-data `v2026.10.22.2` (was `v2026.10.21.1`).** It adds the size-caps rule and Test 10, the callback-throw Test 5, and the new regex corpus cases. Chaos scenario 10's two rows (the callback-errors counter and the Error log) now run for real; they were reported SKIPPED with a deviation before.
- **Changed (minor): SSE events over 4 MiB and config bodies over 16 MiB are refused (qfg-6vno.20.6).** **UPGRADE: an SSE event over 4 MiB or a `/api/v2/configs` body over 16 MiB is now refused instead of read into memory; nothing changes below those sizes.** Before, the SDK read an SSE event or a `/api/v2/configs` response of any size into memory, so a huge or endless response from a proxy or a broken server could exhaust the process. Now:
  - **One SSE event is capped at 4 MiB (4,194,304 bytes).** This covers any single line and the joined `data:` lines of one event. The reader stops at the cap, even for a line with no newline, so memory per stream stays near 4 MiB. An oversized event is not a frame: the connection counts as a failed attempt, the reconnect delay grows, the client does not report `Connected`, and the fallback poller keeps config fresh over HTTP. While the server keeps resending the same oversized event, a keepalive alone does not count as connected; the next config envelope that gets through does.
  - **A 200 body from `/api/v2/configs` is capped at 16 MiB (16,777,216 bytes).** A `Content-Length` over the cap fails before anything is read; otherwise reading stops one byte past the cap. The leg fails like a 5xx: the hedge and failover go on, nothing is installed, the ETag is not stored, and `LastSuccessfulRefresh` does not advance.
  - **One Warning per oversized episode**, naming the URL (without credentials) and the cap in bytes. Repeats log at Debug. The episode ends when an envelope from that source is installed.
  - The caps are constants, not options. Error bodies (non-2xx) are still never buffered, parsed or logged (on dispose, .NET may drain part of an unread body off the socket to reuse the connection; nothing is kept). Envelopes up to these sizes are unchanged: a 3 MiB SSE event and a 12 MiB HTTP body still install. Pinned by supervisor contract "Rule — size caps" and Test 10 (integration-test-data `v2026.10.22.2`), the same rule as the other backend SDKs.
- **Tests: chaos scenario 07 (half-open) now really exercises "200, then close" and fails if it does not (qfg-6vno.4 follow-up).** The rig sized toxiproxy's `limit_data` from a response head measured with a `Connection: close` request (433 bytes), but the SDK's keep-alive request gets a 438-byte head, so every attempt in the window was cut inside its headers and failed as a transport error. 07 still passed on those errors. The head is now measured with the SDK's own request headers, and the rig checks, when the inject is cleared, that at least one attempt got a 200 and then EOF before its first frame (a new internal test-only SSE counter). No public API or runtime behavior change.
- **Fixed (minor): on .NET Framework hosts (the netstandard2.0 build), closing the client or entering auth-failed no longer waits 5 s for the SSE stream (qfg-6vno.13).** On netstandard2.0 the SSE read could not be cancelled, so cancelling it left a connected read blocked. `CloseAsync()` waited its full 5 s before disposing, and the auth-failed entry waited 5 s and then could leave a live stream open until the 90 s read watchdog fired. Cancelling the SSE token now disposes the response body, which unblocks the read at once, the same way the watchdog does. The net8.0 build already cancelled the read; it gets the same safeguard.
- **Fixed (patch): `OnConfigChange` handlers no longer run while the SDK holds its install lock (qfg-6vno.12).** Before, every network install (initial fetch, refresh / fallback poll, SSE update) fired `OnConfigChange` inside the lock that serializes installs. A slow handler stalled the SSE reader, the fallback poller and every refresh, and a handler that waited on another thread doing an install deadlocked. Handlers now run after the lock is released. They are still serialized and in install order: a change installed while a handler is running is delivered after that handler returns, possibly on the thread that is already delivering. The initial-load handler still fires before `InitAsync()` returns. Getters were never affected. Same fix as sdk-go qfg-eefx.

## 1.9.0 - 2026-10-21

- **Changed (minor): init failure uses `OnInitFailure.Fail` / `Wait` / `Continue`, retries until `InitTimeout`, and adds a readiness API (qfg-9p4i.10).** **UPGRADE: when delivery is unreachable, `InitAsync()` now retries until `InitTimeout` (10 s by default) before it fails or continues, and throws `QuonfigInitException`; rename `OnInitFailure.Throw` to `Fail` and `ReturnDefaults` to `Continue`.** Spec: `project/plans/2026-10-05-init-failure-design.md`, sections B and C.
  - **Retry before the timeout.** Each attempt is one hedged primary+secondary fetch, with jittered backoff between attempts (0.5 s, 1 s, 2 s, ... capped at 30 s). Before, the first failed attempt decided at once, so a refused connection or a 5xx failed (`Throw`) or continued (`ReturnDefaults`) within milliseconds. A boot during an outage now takes up to `InitTimeout`. A healthy boot is unchanged.
  - **`Fail` (the default, same value as `Throw`).** At the timeout `InitAsync()` throws `QuonfigInitTimeoutException` if no leg answered, or `QuonfigInitException` with `Reason = Unavailable` if the legs answered with errors (before, a bare `QuonfigException`). If every configured leg answers 401, 403, 404 or 410 it throws at once with `Reason = Unauthorized`. `QuonfigInitException` derives from `QuonfigException`, and `QuonfigInitTimeoutException` now derives from `QuonfigInitException`, so existing `catch` blocks still match. A client you keep after catching the exception keeps retrying and heals.
  - **`Continue` (same value as `ReturnDefaults`).** At the timeout `InitAsync()` returns and getters serve code defaults until the background retry heals. A 401/403/404/410 from every configured leg continues at once.
  - **`Wait` (new).** `InitAsync()` keeps blocking past the timeout, with no upper bound, until the first config arrives or your `CancellationToken` fires. A 401/403/404/410 from every leg is logged at `Error` and retried, since the key may be provisioned late. Under ASP.NET Core this holds host start until config lands.
  - **Deprecated aliases.** `OnInitFailure.Throw` and `ReturnDefaults` are `[Obsolete]` and keep their values, so code that uses them behaves exactly like `Fail` / `Continue`. They raise compiler warning CS0618 at the call site; a project built with `TreatWarningsAsErrors` must rename them. Because the alias and the new name are the same value, there is no runtime deprecation log line.
  - **Readiness API (new).** `Quonfig.IsReady` is true once the client holds a config from Quonfig, and `Quonfig.WaitForReadyAsync(CancellationToken)` completes when it does, in every mode. Under `Wait`, wire your readiness probe to `IsReady`. They are on the `Quonfig` class only, not on `IQuonfig`, so hand-written `IQuonfig` implementations keep compiling.
  - **The `InitTimeout` deadline is measured from construction**, not from the `InitAsync()` call. Code that awaits `InitAsync()` right after construction sees no difference.
  - **Init log lines follow the cross-SDK contract.** They start with `[quonfig]`, carry an `EventId` named `quonfig.init.<event>`, name the failing hosts (never the SDK key), and come at these levels: `Debug` at start; `Warning` on the first failed attempt and every 5 s until the timeout; `Error` at a `Fail` or `Continue` timeout and on a rejected key; `Warning` at a `Wait` timeout and every 30 s after; `Warning` every 30 s for 5 minutes (then every 5 minutes) while a kept client is still not ready; and one `Warning` when it recovers. They replace the `quonfig: initial config fetch failed under OnInitFailure...` warnings. A healthy boot logs nothing above `Debug` from init.
- **Init-failure conformance fixes (qfg-9p4i.17.5), part of the same minor.**
  - **Unauthorized fast-fail uses the full auth class and every configured leg.** `Fail` throws `Reason = Unauthorized` (and `Continue` continues) at once only when every configured delivery URL answers 401, 403, 404 or 410 (was 401/403). With three or more `ApiUrls` the init path now asks the legs the hedge does not fire before deciding, so the rule is reachable (and a healthy third leg is installed).
  - **`InitTimeout` <= 0 means one attempt, then `OnInitFailure`.** Before, zero or a negative value threw inside the HTTP transport and left the client permanently dead in every mode, and `Timeout.InfiniteTimeSpan` decided before any attempt. `InitTimeout` also no longer becomes the shared `HttpClient.Timeout`, so a small value no longer caps every later fetch (wait-mode retries, the fallback poller, `RefreshAsync`).
  - **Timeout vs unavailable follows the last attempt.** `QuonfigInitTimeoutException` only when every leg of the last attempt timed out (or no attempt completed); a fast error on any leg makes it `Unavailable`. Its message now names the failing hosts like the `Unavailable` variant (was `...exceeded 00:00:10`).
  - **No URL credentials in errors.** Transport error messages (and so init log lines and the init exception's inner exceptions) print the URL without `user:pass@` userinfo.
- **Tests: the Test and Release workflows pin integration-test-data `v2026.10.21.1` (was `v2026.10.16.4`).** It adds the init-failure cases: fail by default, `fail` with refused, hung and 401 legs, `continue`, the `raise` / `return` aliases, per-leg 404/410 and mixed-status classification, `init_timeout_ms` 0, and no-userinfo messages. The refused-leg cases run one attempt, so the full suite runs on the Windows runners with no filter. The chaos workflow pins are unchanged.
- **Fixed (patch): a client that survives a caught `OnInitFailure.Throw` now keeps retrying and heals (qfg-9p4i.3).** When the initial config fetch failed under `Throw` (the default), `InitAsync()` raised and the client never started its update channel, so a caller that caught the exception and kept the object served code defaults forever. Only `ReturnDefaults` started SSE and the fallback poller. Now `Throw` starts them too: `InitAsync()` still raises exactly as before, and the kept client installs the first envelope once delivery is reachable, then stays live. A Warning is logged when the background retry starts. Discarding the client after the exception, as before, is unaffected.

## 1.8.1 - 2026-10-20

- **Fixed (patch): `System.Collections.Immutable` dependency floor lowered back to 8.0.0.** 1.7.0 and 1.8.0 declared `System.Collections.Immutable >= 10.0.12` (an unintended Dependabot bump), which forced every consumer onto the 10.x package. The SDK only needs 8.0.0, in line with its other `System.*` and `Microsoft.Extensions.*` dependencies; consumers that already resolved 10.x keep working.
- **Dependencies (patch): runtime dependency minimums raised within their current majors** by the routine Dependabot minor/patch group: `System.Text.Json` 8.0.6, `Microsoft.Extensions.Logging.Abstractions` 8.0.3, `Serilog` 4.4.0 (Quonfig.Sdk.Serilog), `BouncyCastle.Cryptography` 2.7.0 (netstandard2.0). No new majors.

## 1.8.0 - 2026-10-20

- **Changed (minor): SSE counts as connected at the first frame, not at the 200 response (qfg-goi1.10.41).** **UPGRADE: SSE reports `connected` at the first frame, not at the 200 response (qfg-goi1.10.9).** A stream connection now counts as connected, for `ConnectionState`, the `OnConnectionStateChange` event, the reconnect backoff and the fallback poller, only after it delivers its first valid frame: a config envelope or a keepalive. Before, it counted as soon as the 200 response headers arrived.
  - Against Quonfig's servers the headers and the first frame arrive together, so you should see no difference.
  - Behind a proxy or server that sends 200 headers early, `connected` is reported when the first frame arrives: at most one keepalive interval (30 s) later.
  - A connection that closes before any frame is now a failed attempt. The reconnect delay grows, the client reports disconnected, and the fallback poller takes over after its usual threshold.

  Before this change, a server that answered 200 and closed at once made the SDK reconnect in a tight loop and keep stale config indefinitely. In sdk-net the reconnect delay already grew for a 200 with an empty body, but every attempt still reported `Connected` and cancelled the fallback poller's 120 s timer, so the poller never took over; and one stray or partial line (a garbage `data:` block, a keepalive cut off by the close) reset the delay to 1 s. A frame is a blank-line-terminated block that is comment-only or whose `data:` decodes as a config envelope; headers alone, a block cut off by EOF, malformed or non-envelope data, and an `id:`-only block are not. The public `SseClient.ParseStreamAsync` keeps its signature; its `bool` result now means "a valid frame was seen" instead of "any line was read". Keepalives still do not advance `LastSuccessfulRefresh`. The fallback poller also restarts its 120 s threshold from the latest disconnect when a connection delivers a frame and closes at once. Before, its worker could miss that brief connected edge and engage at the earlier disconnect's deadline. Pinned by supervisor contract Test 9 and the Test 2 reset rule (integration-test-data `v2026.10.16.4`), same rule as sdk-go.
- **Fixed (patch): the SSE reconnect backoff caps at 30 s, jitter included (qfg-n3nr).** It capped at 60 s with +/-20% jitter, so after a long stream outage the next reconnect could land up to 72 s after the server came back (the fallback poller kept config fresh meanwhile). It now caps at 30 s like sdk-go, sdk-node, sdk-python and supervisor contract Test 2, and the jitter never pushes a sleep past the cap. `SseClient.DefaultMaxBackoff` is now 30 s; a `maxBackoff` passed to the `SseClient` constructor is still honored.
- **Fixed (patch): `ConnectionState` no longer reads `Connected` right after `InitAsync()` before any stream exists.** In HTTP mode with a stream configured, `InitAsync()` completes when the init fetch installs, just before the SSE worker starts. In that window `ConnectionState` read `Connected`, then went back to `Initializing` once the worker existed, and `Connected` again at the first frame. It now reads `Initializing` until the stream delivers its first frame, like sdk-go and sdk-java. Datadir and datafile modes still read `Connected` once the config is installed, and so does HTTP mode without stream URLs.
- **Tests: the Test and Release workflows pin integration-test-data `v2026.10.16.4` (was `v2026.10.16.1`).** The regenerated `get_or_raise` init-timeout cases now point at `http://192.0.2.1:1` (TEST-NET-1) instead of a staging host; both pass. The chaos workflow pins are unchanged.

## 1.7.0 - 2026-10-16

- **Changed (minor): a rejected SDK key slows down instead of polling at the normal cadence (auth-failure rule, qfg-goi1.10.28).** **UPGRADE: retry cadence and log levels change after a rejected 401/403/404/410 fetch cycle; a revoked key logs one config ERROR.** When a fallback-poller cycle gets no 200/304 on any leg and the primary leg answered 401, 403, 404 or 410, the client enters an internal auth-failed regime: SSE is stopped, the fallback poller stops, and the client sends one fetch probe across every leg every 150-300 s (uniform, re-drawn each time, no doubling, never giving up). Before, the poller kept fetching every 60 s in `FallingBack` forever and every rejected cycle was silent. The client logs one `Error` naming the status and host (never the key) on entry, `Debug` per probe, and one `Information` on exit. The first probe that gets a valid 200 or a 304 on any leg installs it, leaves auth-failed and restarts SSE as a new stream from its base backoff; the poller is back on its 120 s engage rule. `ConnectionState` is `Disconnected` while auth-failed (never `FallingBack`); there is no new state or getter. A primary 503 with a secondary 401, a 200 or 304 on any leg, or an SSE 401 on its own never enters; SSE behavior and its log lines before entry are unchanged. sdk-net has no polling mode (without stream URLs there is no background refresh), so only the fallback poller can enter. Pinned by supervisor Test 8 (integration-test-data v2026.10.16), same rule as sdk-go.
- **Changed (minor): rule operators follow the canonical cross-SDK semantics pinned in integration-test-data `v2026.10.16.1` (qfg-goi1.5.5).** **UPGRADE: pass dates as epoch milliseconds (a number or an all-digit string) or ISO 8601 / RFC3339 with `Z` or a numeric offset, such as `2025-01-01T00:00:00Z` or `2025-01-01T09:00:00+09:00`.** Three rules change who matches:
  - **`PROP_IS_ONE_OF` and the other string operators on a `bool` context value.** A `bool` now reads `"true"` / `"false"`, so "is one of `true`" matches a context `beta = true` (it never matched before, because .NET stringified it as `"True"`). A `["True"]` / `["False"]` list written as a workaround stops matching; change it to lowercase. A whole-number `double`, `float` or `decimal` reads as plain digits (`1.0` -> `"1"`, `1e15` -> `"1000000000000000"`, `1234567.0m` -> `"1234567"`) on every runtime; before, `decimal` kept its scale and .NET Framework printed `1E+15`.
  - **`PROP_SEMVER_*` accepts abbreviated versions.** `"2"` and `"2.0"` read as `2.0.0` on both the context and the rule side, so a context `version = "4.1"` now matches "greater than `4.0.18`" (before, an abbreviated version never matched). A `v` prefix is still invalid. The public `SemanticVersion.TryParse` / `Parse` stay strict SemVer 2.0.
  - **`PROP_BEFORE` / `PROP_AFTER` parse one strict grammar, on both the context value and the rule value.** Accepted: a number (epoch ms), an all-digit string (epoch ms), or RFC3339 with `Z` or an offset (fractional seconds allowed). Date-only (`"2024-11-01"`), offset-less (`"2024-11-01T00:00:00"`) and free-form (`"Nov 1 2024"`) strings no longer parse, so the criterion does not match; before, `DateTimeOffset.TryParse` accepted them and read them as UTC. Rules written by the Quonfig UI or `qfg` already store epoch ms, and `qfg verify` rejects the other forms.
  - Approved as a minor under Decision 1 (qfg-goi1.5).
- **Docs: the README says that the SDK adds the `qfg login` email as `quonfig-user.email` to every evaluation by default, and how to turn that off (qfg-goi1.2.41).** No code change.
- **Fixed (patch): an SSE connect to a peer that accepts the connection but never sends response headers no longer wedges streaming forever (qfg-goi1.2.37).** The read watchdog only arms once headers arrive, and the stream request has no `HttpClient.Timeout`, so such a peer (a hung proxy or load balancer) left the client waiting on one connect attempt indefinitely and never reconnected. Each connect now waits at most 90 s for headers, then logs a `Warning` and reconnects with the usual backoff. The 90 s bound is fixed and separate from `SseReadTimeout` on purpose: api-delivery sends headers with the first event, which on a cold workspace is the 30 s heartbeat, so a header wait tied to a short read timeout would reconnect forever (as sdk-go and sdk-java found under the chaos latency scenario). Same fix as sdk-go and sdk-java.

## 1.6.0 - 2026-10-09

- **Fixed: evaluation-summary telemetry grew one counter per evaluation for a `json` config whose value comes from an `ENV_VAR` (qfg-goi1.2.2).** The SDK re-parses that value into a new dictionary on every evaluation, and counters were grouped by object reference, so a window of 200k `GetJson` calls kept about 135 MB and sent a 26 MB telemetry POST. Counters now group JSON objects, arrays and string lists by their canonical JSON text (object keys sorted), so equal values share one counter. `TelemetryMaxEvaluationSummaries` (10,000) now caps the distinct counters per window, as in sdk-go, instead of only the distinct config keys; a new counter past the cap is not recorded, and counters already recorded keep counting.
- **Fixed: a `decryptWith` key config is now evaluated in the client's environment, so an environment-scoped key rule applies (qfg-goi1.2.14).** The key config was evaluated with no environment, so only its default rules applied. In a workspace whose key config has a default rule plus an environment rule (for example a default `QUONFIG_ENCRYPTION_KEY` rule and a `production` `QUONFIG_ENCRYPTION_KEY_PROD` rule), every secret in that environment was decrypted with the default key and failed (`QuonfigDecryptionException`, or `Reason.Error` from `Get*Details`), while `GetString` on the key config itself returned the environment's key. This matches sdk-go, sdk-node, sdk-java and sdk-ruby. **Edge that changes:** a secret encrypted with the *default* key, read in an environment whose key rule points at a different key, decrypted before and now fails, as it already does in those SDKs; re-encrypt it with that environment's key. The public `Resolver.KeyResolver` delegate and `Resolver.Resolve` overloads are unchanged.
- **Fixed: the fallback poller no longer wakes every 5 ms while idle (qfg-goi1.2.15).** With SSE connected (the normal state, and the poller is on by default) its worker waited for an SSE state change by looping a 5 ms `Task.Delay`, about 200 timer wakeups per second for the life of every client (measured at about 11% of a CPU core per idle client). It now parks on a signal that `SetSseConnected` completes, plus one deadline timer, so an idle client wakes only on an SSE state change, its threshold or interval deadline, or shutdown. State edges are still delivered immediately, including one that lands while the worker runs its callbacks or fetch (qfg-vov2).
- **Fixed: `GetJson` and `GetStringList` (and their `Details` variants) return a copy of the stored value, so editing a result no longer changes the config for every other caller (qfg-goi1.2.15).** They returned the client's cached object, so code that added a field to a returned dictionary before serializing it, or edited a returned list, silently changed what later evaluations returned until the next config update. The copy is deep and keeps the runtime types (`Dictionary<string, object?>`, `List<object?>`, `List<string>`, `string[]`), so code that casts the result keeps working. A `defaultValue` you pass is still returned as is. Each call now allocates its own copy, so two calls return different objects (compare by value, not by reference); code that reads a large JSON config in a hot loop should read it once and reuse the result.
- **Fixed: a telemetry failure while recording an evaluation can no longer escape a getter (qfg-goi1.2.15).** For example, a caller editing a `GetJson` result while another thread evaluated the same config could throw `InvalidOperationException` out of `GetJsonDetails`, breaking the 1.5.0 "`Get*Details` never throw" contract. The evaluation result is returned as normal, the client logs one `Warning` for the first such failure, and a JSON value whose canonical text cannot be computed is counted by reference instead of being dropped.
- **Fixed: a `PROP_MATCHES` / `PROP_DOES_NOT_MATCH` rule can no longer pin the calling thread on a catastrophic-backtracking regex (qfg-goi1.2.15).** The regex ran with no time limit on the caller's thread, so a pattern such as `^(a+)+$` against a 29-character input took about 16 s inside one `IsFeatureEnabled` call. Each match now has a 100 ms timeout; a timeout fails closed (the criterion does not match, for both operators), as an invalid pattern already did, and the client logs one `Warning` per config key naming the config and the property (never the context value). A match that finishes within 100 ms is unaffected. A costly pattern on a long input, or a match delayed by a starved thread pool or a GC pause, can hit the limit; that evaluation then does not match, and the warning makes it visible.
- **Fixed: an example context sent in telemetry is the context as it was at evaluation time (qfg-goi1.2.15).** The collector kept a reference to the caller's `ContextSet` (the caller's own object when no `GlobalContext` is set) and read it up to 60 s later at upload, so edits made after the evaluation were sent instead, and an edit during the upload could fail that telemetry window. The context is now copied when an example is kept, after the once-per-hour-per-key rate limit, so the cost is per example, not per evaluation.
- **Fixed: an `ENV_VAR` value that cannot be converted to the config's type no longer appears in the exception message or `ErrorMessage` (qfg-goi1.2.15).** The `QuonfigCoercionException` message (thrown by the plain getters under `OnNoDefault.Throw`, and returned as `ErrorMessage` by `Get*Details`) quoted the raw value twice, once directly and once inside the parser's own message, even for a `confidential` config, and callers and the OpenFeature provider log those messages. It now reads `environment variable "<NAME>" cannot be converted to <type> for config "<key>"`, where `<type>` is the config-file type name (`int`, `string_list`, ...). This is the wording of sdk-go's matching fix (qfg-goi1.2.4, not yet released); sdk-go also appends a sanitized parser reason, which .NET parser messages cannot give without the value, so the parser exception is attached as `InnerException` instead. Message text only; the exception type and `ErrorCode` are unchanged.
- **Fixed: the SSE reconnect after a stream that delivered data is jittered (qfg-goi1.2.15).** It always slept exactly the initial backoff (1 s), so when an api-delivery deploy closed every stream, all clients reconnected in lockstep. That sleep now gets the same +/-20% jitter as the failure backoff, as in sdk-go.
- **Tests: the chaos harness reports `server_metric(...)` expectations as SKIPPED with a reason instead of passing them against a stubbed 0 (qfg-goi1.1.5).** api-delivery exports metrics via OTLP push only and the rig has no scrape endpoint, so `server_metric('quonfig_subscriber_lag_seconds') == 0` used to pass without checking anything. The expression evaluator is now pass / fail / skipped: a skipped leaf is neutral inside AND/OR, so scenario 02 still enforces `connectionState() == 'connected'`. Each skipped expectation prints a `SKIP` line with the reason, and `scripts/run-chaos.sh` ends with a "chaos skipped expressions" tally (also written to the GitHub job summary). Server lag stays covered by the staging drill qfg-47c2.19 and the `QuonfigSubscriberLagHigh` alert. CI/test only; no release needed.
- **Tests: the chaos harness fails an expectation on an `sdkMetric` name the probe does not implement, instead of comparing it against 0 (qfg-goi1.2.23).** `client.sdkMetric('typo_total') == 0` used to pass without checking anything. The probe now reports whether it knows the metric, as sdk-go's does, and the expectation fails with `unknown sdkMetric "<name>": the chaos probe does not implement it`. The probe implements only `quonfig_sdk_worker_restart_total`, so the `quonfig_sse_connect_attempts_total < 100` expectation in scenario 09 (flapping), which passed vacuously, now fails until the probe counts connect attempts. CI/test only; no release needed.
- **Tests: the chaos probe counts `quonfig_sse_connect_attempts_total` (qfg-goi1.2.43).** It adds one for every transition into connected, as sdk-go's probe does. Scenario 09 (flapping) asserts this metric stays below 100 for 30 s; since qfg-goi1.2.23 that expectation failed with `unknown sdkMetric "quonfig_sse_connect_attempts_total"`, which turned the Chaos check red on every push and PR. It is now checked against a real count. CI/test only; no release needed.
- **CI: the chaos and failover-chaos workflows pin integration-test-data `v2026.10.03`, the same tag as the unit tests (qfg-goi1.1.5).** They pinned `v2026.05.13` and `v2026.06.19.1`. The only scenario change in that range is the 60-second freshness hold in `05-sse-down` (qfg-e3ja). api-delivery stays on `main` on purpose (the chaos runs exist to catch its drift); both workflows now write the resolved api-delivery SHA and the ITD tag to the job summary. CI only.
- **CI: the Test workflow regenerates the integration-test-data tests at the pinned tag and fails if they differ from the committed copy (qfg-goi1.1.5).** Before, a tag bump without regenerating kept running the old generated tests. CI only.

## 1.5.1 - 2026-10-03

- **Fixed: when several threads evaluated a config for the first time at once, some of those evaluations failed and returned the fallback with `Reason.Error` / `ErrorCode.General` ("An item with the same key has already been added") (qfg-xmuj).** The evaluator's per-config parse cache now inserts atomically. Present since at least 1.3.0.

## 1.5.0 - 2026-10-02

- **Fixed: the evaluation-summary telemetry marker of an encrypted (`decryptWith`) value is now hashed from the stored ciphertext, not the decrypted plaintext (qfg-2agi.34).** This matches the cross-SDK contract and the integration-test-data case `confidential encrypted string is redacted using ciphertext hash` (`*****936c9`, before: `*****18aa7`). The plaintext was never sent; only the 5-character hash prefix changes.
- **Tests: the integration-test-data suite now runs every case through the public client (qfg-2agi.34).** The generated tests call the typed getter named by each case's `type` (`GetString`, `GetLong`, `GetDouble`, `GetBool`, `GetStringList`, `GetJson`, `GetDuration`) or `IsFeatureEnabled`; they pass the global, block and local context tiers through `GlobalContext`, `WithContext` and the per-call contexts argument instead of merging them in the test; telemetry cases evaluate through a client with a capturing `ITelemetrySender` and assert what the real reporter sends. Raise cases assert the exact exception type, including `QuonfigCoercionException`; the harness no longer throws exceptions itself or maps one exception type to another, and its copy of the resolver, the telemetry value hashing and the weighted-bucket selection is removed. A planted bug in each of these now fails the suite: `GetDuration`, `IsFeatureEnabled`, a typed getter's default, `GlobalContext`, the telemetry reason, telemetry redaction, and raising under `OnNoDefault.Throw`. The rewrite exposed one existing bug, fixed above (telemetry marker of an encrypted value). No behavior change.
- **Fixed: duration values are parsed by one strict ISO-8601 parser that implements the shared Quonfig grammar, for stored and `ENV_VAR`-provided values alike (qfg-2agi.12).** Accepted: `P<n>D`, `T<n>H`, `T<n>M`, `T<n>[.<1-9 digits>]S` in that order, at least one component, ASCII digits, the whole string, up to `P36500D`; milliseconds are exact and rounded half up (`PT0.0005S` = 1 ms, `PT0.999999999S` = 1000 ms). Before, stored values used a lenient parser that accepted `P`, `PT`, `P1DT`, `PT0.5H`, `PT1.5M`, `P0.5D`, `-PT5S`, `P1Y`/`P1M` (as 365/30 days), surrounding whitespace and a trailing newline, read `""` and many malformed strings as `0`, and threw an `OverflowException` at load time on a huge value (dropping that config); `ENV_VAR` values used `XmlConvert` and disagreed with stored values. A malformed duration now follows the malformed-value contract: `GetDuration(key, defaultValue)` returns the default with `Reason.Error` and logs one `Warning` per key (never the raw value); with no `defaultValue`, `GetDuration` under `OnNoDefault.Throw` raises `QuonfigCoercionException`, `GetDurationDetails` reports `Reason.Error`, and `Warn`/`Ignore` return `null`. The same contract now applies to any stored value that a typed getter cannot convert (before: `null` or the default with no log).
- **Changed: under the default `OnNoDefault.Throw`, a plain typed getter called with no `defaultValue` now throws when the config's value cannot be resolved, where it used to return `null` (qfg-2agi.17, qfg-2agi.12).** It throws in exactly these cases: an unset `ENV_VAR` (`QuonfigEnvVarNotSetException`), an `ENV_VAR` that cannot be converted to the config's type (`QuonfigCoercionException`), a decryption failure (`QuonfigDecryptionException`), and a stored value of the right type that the getter cannot convert, for example `GetInt` on a stored integer above `int.MaxValue` (`QuonfigCoercionException`). Before, each of these returned `null` with no log. A missing key still throws `QuonfigKeyNotFoundException` as before. **A config whose value type does not match the getter (for example `GetInt` on a string config) still returns `null` without throwing or logging**, as before; `Get*Details` reports it as `ErrorCode.TypeMismatch`. The plain typed getters are `GetString`, `GetInt`, `GetLong`, `GetBool`, `GetDouble`, `GetStringList`, `GetJson` and `GetDuration`, on the client and on `WithContext`. To keep returning `null`, pass a `defaultValue` or set `OnNoDefault.Warn` / `Ignore`. **The `Get*Details` getters never throw**, under any `OnNoDefault` policy: a missing key or a value that cannot be resolved returns details with `Reason.Error`, an `ErrorCode` (`FlagNotFound`, `TypeMismatch` for a stored value that cannot be converted, `General` for `ENV_VAR` and decryption failures) and the default (or `null`). In every mode the client logs one `Warning` per config key for each of the throwing cases above except a missing key; the warning never contains the raw value. `IsFeatureEnabled` is unchanged.
- **Changed: `Get*Details` no longer throws `QuonfigKeyNotFoundException` for a missing key under `OnNoDefault.Throw` (qfg-2agi.12).** It returns details with `Reason.Error`, `ErrorCode.FlagNotFound` and the default (or `null`), as it already did under `Warn` / `Ignore`. The plain typed getters still throw for a missing key. This keeps the OpenFeature provider, which calls `GetStringListDetails` / `GetJsonDetails` with no default, on the error-reason path.
- **Tests: a client-level test now proves a confidential value evaluated through the public client reaches the evaluation-summary telemetry only in its redacted `*****<md5>` form (qfg-2agi.16).** No behavior change.
- **Tests: the context-merge rule is now pinned (qfg-2agi.38).** New tests with disjoint attributes prove that a named context from a higher tier replaces the whole same-named context and that named contexts it does not mention are kept, for `GlobalContext` + per-call, `GlobalContext` + `WithContext`, nested `WithContext`, and the dev-only `quonfig-user` context under a customer `GlobalContext`. The XML docs on `QuonfigOptions.GlobalContext` and `BoundQuonfig` now say "per named context" instead of the ambiguous "key-by-key". No behavior change.
- **Tests: integration-test-data DURATION cases are now asserted through the public `GetDuration` and `GetDurationDetails` with integer-exact milliseconds (qfg-2agi.4).** The test-only ISO-8601 parser and the +/-1ms tolerance are removed from the harness. No behavior change.

## 1.4.0 - 2026-09-28

- **Changed: a weighted rollout that hashes on a property missing from the context now hashes an empty value, so every such caller gets the same variant for that flag (qfg-9dxb.8).** In 1.3.0 such callers always got the first variant, even one with weight 0. A null value counts as missing. `EvaluationDetails.Metadata` reports `hashPropertyMissing: true` and the client logs one `Warning` per flag. New public members: `EvaluationMatch.MissingHashPropertyName`, an `EvaluationMatch.Matched` overload, and a `Resolver.Resolve` overload that report the missing property.
- **Fixed: a weighted rollout with no hash property configured now picks a random variant on every evaluation, weighted by the weights (qfg-t9wo).** In 1.3.0 it always served the first variant.
- **Changed: once the client holds versioned config, a payload with no generation is ignored instead of moving the client back to older config (qfg-9dxb.9).** Only a delivery server with a damaged git store sends such a payload. The client picks up that server's config at the next config change. A client that has never received a real generation still installs every payload.
- **Fixed: a segment or decryption key that references itself (directly or through a chain) no longer crashes the process with a `StackOverflowException` (qfg-9dxb.7).** The segment is treated as not matching; the decryption fails like a wrong key and the getter returns its fallback.
- **Fixed: a 200 response or SSE event that isn't a config payload (for example `{}` from a proxy) is ignored instead of wiping every key (qfg-9dxb.3).** HTTP tries the next URL.

## 1.3.0 - 2026-09-25

- **Fixed: the SDK now reports its real version in `X-Quonfig-SDK-Version`; previously `dotnet/0.0.1` (qfg-pkig).** `SdkInfo.Version` was a hand-synced literal that stayed at `0.0.1` while the package shipped 1.0.0 -> 1.2.2, so api-delivery and api-telemetry saw every .NET client as `dotnet/0.0.1`. It is now read from the assembly's informational version (fed by `Directory.Build.props`, `+buildmetadata` stripped), so it cannot drift. `SdkInfo.Version` changes from a `const` to a `static readonly` field (same name and type; code that used it in a constant expression, such as an attribute argument, must read it at runtime instead).
- **`ContextUploadMode` now defaults to `PeriodicExample` (was `ShapesOnly`) — more context data is sent to Quonfig by default (qfg-y8je.10).** With `ShapesOnly` the SDK uploaded only context field names and types. With `PeriodicExample` it additionally uploads **example contexts**: for each distinct context `key` (or `trackingId`), at most once per hour, the full evaluation context of that evaluation — every named context (`user`, `team`, ...) including the `GlobalContext`, with **all property values** (for example `user.email`, `user.name`, `team.plan`). Contexts with neither a `key` nor a `trackingId` are never sampled. This matches every other Quonfig SDK (decided 2026-09-25) and powers the dashboard's example-context drill-down. **To keep the old behavior set `ContextUploadMode = ContextUploadMode.ShapesOnly`** (field names and types only, no values), or `ContextUploadMode.None` to send no context data at all; setting `CollectEvaluationSummaries = false` as well turns telemetry off entirely.
- **Telemetry transport policy (qfg-y8je.10).** Telemetry POSTs now have a 15s overall deadline (was 30s, `TelemetryTimeout`) and, on net8.0 when the SDK builds its own HTTP handler, a 5s connect/TLS deadline (`TelemetryConnectTimeout`; an injected `HttpMessageHandler` is never modified). A failed batch (timeout, network error, 408, 429, 5xx) is kept byte-for-byte and resent unchanged, never merged with newer data, so the server dedups a resend of a batch that did land; before, it was dropped. Resends happen no sooner than 30s after a failure and honor `Retry-After` up to 10 min. The retained queue is capped at 5 batches / 2MB / 5 min (oldest dropped; a batch larger than the byte cap is never kept). At most one POST is in flight; the flush interval is a fixed 60s (the adaptive backoff is gone). 401/403/404 disable telemetry for the process with one error; any other 4xx drops that batch with one error. **Logging** goes through `QuonfigOptions.Logger`: a failed POST logs at `Debug`, one `Warning` when data is actually dropped (then a summary at most every 10 min), one `Information` on recovery. Before this, a failure logged a `Warning` every time.
- **A timed-out telemetry POST no longer stops telemetry for the life of the process (qfg-y8je.1).** The sender's `HttpClient.Timeout` (30s) surfaced as a `TaskCanceledException`, which the reporter treated as a shutdown: the flush loop exited and no further telemetry was ever sent, so a single slow api-telemetry response (e.g. a backend stall) silently ended all telemetry. A per-request timeout is now an ordinary failed POST (the batch is kept and resent, see above) and the loop keeps ticking. Contract test T1 pins it.
- **`CloseAsync()` / `DisposeAsync()`** sends the live window once with a 5s deadline and no longer waits on kept batches; it never blocks shutdown on a slow telemetry endpoint. The built-in telemetry `HttpClient` is now disposed on close.
- **Memory caps:** evaluation-summary keys, context-shape fields (before: only context names were capped, so fields grew with traffic) and example contexts are capped at 10,000 per window, and the example-context rate-limit map at 100,000. Keys already recorded keep counting at the cap.
- **New options** on `QuonfigOptions`: `TelemetryTimeout` (15s), `TelemetryConnectTimeout` (5s), `TelemetryMaxRetainedBatches` (5), `TelemetryMaxRetainedBytes` (2,097,152), `TelemetryMaxRetainedAge` (5 min), `TelemetryMaxEvaluationSummaries`, `TelemetryMaxContextShapeFields`, `TelemetryMaxExampleContexts` (10,000 each). Non-positive values fall back to the default. `TelemetryInitialDelay` and `TelemetryMaxInterval` are kept for source compatibility but no longer used: the first POST happens one `TelemetryFlushInterval` after start.
- **Public telemetry types:** `HttpTelemetrySender.DefaultTimeout` is now 15s. `TelemetryReporter.FlushAsync` sends the live window now and no longer throws on a failed POST; `CurrentInterval` is the fixed flush interval; `FlushAndApplyBackoffAsync` is deprecated (runs `FlushAsync`, returns `false` while POSTs are failing); the constructor's `initialDelay` / `maxInterval` are ignored. A custom `ITelemetrySender` that throws is treated as a retryable failure. No wire change, no removed public API, no new dependencies.

## 1.2.2 - 2026-09-14

- **Only a strictly older payload counts as `guardRejected` (qfg-e206, qfg-rr5b).** The reject-older install guard drops any envelope that does not strictly advance the held generation, and every drop was reported as a `guardRejected` failover counter. Two ordinary server behaviors re-deliver an envelope the client already holds at the **same** generation — api-delivery's SSE `sendInitialConfig` re-sends the current envelope on every connect (SDK clients send no `Last-Event-Id`), and a config poll with an empty per-leg ETag slot (a fresh transport, a reconnect, the fallback poller's engage-time fetch) answers with a full 200 — so a perfectly healthy client accumulated one `guardRejected` per SSE reconnect and per cold-ETag poll. `guardRejected` feeds the `sdk_failover` alerting signal, where it is supposed to mean "a leg tried to move us backwards". It now counts **only** a strictly older payload (incoming generation **<** held). An equal-generation re-delivery is a silent no-op: it is still not installed, and it still advances (or, on the SSE push path, still does not advance) `LastSuccessfulRefresh` exactly where it did before — only the counter branch changed. The unversioned carve-out (incoming generation `<= 0` installs rather than being rejected) is untouched. **Operational note: `guardRejected` reads LOWER on 1.2.2 than on 1.2.1 for identical traffic** — the drop is the removal of same-generation re-delivery noise, not a behavior regression; a steady-state client should now report 0. No wire-format, ClickHouse, or dashboard-query change, no public API change, and no new dependencies.

## 1.2.1 - 2026-08-19

- **Fallback poller no longer loses an SSE state edge (qfg-vov2).** The Layer 2 fallback poller decided each tick's wait duration while holding its lock, then released the lock, ran that tick's side effects (engage/disengage callbacks and the fetch), and only then sampled `_sseConnected` a **second** time to establish the baseline it watches for a connection-state change. Any `SetSseConnected()` delivered in that gap was already folded into the baseline, so it never registered as an edge and the worker slept the **full** duration it had decided on: **one hour** on the connected branch, one poll interval on the engaged one. In the severe direction an SSE disconnect that landed in the gap left Layer 2 idle for up to an hour — precisely the outage Layer 2 exists to cover — with the client serving stale config and no fallback polling; in the symmetric direction a reconnect that landed in the gap kept the poller fetching over a healthy stream for a full interval before disengaging. The wait now takes the state the decision was made against as an explicit baseline (and checks it once before the first sleep), so a change in the gap is seen immediately. This matches sdk-go, whose `fallback_poller.go` latches state edges on a buffered channel and cannot lose them. Behavior-only fix; no API change, no new dependencies.

## 1.2.0 - 2026-07-08

- **`QUONFIG_BACKEND_SDK_KEY` / `QUONFIG_ENVIRONMENT` env-var fallbacks (qfg-2qcq.1).** `QuonfigOptions.SdkKey` now falls back to the `QUONFIG_BACKEND_SDK_KEY` env var and `QuonfigOptions.Environment` falls back to `QUONFIG_ENVIRONMENT` when the matching option is left unset, so a service that exports the canonical vars (as `qfg run` and the `fly.*.toml` configs do) can construct with a bare `new Quonfig.Sdk.Quonfig(new QuonfigOptions())`. Precedence is **explicit option > env var** in both cases, matching sdk-go, sdk-node, sdk-python, and sdk-java. In HTTP+SSE (delivery) mode an env-provided `QUONFIG_BACKEND_SDK_KEY` satisfies the SDK-key requirement; in datadir mode an env-provided `QUONFIG_ENVIRONMENT` satisfies the environment requirement. A `QUONFIG_ENVIRONMENT` pin still no-ops (with the existing WARN) in delivery mode, where the SDK key determines the active environment. The `QuonfigOptions.EnvLookup` override still governs the lookup for tests/DI. Additive and backward-compatible; no new dependencies.

- **Runtime telemetry is now actually emitted (qfg-gxm6).** The live client never constructed its `TelemetryReporter`, so sdk-net emitted **zero** runtime telemetry of any kind — evaluation summaries, context shapes/examples, and the qfg-41nh.18 failover counters were all dead despite the collectors and wire format being correct and unit-tested. The client now constructs the reporter (and feeds the evaluation-summary + context collectors from the real evaluation call sites) whenever telemetry is enabled and a sender resolves — delivery mode with an SDK key, or an injected sender. It starts a periodic flush loop and flushes once more on `CloseAsync`/dispose, mirroring sdk-java's reporter lifecycle. Confidential / encrypted values are redacted to the cross-SDK `*****<md5-prefix>` reportable marker before any summary reaches the wire (never plaintext). The existing opt-out is honored: `CollectEvaluationSummaries = false` **and** `ContextUploadMode = None` constructs no reporter and emits nothing. New additive options mirror sdk-java for DI/testing and tuning: `TelemetrySender`, `TelemetryInitialDelay` (8s), `TelemetryFlushInterval` (60s), `TelemetryMaxInterval` (600s). No new dependencies.

- **`QUONFIG_DOMAIN` support + SSE stream follows `ApiUrls` (qfg-41nh.27).** The SDK now derives `ApiUrls` and `TelemetryUrl` from the `QUONFIG_DOMAIN` env var (default `quonfig.com`): `primary.<domain>` / `secondary.<domain>` for config fetch and `telemetry.<domain>` for telemetry, matching the other backend SDKs and the CLI. Resolution precedence per field is explicit option > `QUONFIG_DOMAIN` > built-in production default. The SSE `StreamUrls` now **follow** the resolved `ApiUrls` when not set explicitly (each stream host is the api host with `stream.` prepended), so a customer overriding only `ApiUrls` (e.g. to staging) streams from the matching host instead of silently from `stream.primary.quonfig.com`. Explicit `StreamUrls` / `TelemetryUrl` still win. A single explicit `ApiUrls` entry disables automatic failover and logs a warning at construction. All additive and backward-compatible (the built-in defaults are unchanged); no new dependencies.

- **Failover telemetry emission (qfg-41nh.18).** The SDK now records failover-behavior counters and folds them into the periodic telemetry envelope as an additive `failover` event, alongside evaluation summaries and context shapes. The counters are: `hedgeFired` (config-fetch cycles whose parallel hedge fired the secondary leg), `guardRejected` (installs the reject-older ordering guard dropped, on both the HTTP config-fetch and SSE push paths), and `resolvedFromPrimary` / `resolvedFromSecondary` (which upstream leg served each successful HTTP install; SSE installs are not counted). `resolvedFromLkg` is reserved and always `0`. The event carries no user data, is emitted only when at least one counter is non-zero in the flush window (a healthy client emits nothing), and honors the existing telemetry opt-out (`CollectEvaluationSummaries = false` **and** `ContextUploadMode = None` records nothing). The wire field names are camelCase, matching the cross-SDK contract (mirrors sdk-go). No new dependencies.

## 1.1.1 - 2026-07-03

Backward-compatible patch (qfg-41nh.8, part of the coordinated 1.1.1 hardening train).

- **SSE stream pinned to the primary (the f05 invariant).** The reconnect loop previously walked the whole `StreamUrls` list, so an outage on the primary stream endpoint silently repointed the long-lived SSE stream at the secondary — binding real-time config freshness to the mirror, which is sized for poll traffic only. The stream is now pinned to `StreamUrls[0]` and a dead primary is retried forever with the existing exponential backoff; SSE never fails over. During a stream outage the Layer 2 fallback poller (whose hedged HTTP fetch keeps BOTH `ApiUrls` legs) covers freshness. The failover chaos suite's f05 probe, previously hardcoded off, is now wired to the client's real stream-leg bookkeeping, so a regression that reintroduces stream-leg walking fails CI.
- **Honest freshness stamping.** `LastSuccessfulRefresh` no longer advances when an SSE-pushed envelope is REJECTED by the reject-older guard — a stale replay loop previously reported an effectively frozen client as fresh. Conversely, an HTTP poll the server ANSWERS with nothing newer to install (a 304, or a same/older-generation payload the guard discards) now DOES advance the stamp: a successful poll is a successful refresh (sdk-go semantics).
- **Operator logging.** With any wired `ILogger` the client now emits: one startup line announcing the chosen polling mode (`quonfig: polling configuration mode=...`, Information), a Warning when the Layer 2 fallback poller ENGAGES (SSE down past threshold — the outage signal to alert on), and an Information line when it DISENGAGES (SSE recovered). The default logger remains the no-op `NullLogger`.

## 1.1.0 - 2026-07-01

Backward-compatible minor. Hardens the HTTP config-fetch path for fast, regression-free failover.

- **Parallel-failover hedge on the HTTP config-fetch (qfg-7h5d.1.14).** The init/refresh config fetch is now a parallel hedge: the SDK fires the **primary** URL first and, only if it answers within the hedge delay (~2s), the primary wins and the **secondary is never contacted** (cold standby, zero extra load on a healthy system). If the primary is slow past the hedge delay or errors fast, the SDK *also* fires the secondary **in parallel** (without cancelling the primary). Each arriving leg is installed through the existing reject-older guard, so watermark-max falls out: the higher `Meta.generation` wins, a late older payload never regresses an established client, and a late newer payload heals forward. SSE is untouched by the hedge. (Correction: this entry originally claimed SSE "never fails over" — at 1.1.0 the stream still walked the `StreamUrls` list on reconnect; the primary pin shipped in the next patch, see Unreleased.)
  - Two new additive options: `QuonfigOptions.ConfigFetchHedgeDelay` (default ~2s — how long to wait for the primary before hedging the secondary) and `QuonfigOptions.ConfigFetchHedgeAbort` (default ~6s — the per-leg hard-abort deadline). The existing `ConfigFetchTimeout` is unchanged and still governs the sequential `FetchAsync` path. A warning is logged at construction if `InitTimeout <= ConfigFetchHedgeAbort`.
  - **Backward-compatible behavioral notes.** `resolvedFrom` may now return `"primary"` in a fast-both topology where 1.0.0 (sequential) returned `"secondary"` only on a primary failure; an extra post-ready config-update callback may fire when a late-but-newer leg heals forward; and ETags are now tracked **per leg** (each URL has its own slot) so a 304 from one leg can no longer mask the other and there is no cross-leg ETag data race.

- **Failover + canonical-ordering reliability (qfg-7h5d.1.11).** Two additive, backward-compatible hardening changes proven red→green against the shared failover + ordering chaos corpus:
  - **Per-URL config-fetch timeout.** Each failover leg now gets its own deadline so a hung or slow primary aborts fast (~3s default) and the secondary is reached within the overall `InitTimeout`, instead of the primary starving the whole budget. Tunable via the new `QuonfigOptions.ConfigFetchTimeout` option (default 3s); applies to the initial fetch, the fallback poller, and in-band refresh.
  - **Reject-older install guard.** The SDK now reads the monotonic `Meta.generation` watermark and installs a network envelope only if it advances the held generation, with one carve-out for unversioned snapshots (below). A fresh client always accepts its first snapshot; an established client never regresses to an older versioned payload (e.g. on a failover to a stale secondary), and a same-generation snapshot is a no-op. Applies to every network install path (initial fetch, fallback poller, SSE snapshot/update, refresh). Datadir/datafile installs are a local source of truth and bypass the guard.
    - **Install-guard carve-out for unversioned snapshots.** A delivery payload whose `generation` is absent or `<= 0` (e.g. from a server that predates the generation watermark) is installed by an established client rather than rejected as older. Defensive back-compat guard — with servers that emit true generations it never triggers.

## 1.0.0 - 2026-06-06

- **Stable 1.0.0 release.** The Quonfig .NET SDK (`Quonfig.Sdk` and the
  `Quonfig.Sdk.AspNetCore` / `Quonfig.Sdk.Extensions.Logging` / `Quonfig.Sdk.Serilog`
  companions) is now declared stable. No API or behavior changes from 0.0.3 — this is
  a coordinated 1.0.0 version stamp across the entire Quonfig SDK family.

## 0.0.3 - 2026-06-02

- **Token-file dev-context loader, default-on (qfg-bw7g.7).** New `DevContext` loader mirrors sdk-node: it reads the per-domain qfg-login tokens file (`~/.quonfig/tokens.json`, or `tokens-<domain>.json` for non-prod domains derived from `ApiUrls`), parses `userEmail`, and returns a `{ "quonfig-user": { email } }` context. No-ops when the file is missing or has no `userEmail`; logs one warning on parse error. Adds a nullable `EnableQuonfigUserContext` option (`null` = unset). Resolution: explicit option wins, else `QUONFIG_DEV_CONTEXT` env (`true`/`false`), else default `true`. Injection merges **under** the customer `GlobalContext`, so customer keys win on collision. Default-on is inert in production (no tokens file). Config home is overridable via `QUONFIG_CONFIG_HOME`. No new NuGet dependency (System.Text.Json only). Set `EnableQuonfigUserContext = false` or `QUONFIG_DEV_CONTEXT=false` to opt out.

## 0.0.2 - 2026-05-29

Per-environment override fixes for delivery (SDK-key) mode. `0.0.1` shipped without these, so per-environment config overrides were not honored when connecting via an SDK key.

- Parse the singular delivery `environment` block and scope evaluation to `meta.environment` (qfg-64m9)
- In delivery (SDK-key) mode `meta.environment` is authoritative: an explicit `Environment` pin is datadir-only and is ignored in delivery mode, with a WARN logged when one is set (qfg-pinh)

## 0.0.1 - 2026-05-27

First public release of the Quonfig .NET SDK. Greenfield port of the Quonfig client targeting `net8.0` and `netstandard2.0`, published to nuget.org as a four-package family from a single tag. Tracks the [qfg-zp7i epic](https://github.com/quonfig/sdk-net/issues).

All four packages ship in lock-step from this tag:

- `Quonfig.Sdk` — core SDK
- `Quonfig.Sdk.AspNetCore` — ASP.NET Core integration (DI, `IHostedService`, per-request `ContextSet` middleware)
- `Quonfig.Sdk.Extensions.Logging` — dynamic log-level filter for `Microsoft.Extensions.Logging`
- `Quonfig.Sdk.Serilog` — `LoggingLevelSwitch` provider for Serilog

### Core SDK (`Quonfig.Sdk`)

- Bootstrap .NET solution with `Directory.Build.props` / `Directory.Packages.props` central management, `global.json` SDK pin, `dotnet format` gate (qfg-zp7i.1)
- Wire types: `ConfigEnvelope`, `Meta`, `EvaluationDetails<T>`, `ContextSet`, `ContextValue` with implicit conversions (qfg-zp7i.4)
- Datadir loader: workspace JSON tree to in-memory `ConfigStore`, `schemas/` directory excluded (qfg-zp7i.5)
- HTTP transport with Basic auth, ETag handling, and primary to secondary failover (qfg-zp7i.6)
- `Murmur3` + `Resolver` (ENV_VAR, weighted, AES-GCM, type coercion) and `AesGcmCompat` netstandard2.0 polyfill via BouncyCastle (qfg-zp7i.7)
- Rule evaluator + 22 operators + semver matching (qfg-zp7i.8)
- SSE client with Layer 1 read watchdog (90s, `CancellationTokenSource.CancelAfter`) (qfg-zp7i.9)
- Supervisor + `FallbackPoller` (Layer 2, on-failure-only, 120s engage) (qfg-zp7i.10)
- Public `Quonfig` + `BoundQuonfig` + `IQuonfig` facade with `ConnectionState` and `LastSuccessfulRefresh` health primitives (qfg-zp7i.11)
- Telemetry collectors + reporter + HTTP sender (qfg-zp7i.12)

### Companion packages

- `Quonfig.Sdk.AspNetCore`: `AddQuonfig` DI extension, `QuonfigHostedService` lifecycle, `UseQuonfigContext` per-request middleware (qfg-zp7i.16)
- `Quonfig.Sdk.Extensions.Logging`: `AddQuonfigFilter` extension wiring `QuonfigLoggerProvider` into the `ILoggerFactory` pipeline (qfg-zp7i.16)
- `Quonfig.Sdk.Serilog`: `QuonfigLoggingLevelSwitchProvider` that drives a per-logger `LoggingLevelSwitch` from Quonfig config (qfg-zp7i.16)

### Tests, chaos, and CI

- Integration tests + `TestSetup` harness wired into the cross-SDK `integration-test-data` generator (qfg-zp7i.13)
- Chaos suite wired into `integration-test-data/chaos/scenarios/`, scenarios 01-11 green (qfg-zp7i.14)
- CI matrix on `ubuntu-latest` + `windows-latest`, target frameworks `net8.0` + `netstandard2.0` (host: `net8.0` everywhere except Windows + NS2.0 which uses `net48`)
- `dotnet format --verify-no-changes` gates every PR per `.claude/rules/formatters.md`

### Release pipeline

- Tag-triggered `.github/workflows/release.yaml` publishes all four packages lock-step from a single `v*` tag; verifies tag matches `Directory.Build.props` `<Version>` before packing; `dotnet nuget push *.nupkg` + `*.snupkg` with `--skip-duplicate` to nuget.org; auto-creates the GitHub Release from this CHANGELOG section (qfg-zp7i.19)
- Source Link + embedded untracked sources + symbol packages (`.snupkg`) enabled in `Directory.Build.props`
