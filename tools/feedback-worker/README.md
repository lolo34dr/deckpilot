# DeckPilot Feedback Worker

This Cloudflare Worker forwards DeckPilot feedback to Discord. DeckPilot 2.4.12 uses https://deckpilot-feedback.louis-marley-nono.workers.dev/feedback by default. Its Discord webhook is configured as the Worker secret `DISCORD_WEBHOOK`, so it is absent from the source and Windows app.

- `GET /health` responds with HTTP 204.
- `POST /feedback` accepts a bug or feature report, stable install UUID, and optional editable diagnostic attachment.
- Limits are sixty reports per minute overall, four per installation and twenty per IP address in ten minutes. Durable Objects retain counters through Worker restarts.
- Discord success is returned to DeckPilot as HTTP 204. Discord rate limits are passed back as HTTP 429.

Deploy using the Workers module upload API with the `worker.mjs` entrypoint, `FEEDBACK_LIMITS` bound to the `FeedbackRateLimiter` Durable Object, and a SQLite migration that creates the class. Store the webhook using the Worker secrets API as `secret_text`.
