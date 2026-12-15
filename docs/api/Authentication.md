# Authentication

## GET /api/auth/login

Open the login page

Redirects the browser to /login. API clients should use the POST operation instead.

## POST /api/auth/login

Start a session

First GET /api/auth/csrf. Send username and password as JSON with the token header and cookies. Keep the session cookie and request a fresh CSRF token after signing in.

Example request body

```json
{
  "username": "your-username",
  "password": "<password>"
}
```

## GET /api/auth/me

Get the current user

Returns the signed-in profile, role, group and effective rights. A missing, expired or revoked session returns 401.

## GET /api/auth/csrf

Get a CSRF token

Retain both cookies. Copy the XSRF-TOKEN cookie value into X-XSRF-TOKEN on writes. Repeat after login or any identity change.

## POST /api/auth/logout

End the session

Invalidates the server-side session, clears the cookie and redirects to /login?loggedOut=1.
