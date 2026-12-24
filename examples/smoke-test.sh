#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "$0")"
logs=$(mktemp -d)
pids=()
cleanup() {
    local status=$?
    trap - EXIT
    if [ "${#pids[@]}" -gt 0 ]; then
        kill "${pids[@]}" 2>/dev/null || true
        wait "${pids[@]}" 2>/dev/null || true
    fi
    if [ "$status" -ne 0 ]; then
        for log in "$logs"/*.log; do
            tail -n 30 "$log" >&2
        done
    fi
    rm -rf "$logs"
    exit "$status"
}
trap cleanup EXIT

run_example() {
    local name="NetMetric.Examples.$1"
    shift
    exec "${DOTNET:-dotnet}" "$name/bin/Release/net10.0/$name.dll" "$@"
}

wait_for() {
    for ((attempt = 0; attempt < 30; attempt++)); do
        for pid in "${pids[@]}"; do
            kill -0 "$pid" || return 1
        done
        if "$@"; then
            return
        fi
        sleep 1
    done
    echo "Timed out: $*" >&2
    return 1
}

check_query() {
    python3 - "$1" <<'PY'
import json
import sys
from urllib.error import URLError
from urllib.parse import urlencode
from urllib.request import urlopen

try:
    with urlopen("http://127.0.0.1:19090/api/v1/query?" + urlencode({"query": sys.argv[1]}), timeout=2) as response:
        result = json.load(response)
except (OSError, URLError):
    sys.exit(1)

samples = result.get("data", {}).get("result", [])
sys.exit(not (result["status"] == "success" and len(samples) == 1 and float(samples[0]["value"][1]) == 1))
PY
}

export NETMETRIC_OTLP_ENDPOINT=http://127.0.0.1:14318/v1/metrics
"${OTELCOL:-otelcol-contrib}" --config=otel-collector.yml > "$logs/collector.log" 2>&1 &
pids+=("$!")
"${PROMETHEUS:-prometheus}" --config.file=prometheus.yml --storage.tsdb.path="$logs/data" \
    --web.listen-address=127.0.0.1:19090 > "$logs/prometheus.log" 2>&1 &
pids+=("$!")
wait_for curl -fs --max-time 2 -o /dev/null http://127.0.0.1:9464/metrics
wait_for curl -fs --max-time 2 -o /dev/null http://127.0.0.1:19090/-/ready
(run_example AspNetCore --urls http://127.0.0.1:5080) > "$logs/aspnetcore.log" 2>&1 &
pids+=("$!")
(run_example Worker) > "$logs/worker.log" 2>&1 &
pids+=("$!")
(run_example Console) > "$logs/console.log" 2>&1

wait_for check_query 'netmetric_example_up{job="aspnetcore"}'
echo "ASP.NET Core: native Prometheus scrape returned 1."
for service in netmetric-aspnetcore netmetric-worker netmetric-console; do
    wait_for check_query "netmetric_example_up{job=\"collector\",service_name=\"$service\"}"
    echo "$service: OTLP via Collector and Prometheus returned 1."
done
