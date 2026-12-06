import { createHmac, timingSafeEqual, randomBytes } from "crypto";

/** HMAC session tokens: payload.b64.sig  (no external JWT dep) */

function secret(): string {
  // Prefer dedicated secret; fall back to client key so it works out of the box
  return process.env.TOKEN_SECRET || process.env.VERCEL_CLIENT_KEY || "";
}

export type TokenClaims = {
  sub: string;       // customId or hardwareId
  hwid?: string;
  iat: number;       // unix seconds
  exp: number;
};

export function issueToken(
  sub: string,
  hwid: string,
  ttlSeconds = 3600
): { token: string; expiresAt: number } {
  const sec = secret();
  if (!sec) throw new Error("TOKEN_SECRET / VERCEL_CLIENT_KEY not set");

  const now = Math.floor(Date.now() / 1000);
  const claims: TokenClaims = {
    sub: String(sub || "").slice(0, 120),
    hwid: String(hwid || "").slice(0, 120),
    iat: now,
    exp: now + Math.max(60, ttlSeconds | 0),
  };

  const payload = Buffer.from(JSON.stringify(claims)).toString("base64url");
  const sig = createHmac("sha256", sec).update(payload).digest("base64url");
  return { token: `${payload}.${sig}`, expiresAt: claims.exp };
}

export function verifyToken(token: string): TokenClaims | null {
  const sec = secret();
  if (!sec || !token) return null;

  const parts = String(token).split(".");
  if (parts.length !== 2) return null;
  const [payload, sig] = parts;

  const expected = createHmac("sha256", sec).update(payload).digest("base64url");
  try {
    const a = Buffer.from(sig);
    const b = Buffer.from(expected);
    if (a.length !== b.length || !timingSafeEqual(a, b)) return null;
  } catch {
    return null;
  }

  try {
    const claims = JSON.parse(Buffer.from(payload, "base64url").toString("utf8")) as TokenClaims;
    if (!claims || typeof claims.exp !== "number") return null;
    if (Math.floor(Date.now() / 1000) > claims.exp) return null;
    return claims;
  } catch {
    return null;
  }
}

/** Static client key check (bootstrap / auth only). */
export function clientKeyOk(req: { headers?: Record<string, unknown> }): boolean {
  const expected = process.env.VERCEL_CLIENT_KEY || "";
  const got = String(req.headers?.["x-key"] || "");
  if (!expected || !got) return false;
  const a = Buffer.from(expected);
  const b = Buffer.from(got);
  return a.length === b.length && timingSafeEqual(a, b);
}

/** Accept Bearer token or x-token header. */
export function tokenFromReq(req: { headers?: Record<string, unknown> }): string {
  const h = req.headers || {};
  const auth = String(h["authorization"] || h["Authorization"] || "");
  if (auth.toLowerCase().startsWith("bearer ")) return auth.slice(7).trim();
  return String(h["x-token"] || "").trim();
}

export function requireToken(req: { headers?: Record<string, unknown> }): TokenClaims | null {
  return verifyToken(tokenFromReq(req));
}
