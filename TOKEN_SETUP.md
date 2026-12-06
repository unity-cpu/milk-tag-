# Short-lived session tokens

## Flow

1. Client calls **`POST /api/auth`** with header `x-key: <static VERCEL_CLIENT_KEY>` (only place the static key is accepted for privileged work).
2. On success the server returns:
   ```json
   {
     "ok": true,
     "expectedVersion": "live1184",
     "token": "<payload>.<hmac>",
     "expiresAt": 1730003600,
     "config": { "ok": true, "version": "...", ... }
   }
   ```
3. Client stores `token` and applies `config`.
4. Later calls send the token instead of the static key:
   - Header: `Authorization: Bearer <token>`
   - or: `x-token: <token>`

| Route | Auth |
|-------|------|
| `POST /api/auth` | static `x-key` only |
| `GET  /api/config` | token **or** static key (bootstrap fallback) |
| `POST /api/log` | **token required** |
| `POST /api/staff-session` | **token required** |

## Env vars

| Name | Required | Notes |
|------|----------|--------|
| `VERCEL_CLIENT_KEY` | yes | static bootstrap key (still in APK, only for `/api/auth`) |
| `TOKEN_SECRET` | recommended | HMAC secret for tokens. If unset, falls back to `VERCEL_CLIENT_KEY` |
| `TOKEN_TTL_SECONDS` | optional | default `3600` (1 hour) |

Generate a strong secret:
```bash
openssl rand -hex 32
```

## Client changes (Unity)

After a successful Handshake response:

```csharp
// parse token + expiresAt + config from auth JSON
_sessionToken = resp.token;
_sessionTokenExp = resp.expiresAt;
ApplyConfig(resp.config); // same fields as FetchConfig
```

On later requests:

```csharp
req.SetRequestHeader("Authorization", "Bearer " + _sessionToken);
// do NOT send x-key on log / staff-session
```

If token is missing/expired, re-run Handshake before logging.

## Deploy

Copy into the repo:

```
lib/token.ts
api/auth.ts          (replace)
api/config.ts        (replace)
api/log.ts           (replace)
api/staff-session.ts (replace)
```

Redeploy on Vercel. Set `TOKEN_SECRET` and optionally `TOKEN_TTL_SECONDS`.
