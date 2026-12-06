import { timingSafeEqual } from "crypto";

function keyOk(req): boolean {
  const expected = process.env.VERCEL_CLIENT_KEY || "";
  const got = String(req.headers["x-key"] || "");
  // fail closed: an unset env var must NOT match a missing header
  if (!expected || !got) return false;
  const a = Buffer.from(expected);
  const b = Buffer.from(got);
  return a.length === b.length && timingSafeEqual(a, b);
}

function fmt(total: number): string {
  total = Math.max(0, total | 0);
  const h = Math.floor(total / 3600);
  const m = Math.floor((total % 3600) / 60);
  const s = total % 60;
  if (h > 0) return `${h}h ${m}m ${s}s`;
  if (m > 0) return `${m}m ${s}s`;
  return `${s}s`;
}

export default async function handler(req, res) {
  if (req.method !== "POST") return res.status(405).json({ ok: false, reason: "method" });

  if (!keyOk(req)) return res.status(401).json({ ok: false, reason: "unauthorized" });

  const hook = process.env.STAFF_WEBHOOK_URL || process.env.WEBHOOK_STAFF || "";
  if (!hook) return res.status(500).json({ ok: false, reason: "webhook not configured" });

  const b = typeof req.body === "string" ? JSON.parse(req.body || "{}") : req.body || {};
  const name = String(b.name || "Unknown").slice(0, 64);
  const id = String(b.id || "").slice(0, 32);
  const start = Number(b.start) || 0;
  const end = Number(b.end) || 0;
  if (!id || end <= start) return res.status(400).json({ ok: false, reason: "bad body" });

  const content =
    "**Staff Member has left the game**\n" +
    `Name: ${name}\n` +
    `Player ID: ${id}\n` +
    `Time Played: ${fmt(end - start)}`;

  try {
    const r = await fetch(hook, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        username: "Staff Tracker",
        content,
        allowed_mentions: { parse: [] },
      }),
    });

    if (!r.ok) return res.status(502).json({ ok: false, reason: "discord " + r.status });
    return res.status(200).json({ ok: true });
  } catch (e) {
    return res.status(502).json({ ok: false, reason: "discord fetch failed" });
  }
}
