# sdk-net benchmark runner

The runner for the canonical SDK benchmark in integration-test-data
[`bench/`](https://github.com/quonfig/integration-test-data/tree/main/bench). Its
`README.md` holds the rules every SDK's runner follows; this one follows them.

```sh
scripts/bench.sh                       # integration-test-data found by walking up, as the tests do
scripts/bench.sh --itd ../integration-test-data --out bench.jsonl
```

- Loads `bench/workspace` through `QuonfigOptions.Datadir` and times the public typed
  getters (`GetBool`, `GetString`); the `miss` scenario calls `GetBool` with
  `defaultValue: false`.
- `telemetry: off` sets `CollectEvaluationSummaries = false` and
  `ContextUploadMode = None`. `telemetry: default` sets only `SdkKey` and `TelemetryUrl`
  (a local sink that answers 200), so the SDK's own HTTP sender runs. sdk-net's first
  telemetry POST comes one `TelemetryFlushInterval` (60 s) after start, so the runner
  waits for one POST per client before measuring.
- `per_call` builds a fresh `Dictionary<string, Dictionary<string, object>>` and a
  `ContextSet` from it on every operation; `reused` builds them once.
- 2 s warmup (and at least 10,000 operations), then 5 runs of at least 1 s; the median
  is reported.
- `bytes_per_op` is the calling thread's `GC.GetAllocatedBytesForCurrentThread()` delta
  per operation: exact, and stable run to run. `allocs_per_op` is null (.NET does not
  count objects). Wall-clock time depends on the machine and what else runs on it.

This is not a CI gate. The golden corpus replay
(`tests/Quonfig.Sdk.Tests/Golden/`) is what holds evaluation outputs fixed.
