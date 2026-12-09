#!/usr/bin/env bash
#
# Run the canonical SDK benchmark (integration-test-data bench/, bead qfg-hcu43.6) against this
# checkout of sdk-net and print one JSON line per scenario x case x telemetry x context_mode.
# A person runs this; it is not a CI gate. Wall-clock numbers are rough on a busy machine;
# bytes_per_op is exact.
#
# Usage: scripts/bench.sh [--itd DIR] [--out FILE] [--sdk-version V]
#   --itd DIR   integration-test-data checkout (default: found by walking up from here, the same
#               way the generated integration tests find it)
#   --out FILE  also write the JSON lines to FILE
#
# Takes about 6 minutes: one telemetry flush interval (60 s) before measuring, so every client
# with telemetry at default settings has posted to the sink, then 2 s warmup and 5 x 1 s runs per line.

set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"
exec dotnet run --configuration Release --project bench/Quonfig.Sdk.Bench/Quonfig.Sdk.Bench.csproj -- "$@"
