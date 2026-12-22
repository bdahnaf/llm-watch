# LLM Watch

Monitoring for AI applications. It collects one trace per model call, tracks the numbers that matter for LLMs, and opens an incident when something goes wrong.

![Dashboard with sample data](docs/dashboard.png)

Ordinary monitoring sees a wrong answer as a healthy `200 OK`. LLM Watch also tracks whether answers are backed by a source, how often the system has no answer, token use and cost, and whether user questions are drifting away from what the documents cover.

## What it checks

| Rule | Opens an incident when | Likely cause |
|---|---|---|
| `error-rate` | Over 5% of model calls fail | Provider outage, expired key, rate limit |
| `grounding` | Under 90% of answers pass the citation check | Prompt or model change |
| `latency` | 95th percentile is over 8 seconds | Provider slowdown, oversized prompts |
| `token-usage` | Input tokens per call double against the seven-day average | Growing chat history, too many retrieved sections |
| `drift` | Retrieval scores shift, PSI over 0.25 | Users asking about new topics, stale index |

Rules run every minute, with limits in `appsettings.json`. A rule has at most one active incident per application, so an ongoing fault doesn't flood the team. An incident can't be resolved without a root cause and a fix.

## Run it

Needs the .NET 10 SDK. There are no NuGet packages to install.

```bash
cd src
dotnet run --Demo=true --urls http://localhost:5100     # sample data, read-only
ApiKey=choose-a-key dotnet run --urls http://localhost:5100   # real use
```

Send a trace:

```bash
curl -X POST localhost:5100/api/traces -H 'X-Api-Key: choose-a-key' -H 'Content-Type: application/json' \
  -d '{"app":"support-copilot","model":"my-model","outcome":"answered","latencyMs":1800,"tokensIn":1400,"tokensOut":250,"costUsd":0.002,"retrievalScore":1.1}'
```

[support-copilot](https://github.com/bdahnaf/support-copilot) sends these traces when `LLM_WATCH_URL` is set.

## API

| Method and path | Purpose |
|---|---|
| `POST /api/traces` * | Record a model call. Resending the same `traceId` is safe |
| `GET /api/summary?hours=24&app=` | Current and previous period, trends, drift |
| `GET /api/incidents` | List incidents |
| `POST /api/incidents/{id}/acknowledge` * | Take ownership |
| `POST /api/incidents/{id}/resolve` * | Close with `rootCause` and `fix` |
| `GET /health` | Health check |

\* Needs the `X-Api-Key` header. If no key is configured, writes are refused. **Reads are open**, so put the service behind a login if your traffic numbers are private. Traces never contain prompts or answers.

## Test

```bash
dotnet build src -c Release && pip install pytest && pytest tests
```

The tests start the real service and check authentication, validation, KPI values, each stage of an incident, restarts, token growth and drift.

## Design choices and limits

- **File storage:** traces live in memory and in append-only files, so it runs on basic shared hosting. That suits one instance and up to 50,000 traces. More would need a database behind `Store`.
- **PSI for drift:** easy to explain and to calculate by hand. It shows that scores moved, not why.
- **Quiet at low volume:** percentage rules need 20 requests in the window, and drift needs 100 samples in both periods.
- **No notifications yet:** incidents appear on the dashboard and in the log. Email or ServiceNow would be the next step.
- **Not a Datadog or LangSmith replacement:** it shows the checks I think an AI support team needs, in code small enough to read in one sitting.
