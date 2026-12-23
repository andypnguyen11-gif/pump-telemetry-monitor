# Operations view and the metrics behind it

## Why

The host's metrics all answer one question: is the pipeline keeping up? Nothing measured the alerts themselves, or showed the pumps over time. And the metrics that did exist were only visible in Grafana, which runs in local Compose and not on the public demo.

## What it adds

1. **Metrics about the alerting.** Did a trend warning come true, and how much notice did it give? How long did an alert wait for an operator? How long did a condition last? What is active and unacknowledged now?
2. **Metrics about the pumps.** Each pump's last reading as gauges, and its headroom to each critical limit.
3. **A second view on the page, Operations,** that shows the same things to someone with only a browser: a scorecard, a headroom table, and a chart of every measurement of every pump with its limits and alerts drawn on it.

The current page stays as it is and becomes the Pipeline view. It follows one message at a time. Operations looks across time. Mixing the two would blur both.

## Decisions

| Question | Choice | Why |
|---|---|---|
| Where is the scorecard worked out? | In the host, in `AlertInsights`, an `IPipelineObserver` | The detector stays unaware of it, so measuring the alerts cannot change them. One place feeds both the metrics and the page |
| What is a hit? | A trend warning followed by the critical alert of the same pump and measurement | The trend aims at the critical limit. A warning level on the way up is not yet the outcome |
| What is a miss? | No such alert within 30 seconds, or a second warning for the same measurement first | The warning promises 15 seconds. Twice that is generous, and a second warning means the first climb stopped |
| How is time measured? | Between the stamps on the messages | The same rule as the silence check: a consumer that falls behind must not stretch a lead time |
| How does the scorecard know which measurement a trend warning is about? | From the start of the alert's text | An `Alert` carries no measurement field, and adding one to the core for the host's benefit is the wrong direction. A test runs the real detector so a change to the wording fails loudly |
| Where does chart history come from? | Postgres, through `GET /api/history`, then the live event stream | The readings are already stored. The page already receives every reading live |
| How is history kept small? | `date_bin` into about 240 points a pump at any time span | The answer is the same size for 5 minutes and for 2 hours |
| Average or worst value in a point? | Worst: highest pressure, temperature, and vibration, lowest flow | An average would erase a one reading spike, which is exactly what an operator is looking for |
| What with no database? | The endpoint answers with nothing and the charts fill from the live stream | The host must run without its extras |
| Chart library? | None. Hand drawn SVG, like the existing sparkline | Sixteen small line charts need a scale and a path. The arithmetic is pure and tested |
| One scale for headroom? | Distance to the critical limit as a percentage of the limit, kept within -100 to 100 | Four units become one question: which pump is closest to trouble |

## Shape

- `Metrics/PlantMetrics`, `Metrics/AlertInsights`, `Metrics/Headroom` in the host. `pump.alerts.raised` gains a `severity` label.
- `Storage/History` and two queries on `TelemetryStore`: `HistoryAsync` and `AlertsSinceAsync`.
- `GET /api/insights`, `GET /api/history?minutes=`, and `limits` in `GET /api/state`.
- `ui/src/operations`: `history.ts`, `chart.ts`, `headroom.ts` (pure), and `OperationsView`, `TrendChart`, `Scorecard`, `HeadroomTable` (drawing only). The reducer in `state.ts` gains `limits`, `insights`, and `history`, which outlive a run.
- The view is chosen by the address (`#operations`), so it can be linked to.
- New panels in the Grafana dashboard for the pumps and the alerting.

## Testing

- `AlertInsights`, `PlantMetrics`, and `Headroom`: unit tests with a fake clock as a source of timestamps and one exact answer each, read back through a `MeterListener`.
- The two queries: against a real Postgres.
- The endpoints: through the real web host on a free port.
- The page's arithmetic and reducer: Vitest.
- The page itself: Playwright, in `ui/e2e`, against a running host. Not in CI, because it needs a host to talk to.

## Not included

- No change to the detector or any alert rule.
- No Grafana on the public demo.
- The scorecard is kept in memory and starts again when the host restarts.
