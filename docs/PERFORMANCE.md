# Load and soak harness (AGW-PERF-001)

[scripts/load/mcp-load.mjs](../scripts/load/mcp-load.mjs) drives the gateway's `/mcp` endpoint with a closed loop of
parallel clients and reports measured latency, throughput and outcome counts. It uses only Node built-ins, starts the
Release server on `127.0.0.1` in Development mode (synthetic mock provider and seeded demo agents), and deletes its
temporary data directory when it exits.

**No service-level objective is published.** The numbers below describe one machine on one day. They are not targets,
not a benchmark claim, and not a capacity figure for any deployment.

## Running it

```bash
dotnet build src/M365Gateway.Server/M365Gateway.Server.csproj -c Release   # the harness needs this build
node scripts/load/mcp-load.mjs                                              # default: tools-list, 10 s, 4 clients, 1 s warm-up
node scripts/load/mcp-load.mjs --mode tool-call --seconds 10 --concurrency 4
node scripts/load/mcp-load.mjs --mode auth-failure --seconds 10
node scripts/load/mcp-load.mjs --help
```

| Option | Default | Limit | Meaning |
|---|---|---|---|
| `--mode` | `tools-list` | `tools-list`, `tool-call`, `auth-failure` | `tools/list` with a valid read-only key; `tools/call` of `m365_user_profile`; `tools/list` with an invalid key |
| `--seconds` | 10 | 1 to 3600 | measured run length |
| `--warmup` | 1 | 0 to seconds-1 | seconds excluded from the statistics |
| `--concurrency` | 4 | 1 to 32 | parallel closed-loop clients |
| `--base-url`, `--key-file` | unset | | run against an existing gateway instead; the harness then does not start or stop it |

Output is JSON on stdout (counts, requests per second, latency in milliseconds with min, p50, p90, p95, p99, max and
mean, outcome counts, per-outcome latency, and the conditions of the run) and one summary line on stderr. The default
run is short and bounded. A soak run is the same command with a longer `--seconds`, for example
`--seconds 1800`; the repository does not run one.

## Settings the harness changes

- `Gateway__Http__PreAuthRequestsPerMinute=0` disables the pre-authentication limiter (default 600 per minute per
  address). Without this the limiter would measure itself rather than the gateway.
- The seeded read-only policy allows 60 read tool calls per minute per agent. Calls beyond that return
  `rate_limited`. This is not changed, so a `tool-call` run longer than about a minute mostly measures the
  rate-limited path. The outcome counts show the mix.

## Measured on this machine

Single runs, not repeated. Latency is end-to-end at the client, in milliseconds, using nearest-rank percentiles.

| Mode | Measured window | Clients | Requests | Requests/s | p50 | p95 | p99 | Outcomes |
|---|---|---|---|---|---|---|---|---|
| tools-list | 9.0 s | 4 | 15,348 | 1,705 | 1.96 | 4.14 | 6.73 | ok 15,348 |
| tools-list | 9.0 s | 16 | 12,962 | 1,437 | 7.83 | 28.89 | 48.10 | ok 12,962 |
| tool-call | 9.0 s | 4 | 12,266 | 1,362 | 1.69 | 8.36 | 31.46 | tool_rate_limited 12,266 |
| tool-call, first calls only | 3.0 s, no warm-up | 1 | 1,881 | 627 | 1.41 | 1.83 | 2.37 | tool_completed 60, tool_rate_limited 1,821 |
| auth-failure | 9.0 s | 4 | 113,865 | 12,652 | 0.26 | 0.54 | 0.84 | http_401 113,865 |

Completed tool calls: the 60 calls that succeeded before the minute limit, from the "first calls only" row, had p50
1.92 ms and p95 4.76 ms. Their maximum was 188 ms, on the first call after start, and that single value sets the p99. Calls answered
`tool_rate_limited` are not tool executions.

**Conditions:** Apple M4 (10 cores), 16 GiB memory, macOS (Darwin 27.0.0, arm64); Node v22.23.2; .NET 10.0.203; Release
build of this branch; Development environment with the mock provider; pre-authentication limiter disabled; a temporary
SQLite database on the same disk; loopback HTTP; client and server on the same machine; host otherwise not quiesced.

## What the numbers do and do not show

- The client and the server share ten cores. At 16 clients the p50 rose about four times over the 4-client run while
  throughput fell, which suggests CPU contention on this host. It does not separate gateway limits from client overhead.
- Authentication rejection is the cheapest path measured. It does not reach the policy engine or a tool.
- Only tool calls go through the policy and audit path, and the completed-call path was sampled for 60 calls. The audit
  chain serialisation that AGW-PERF-002 targets was not measured here.
- The mock provider has no Microsoft Graph latency. Real tenant numbers would differ and are not known.
- The rate-limited `tool-call` row measures the limiter path, not tool execution. Measuring sustained tool execution
  needs a policy with higher read limits, which the harness does not configure.

## Not executed

- Soak runs longer than the 10 to 60 second samples above. The command exists; it was not run.
- Runs against a Docker container, Kubernetes, Azure, or any remote gateway.
- Runs on other hardware, with other concurrency patterns, or with Graph in the loop.
- Any repetition to estimate variance. Each row is one run.
- Any comparison with an SLO. None is published.

`scripts/verify-deploy.mjs` checks offline that the harness uses only Node built-ins, that its default run is bounded,
that it cannot start a container or cloud command, and that it publishes no objective. The helper tests run with
`node --test scripts/test/load-harness.test.mjs`.
