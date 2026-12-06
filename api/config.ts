import { timingSafeEqual } from "crypto";
import config from "../config.json";

function keyOk(req): boolean {
  const expected = process.env.VERCEL_CLIENT_KEY || "";
  const got = String(req.headers["x-key"] || "");
  if (!expected || !got) return false;
  const a = Buffer.from(expected);
  const b = Buffer.from(got);
  return a.length === b.length && timingSafeEqual(a, b);
}

export default function handler(req, res) {
  if (req.method !== "GET") return res.status(405).json({ ok: false, reason: "method" });
  if (!keyOk(req)) return res.status(401).json({ ok: false, reason: "unauthorized" });

  res.setHeader("Cache-Control", "no-store");
  return res.status(200).json({ ok: true, ...config });
}
