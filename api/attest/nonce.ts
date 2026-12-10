import { requireToken, clientKeyOk } from "../../lib/token";
import crypto from "crypto";

export default function handler(req: any, res: any) {
  if (req.method !== "GET") {
    return res.status(405).json({ ok: false, reason: "method" });
  }

  // Prefer session token; static key allowed only as bootstrap (same as /api/config)
  const claims = requireToken(req);
  if (!claims && !clientKeyOk(req)) {
    return res.status(401).json({ ok: false, reason: "unauthorized" });
  }

  const challenge_nonce = crypto.randomBytes(32).toString("hex");

  res.setHeader("Cache-Control", "no-store");
  return res.status(200).json({ challenge_nonce });
}
