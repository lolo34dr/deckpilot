const MAX_BODY_BYTES = 64 * 1024;
const MAX_SCREENSHOT_BYTES = 512 * 1024;
const MAX_SCREENSHOT_REQUEST_BYTES = 768 * 1024;
const MAX_DIAGNOSTICS_LENGTH = 8000;
const HEALTH_MAX_AGE_MS = 15 * 60_000;
const DISCORD_TIMEOUT_MS = 10_000;
const INSTALLATION_ID_PATTERN =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[1-8][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i;

export default {
  async scheduled(_event, env) {
    const status = await checkDiscord(env.DISCORD_WEBHOOK);
    const response = await healthStore(env).fetch("https://limits.internal/discord-health", {
      method: "PUT",
      body: JSON.stringify({ status, checkedAt: Date.now() }),
    });
    if (!response.ok) throw new Error("Impossible d’enregistrer la vérification Discord.");
    if (status !== "ok") console.error({ event: "discord_health", status });
  },

  async fetch(request, env) {
    const url = new URL(request.url);
    if (url.pathname === "/health" && request.method === "GET") return new Response(null, { status: 204 });
    if (url.pathname === "/health/discord" && request.method === "GET") {
      const response = await healthStore(env).fetch("https://limits.internal/discord-health");
      const check = await response.json();
      const status = !check ? "unchecked" : Date.now() - check.checkedAt > HEALTH_MAX_AGE_MS ? "stale" : check.status;
      return Response.json({ status, checkedAt: check?.checkedAt ?? null }, {
        status: status === "ok" ? 200 : 503,
        headers: { "Cache-Control": "no-store" },
      });
    }
    const withScreenshot = url.pathname === "/feedback/screenshot";
    if (!withScreenshot && url.pathname !== "/feedback") return new Response(null, { status: 404 });
    if (request.method !== "POST") return new Response(null, { status: 405, headers: { Allow: "POST" } });

    const maxBytes = withScreenshot ? MAX_SCREENSHOT_REQUEST_BYTES : MAX_BODY_BYTES;
    if (Number(request.headers.get("content-length") || 0) > maxBytes) {
      return new Response(null, { status: 413 });
    }

    let body;
    try {
      const reader = request.body?.getReader();
      if (!reader) return new Response(null, { status: 400 });

      const decoder = new TextDecoder("utf-8", { fatal: true });
      let text = "";
      let bytesRead = 0;
      try {
        while (true) {
          const { value, done } = await reader.read();
          if (done) break;
          bytesRead += value.byteLength;
          if (bytesRead > maxBytes) {
            await reader.cancel();
            return new Response(null, { status: 413 });
          }
          text += decoder.decode(value, { stream: true });
        }
        body = JSON.parse(text + decoder.decode());
      } finally {
        reader.releaseLock();
      }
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

    let screenshot = null;
    if (withScreenshot) {
      screenshot = decodeScreenshot(body.screenshotJpeg);
      if (!screenshot) return new Response(null, { status: 400 });
    } else if (body.screenshotJpeg != null) {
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
      attachments: [],
    };

    const webhook = new URL(env.DISCORD_WEBHOOK);
    webhook.searchParams.set("wait", "true");
    const discordForm = new FormData();
    if (diagnostics) {
      payload.attachments.push({ id: 0, filename: "deckpilot-diagnostic.txt", description: "Rapport de diagnostic DeckPilot" });
      discordForm.set("files[0]", new Blob([diagnostics], { type: "text/plain;charset=utf-8" }), "deckpilot-diagnostic.txt");
    }
    if (screenshot) {
      const id = payload.attachments.length;
      payload.attachments.push({ id, filename: "deckpilot-capture.jpg", description: "Fenêtre DeckPilot" });
      discordForm.set("files[" + id + "]", new Blob([screenshot], { type: "image/jpeg" }), "deckpilot-capture.jpg");
    }
    discordForm.set("payload_json", JSON.stringify(payload));

    try {
      const response = await fetch(webhook, {
        method: "POST",
        body: discordForm,
        redirect: "manual",
        signal: AbortSignal.timeout(DISCORD_TIMEOUT_MS),
      });
      if (response.ok) {
        await response.body?.cancel();
        return new Response(null, { status: 204 });
      }
      if (response.status === 429) {
        let delay = Number(response.headers.get("retry-after")) || 60;
        try {
          const result = await response.json();
          if (Number.isFinite(result.retry_after)) delay = Math.ceil(result.retry_after);
        } catch { }
        console.warn({ event: "discord_delivery", outcome: "rate_limited", status: response.status });
        return rateLimited(delay);
      }

      await response.body?.cancel();
      console.error({ event: "discord_delivery", outcome: "rejected", status: response.status });
      return new Response(null, { status: 502 });
    } catch (error) {
      console.error({ event: "discord_delivery", outcome: "unreachable", name: error?.name ?? "Error" });
      return new Response(null, { status: 502 });
    }
  },
};

function healthStore(env) {
  return env.FEEDBACK_LIMITS.get(env.FEEDBACK_LIMITS.idFromName("discord-health"));
}

async function checkDiscord(setting) {
  let webhook;
  try {
    webhook = new URL(setting);
  } catch {
    return "misconfigured";
  }

  if (webhook.origin !== "https://discord.com" || webhook.username || webhook.password
    || !/^\/api\/webhooks\/\d+\/[A-Za-z0-9_-]+$/.test(webhook.pathname)) return "misconfigured";

  // Reading the webhook confirms it exists without creating a Discord message.
  webhook.search = "";
  webhook.hash = "";
  try {
    const response = await fetch(webhook, { redirect: "manual", signal: AbortSignal.timeout(DISCORD_TIMEOUT_MS) });
    await response.body?.cancel();
    if (response.ok) return "ok";
    if ([401, 403, 404].includes(response.status)) return "webhook_unavailable";
    if (response.status === 429) return "rate_limited";
    return "discord_unavailable";
  } catch {
    return "discord_unreachable";
  }
}

function decodeScreenshot(value) {
  if (typeof value !== "string" || value.length > Math.ceil(MAX_SCREENSHOT_BYTES / 3) * 4) return null;
  try {
    const data = atob(value);
    if (data.length < 5 || data.length > MAX_SCREENSHOT_BYTES
      || !data.startsWith("\xff\xd8\xff") || !data.endsWith("\xff\xd9")) return null;
    return Uint8Array.from(data, char => char.charCodeAt(0));
  } catch {
    return null;
  }
}

export class FeedbackRateLimiter {
  constructor(state) {
    this.state = state;
    this.state.storage.sql.exec(
      "CREATE TABLE IF NOT EXISTS rate_window (id INTEGER PRIMARY KEY CHECK(id = 1), count INTEGER NOT NULL, reset_at INTEGER NOT NULL)",
    );
  }

  async fetch(request) {
    if (new URL(request.url).pathname === "/discord-health") {
      if (request.method === "GET") {
        return Response.json(await this.state.storage.get("lastCheck") ?? null);
      }
      if (request.method === "PUT") {
        await this.state.storage.put("lastCheck", await request.json());
        return new Response(null, { status: 204 });
      }
    }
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
