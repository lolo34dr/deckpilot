const MAX_BODY_BYTES = 64 * 1024;
const MAX_DIAGNOSTICS_LENGTH = 8000;
const INSTALLATION_ID_PATTERN =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[1-8][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i;

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    if (url.pathname === "/health" && request.method === "GET") return new Response(null, { status: 204 });
    if (url.pathname !== "/feedback") return new Response(null, { status: 404 });
    if (request.method !== "POST") return new Response(null, { status: 405, headers: { Allow: "POST" } });

    if (Number(request.headers.get("content-length") || 0) > MAX_BODY_BYTES) {
      return new Response(null, { status: 413 });
    }

    let body;
    try {
      const text = await request.text();
      if (new TextEncoder().encode(text).byteLength > MAX_BODY_BYTES) {
        return new Response(null, { status: 413 });
      }
      body = JSON.parse(text);
    } catch {
      return new Response(null, { status: 400 });
    }
    if (!body || typeof body !== "object" || Array.isArray(body)) {
      return new Response(null, { status: 400 });
    }

    const category = body.type === "bug"
      ? "Bug"
      : body.type === "feature"
        ? "Demande de fonctionnalité"
        : null;
    const title = typeof body.title === "string" ? body.title.trim() : "";
    const description = typeof body.description === "string" ? body.description.trim() : "";
    const installationId = typeof body.installationId === "string" ? body.installationId : "";
    const diagnostics = typeof body.diagnostics === "string" ? body.diagnostics.trim() : null;

    if (!category || title.length < 1 || title.length > 120
      || description.length < 1 || description.length > 1700
      || !INSTALLATION_ID_PATTERN.test(installationId)
      || (body.diagnostics != null && diagnostics == null)
      || (diagnostics && diagnostics.length > MAX_DIAGNOSTICS_LENGTH)) {
      return new Response(null, { status: 400 });
    }

    let retryAfter = await consumeLimit(env.FEEDBACK_LIMITS, "global", 60, 60_000);
    if (retryAfter != null) return rateLimited(retryAfter);

    retryAfter = await consumeLimit(env.FEEDBACK_LIMITS, "install:" + installationId, 4, 600_000);
    if (retryAfter != null) return rateLimited(retryAfter);

    const clientIp = request.headers.get("cf-connecting-ip");
    if (clientIp) {
      const hashedIp = await sha256(clientIp);
      retryAfter = await consumeLimit(env.FEEDBACK_LIMITS, "ip:" + hashedIp, 20, 600_000);
      if (retryAfter != null) return rateLimited(retryAfter);
    }

    const payload = {
      allowed_mentions: { parse: [] },
      embeds: [{
        title,
        description,
        color: body.type === "bug" ? 0xd97757 : 0x9b8cff,
        fields: [
          { name: "Type", value: category, inline: true },
          { name: "Installation", value: installationId, inline: false },
        ],
        timestamp: new Date().toISOString(),
      }],
      attachments: diagnostics
        ? [{ id: 0, filename: "deckpilot-diagnostic.txt", description: "Rapport de diagnostic DeckPilot" }]
        : [],
    };

    const webhook = new URL(env.DISCORD_WEBHOOK);
    webhook.searchParams.set("wait", "true");
    const discordForm = new FormData();
    discordForm.set("payload_json", JSON.stringify(payload));
    if (diagnostics) {
      discordForm.set("files[0]", new Blob([diagnostics], { type: "text/plain;charset=utf-8" }), "deckpilot-diagnostic.txt");
    }

    try {
      const response = await fetch(webhook, { method: "POST", body: discordForm, redirect: "manual" });
      if (response.ok) return new Response(null, { status: 204 });
      if (response.status === 429) {
        let delay = Number(response.headers.get("retry-after")) || 60;
        try {
          const result = await response.json();
          if (Number.isFinite(result.retry_after)) delay = Math.ceil(result.retry_after);
        } catch { }
        console.warn("Discord a limite un retour.");
        return rateLimited(delay);
      }

      console.error("Discord a refuse un retour.", { status: response.status });
      return new Response(null, { status: 502 });
    } catch (error) {
      console.error("La connexion au webhook Discord a echoue.", { name: error?.name ?? "Error" });
      return new Response(null, { status: 502 });
    }
  },
};

export class FeedbackRateLimiter {
  constructor(state) {
    this.state = state;
    this.state.storage.sql.exec(
      "CREATE TABLE IF NOT EXISTS rate_window (id INTEGER PRIMARY KEY CHECK(id = 1), count INTEGER NOT NULL, reset_at INTEGER NOT NULL)",
    );
  }

  async fetch(request) {
    if (request.method !== "POST") return new Response(null, { status: 405 });

    let limit;
    let windowMs;
    try {
      ({ limit, windowMs } = await request.json());
    } catch {
      return new Response(null, { status: 400 });
    }

    if (!Number.isInteger(limit) || limit < 1 || limit > 100
      || !Number.isInteger(windowMs) || windowMs < 1000 || windowMs > 86_400_000) {
      return new Response(null, { status: 400 });
    }

    const now = Date.now();
    const row = this.state.storage.sql.exec("SELECT count, reset_at FROM rate_window").toArray()[0];
    if (row && now < row.reset_at && row.count >= limit) {
      return Response.json({ retryAfter: Math.ceil((row.reset_at - now) / 1000) }, { status: 429 });
    }

    if (!row || now >= row.reset_at) {
      this.state.storage.sql.exec(
        "INSERT INTO rate_window (id, count, reset_at) VALUES (1, 1, ?) ON CONFLICT(id) DO UPDATE SET count = 1, reset_at = excluded.reset_at",
        now + windowMs,
      );
    } else {
      this.state.storage.sql.exec("UPDATE rate_window SET count = count + 1");
    }

    return new Response(null, { status: 204 });
  }
}

async function consumeLimit(namespace, key, limit, windowMs) {
  const id = namespace.idFromName(key);
  const object = namespace.get(id);
  const response = await object.fetch("https://limits.internal/check", {
    method: "POST",
    headers: { "content-type": "application/json" },
    body: JSON.stringify({ limit, windowMs }),
  });
  return response.status === 429 ? (await response.json()).retryAfter : null;
}

async function sha256(value) {
  const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(value));
  return [...new Uint8Array(digest)].map(byte => byte.toString(16).padStart(2, "0")).join("");
}

function rateLimited(seconds) {
  const retryAfter = Math.max(1, Math.ceil(Number(seconds) || 60));
  return new Response(null, { status: 429, headers: { "Retry-After": String(retryAfter) } });
}
