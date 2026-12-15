Use your signed-in TrackNet browser session to test requests here. Changes affect live data.
Scalar obtains the CSRF header automatically on this origin.

### API keys for integrations

Ask a system administrator to issue a key under Users → API keys. Select **TrackNetApiKey** in Scalar and paste the secret as issued. Send it over HTTPS in the `X-API-Key` header. No cookie, Bearer prefix or CSRF token is needed for key authentication.

```bash
curl -H "X-API-Key: $TRACKNET_API_KEY" "$TRACKNET_URL/api/auth/me"
```

Keys have independent permissions and explicit vehicle group visibility. Reports view allows listing and downloading your jobs, edit allows generation and cancellation, and delete allows removal. Geozone reports and trip summaries require geozone view. Module state reports require both GPS module and geozone view. Keys cannot create vehicles or vehicle groups, remove GPS history or open live diagnostics. Read-only keys allow GET only. User administration, key management, live module diagnostics and session actions require a browser session. An invalid key returns 401 even if a session cookie is present. Insufficient access returns 403. To rotate a key, issue and test its replacement before revoking the old one.

### Signing in from an HTTP client with cookies

1. Enable a cookie jar and call GET /api/auth/csrf. Keep all cookies, including tracknet-antiforgery.
2. POST /api/auth/login with a JSON object containing username and password.
   Copy the XSRF-TOKEN cookie value into the X-XSRF-TOKEN request header.
3. Keep the HttpOnly session cookie. Call GET /api/auth/csrf again for the signed-in identity.
4. Check GET /api/auth/me for your rights. Include the new token header on every POST, PUT and DELETE.
   Sessions expire after eight hours or earlier on revocation. On 401 sign in again.

Use HTTPS in production. POST and PUT bodies are limited to 1,000,000 bytes.
Versions are opaque. On a conflict read the latest record and review changes before retrying.
