The reference is public. Scalar sends test requests using **X-API-Key** only. Your TrackNet browser session is never used for testing. Operations marked **Reference only** require the TrackNet web application. Test requests affect live data.

### API keys for integrations

Ask a system administrator to issue a key under Users → API keys. Select **TrackNetApiKey** in Scalar and paste the secret as issued. Send it over HTTPS in the `X-API-Key` header. No cookie, Bearer prefix or CSRF token is needed for key authentication.

```bash
curl -H "X-API-Key: $TRACKNET_API_KEY" "$TRACKNET_URL/api/auth/me"
```

Keys have independent permissions and explicit vehicle group visibility. Reports view allows listing and downloading your jobs, edit allows generation and cancellation, and delete allows removal. Geozone reports and trip summaries require geozone view. Module state reports require both GPS module and geozone view. Keys cannot create vehicles or vehicle groups, remove GPS history or open live diagnostics. Read-only keys allow GET only. User administration, key management, live module diagnostics and session actions require a browser session. An invalid key returns 401 even if a session cookie is present. Insufficient access returns 403. To rotate a key, issue and test its replacement before revoking the old one.

Use HTTPS in production. POST and PUT bodies are limited to 1,000,000 bytes.
Versions are opaque. On a conflict read the latest record and review changes before retrying.
