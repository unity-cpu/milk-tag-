import { requireToken, clientKeyOk } from "../lib/token";
import config from "../config.json";

export default function handler(req, res) {
  if (req.method !== "GET") return res.status(405).json({ ok: false, reason: "method" });

  // Prefer session token. Static key still accepted only as a last-resort bootstrap
  // (e.g. editor / first install before auth). Production clients should use the token
  // returned by /api/auth.
  const claims = requireToken(req);
  if (!claims && !clientKeyOk(req)) {
    return res.status(401).json({ ok: false, reason: "unauthorized" });
  }

  res.setHeader("Cache-Control", "no-store");
  return res.status(200).json({ ok: true, ...config });
}
