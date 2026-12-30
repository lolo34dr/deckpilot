# DeckPilot Feedback Worker

This Cloudflare Worker forwards DeckPilot feedback to Discord. DeckPilot 2.4.13 uses https://deckpilot-feedback.louis-marley-nono.workers.dev/feedback by default. Its Discord webhook is configured as the Worker secret `DISCORD_WEBHOOK`, so it is absent from the source and Windows app.

- `GET /health` responds with HTTP 204.
- `POST /feedback` accepts a bug or feature report, stable install UUID, and optional editable diagnostic attachment.
- `POST /feedback/screenshot` accepts the same report with a base64 JPEG (up to 512 KiB) and forwards it as a separate attachment.
- Limits are sixty reports per minute overall, four per installation and twenty per IP address in ten minutes. Durable Objects retain counters through Worker restarts.
- Discord success is returned to DeckPilot as HTTP 204. Discord rate limits are passed back as HTTP 429.

Deploy using the Workers module upload API with the `worker.mjs` entrypoint, `FEEDBACK_LIMITS` bound to the `FeedbackRateLimiter` Durable Object, and a SQLite migration that creates the class. Store the webhook using the Worker secrets API as `secret_text`.

## Monitoring

Enable the Cloudflare Cron Trigger `*/5 * * * *` for `deckpilot-feedback` after deploying this version. The scheduled handler reads the webhook from Discord and records the last result in its Durable Object. It creates no Discord message. `GET /health/discord` returns the last result and returns HTTP 503 when the check failed, has never run, or is more than 15 minutes old. `GET /health` checks the Worker independently.

The repository's **Monitor the Discord feedback relay** GitHub Actions workflow checks both public endpoints every 15 minutes and records failures in GitHub Actions. Deploy the Worker and enable its Cron Trigger before enabling the GitHub workflow. GitHub sends workflow failure notifications according to the repository maintainer's notification settings.

Filter Workers Logs by `event = discord_health` for upstream health failures and `event = discord_delivery` for Discord rejections, rate limits and connection failures. The health endpoint exposes the result and timestamp only. The webhook remains in the Worker secret.
