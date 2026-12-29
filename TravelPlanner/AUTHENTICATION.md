# Authentication

The API checks email/password through Identity's `SignInManager.CheckPasswordSignInAsync` with lockout enabled (five failed attempts, five minutes). It returns a signed HS256 JWT and a public user profile. Unknown users, bad passwords, locked accounts, and accounts that require two-factor authentication receive the same 401 message. Two-factor login is a separate future feature. New accounts are created with `POST /api/auth/register` (see below), which stores the user in the PostgreSQL `AspNetUsers` table through Identity and emails a 6-digit confirmation code. The user is signed in once they enter the code. Login refuses accounts whose email is not confirmed.

## Configuration and running

The database connection and a cryptographically generated JWT signing key are saved in the API's .NET user secrets on this computer. Never commit those secrets or copy the signing key into the MAUI app. On another development machine configure:

```powershell
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=localhost;Port=5432;Database=travelplanner;Username=postgres;Password=YOUR_PASSWORD" --project TravelPlanner.Api
# Generate a private signing key; this command does not print it.
$key = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(64))
dotnet user-secrets set "Jwt:SigningKey" $key --project TravelPlanner.Api
dotnet run --project TravelPlanner.Api --launch-profile http
```

### Sending confirmation emails with Gmail

1. Turn on 2-Step Verification for the Gmail account (Google Account → Security).
2. Create an app password: Google Account → Security → 2-Step Verification → App passwords. Copy the 16-character password. Your normal Gmail password will not work.
3. From the `TravelPlanner` folder, run the setup helper and paste the app password into its hidden prompt:

```powershell
powershell -File .\tools\Set-GmailEmail.ps1 -SenderAddress "your.address@gmail.com"
```

The helper saves the SMTP host, port, TLS setting, sender address and app password to the API's existing user-secrets store. The password is passed to the secrets tool over standard input and is not printed or included in the shell command history. Existing database and JWT secrets are preserved. Restart the API after saving the settings to activate email delivery.

Port 587 with STARTTLS and the sender name "TravelPlanner" come from `appsettings.json`. Emails are sent from `Email:Smtp:Username` unless `Email:Smtp:FromAddress` is set; Gmail only allows the account's own address or a verified alias. Gmail limits personal accounts to about 500 emails a day.

Without `Email:Smtp:Host`, the API runs in Development without sending email: each email, including its code, is written to the API console as a warning. Outside Development a missing host, username or password stops the API at startup. Deployment supplies them as `Email__Smtp__Host`, `Email__Smtp__Username` and `Email__Smtp__Password`. If sending fails, registration still succeeds and the error is logged; the user can request a new code.

At startup the API logs where codes go ("Confirmation codes are emailed through smtp.gmail.com:587 from …", or a warning that they are printed in the window). Each email that the SMTP server accepts is logged as `Email sent to m***@example.com through smtp.gmail.com:587`. A send that gets no answer within `Email:Smtp:TimeoutSeconds` (default 15, under the app's 20-second request limit) is abandoned instead of hanging, and failures are logged with a plain-language reason: wrong app password, blocked port, or a TLS problem such as antivirus email scanning.

To test the settings without the app, send yourself one email from the `TravelPlanner` folder:

```powershell
dotnet run --project tools/TravelPlanner.EmailSmoke -- you@example.com
```

It prints the settings it found (never the password itself), then `SENT` or `FAILED` with the reason.

`appsettings.json` configures issuer `TravelPlanner.Api`, audience `TravelPlanner.Maui`, access token expiry of 60 minutes (`Jwt:ExpiryMinutes`) and refresh tokens lasting 30 days (`Jwt:RefreshDays`). Startup rejects missing/short signing keys, empty issuer/audience, expiry outside 1–1440 minutes and refresh days outside 1–365. Deployment must supply `ConnectionStrings__DefaultConnection` and `Jwt__SigningKey` through the hosting environment and use HTTPS.

Run the MAUI Windows project from Visual Studio, with the API running. Debug builds use `http://localhost:5082/` (Android emulator: `http://10.0.2.2:5082/`). The HTTP profile supports local development without bypassing certificate checks. Android permits local cleartext traffic only in Debug. Release builds require HTTPS. `TRAVELPLANNER_API_URL` overrides the default address; use the deployed API's HTTPS address for physical devices and deployments.

iOS simulator builds include the Keychain entitlement required by MAUI SecureStorage. Device builds do not include that simulator entitlement. If the app bundle identifier changes, update the simulator Keychain access group to match. Apple targets require a Mac and its platform SDKs to build and verify.

## Endpoints

`POST /api/auth/login`:

```json
{ "email": "existing-user@example.com", "password": "their-password" }
```

Success returns `{ "accessToken": "...", "expiresAtUtc": "...", "user": { "id": "...", "email": "...", "displayName": "..." }, "refreshToken": "...", "refreshExpiresAtUtc": "..." }`. Invalid input is 400, invalid credentials are 401. Login never issues a cookie.

### Staying signed in

The access token lasts an hour. The refresh token (32 random bytes, base64url) keeps the device signed in: `POST /api/auth/refresh` with `{ "refreshToken": "..." }` returns the same body as login with a new access token and a new refresh token. Each refresh token works once and lasts 30 days, so a device stays signed in for as long as it is used at least once a month. The `RefreshTokens` table stores only a SHA-256 hash of each token, with the user, created, expires and revoked times; deleting a user deletes their rows, and a user's rows that ended more than a day ago are deleted when a new token is issued. Refresh refuses (401 `{ "message": "Your session has ended. Please sign in again." }`) unknown, expired, used and signed-out tokens, and accounts that could not sign in with a password now (unconfirmed, locked out, two-factor). Two requests racing with the same token get one new pair and a 401. A used token presented again more than 30 seconds later is treated as stolen: every refresh token of that user is revoked, so all their devices sign in again. `POST /api/auth/logout` with `{ "refreshToken": "..." }` revokes that token and always returns 204. A password reset revokes all of the user's refresh tokens before signing in the device that reset it. Login, confirm-email and reset-password all return a refresh token.

`POST /api/auth/register`:

```json
{ "email": "new-user@example.com", "password": "Str0ng!Password", "displayName": "Optional name" }
```

Success is 201 `{ "email": "..." }` with no token; a 6-digit code is emailed to the user. The email is trimmed and used as both the Identity email and user name; `displayName` is optional (max 100 characters, blank is stored as null). Passwords are hashed by Identity and must be at least 8 characters with an uppercase letter, a lowercase letter, a digit and a symbol. Responses: 400 for an invalid email, a missing/short password or a password that fails the policy (body `{ "message": "..." }` describing the rule for policy failures); 409 `{ "message": "An account with this email already exists." }` when the email is taken, compared case-insensitively. One account per email is guaranteed by PostgreSQL's unique `UserNameIndex`, so simultaneous sign-ups with the same email produce one 201 and 409s for the rest. No schema migration is required: `DisplayName`, `CreatedAtUtc` and `EmailConfirmed` already exist on `AspNetUsers`.

`POST /api/auth/confirm-email` with `{ "email": "...", "code": "123456" }` confirms the address and returns the same body as login, so the user is signed in. Codes come from Identity's email token provider: they are tied to the account and its security stamp, and are valid for roughly 6–9 minutes. Requesting another code within the same 3-minute window returns the same code. A wrong code, an unknown account and an already-confirmed account all return 400 with the same message. Wrong codes count towards Identity lockout: after 5 the account is locked for 5 minutes (429), even for the correct code. That lockout also blocks password login during that time. A malformed code (not exactly 6 digits) is 400.

`POST /api/auth/resend-confirmation` with `{ "email": "..." }` always returns 202 with the same message, and sends a new code only when the account exists and is unconfirmed, so it can't be used to discover registered emails.

Login with the correct password for an unconfirmed account returns 403 `{ "message": "Confirm your email address to sign in. ..." }` and emails a new code. The wrong password still gets the normal 401. Accounts created before email confirmation was added have `EmailConfirmed = false` and confirm the same way on their next login.

Rate limits are per client IP address with a fixed window, configured in `appsettings.json` under `RateLimiting`: `Register` (default 5 requests per 15 minutes) for sign-up, `EmailConfirmation` (default 10 per 15 minutes, shared by confirm and resend), and `PasswordReset` (default 10 per 15 minutes, shared by forgot and reset password). Every request counts, including rejected ones. Requests over a limit get 429 with a `Retry-After` header (seconds) and `{ "message": "Too many attempts. Please wait a few minutes and try again." }`. Login has no IP limit; it keeps its per-account lockout. Startup rejects a limit below 1 or a window outside 1–86400 seconds. If the API is deployed behind a reverse proxy, enable forwarded headers so the limits apply to the real client IP rather than the proxy's.

`POST /api/auth/forgot-password` with `{ "email": "..." }` always returns 202 `{ "message": "If an account uses that email, a reset code is on its way." }` and emails a 6-digit password reset code only when the account exists, so it can't be used to discover registered emails. Reset codes come from the same email token provider as confirmation codes (about 6–9 minutes, `options.Tokens.PasswordResetTokenProvider`) but are a different purpose, so a confirmation code never works as a reset code.

`POST /api/auth/reset-password` with `{ "email": "...", "code": "123456", "newPassword": "..." }` sets the new password and returns the same body as login, so the user is signed in. The code is checked first: a wrong code, an unknown account and a used code all return 400 with the same message, and wrong codes count towards the same lockout as confirmation (5 tries, then 429 for 5 minutes). With a valid code, a new password that fails the policy returns 400 with Identity's message and the code stays usable. A successful reset changes the security stamp, so the code can't be used again, and also confirms the email (the code proved the user can read it). It also ends every refresh token of the user, and invalidates previously issued access tokens on the next API request. The JWT carries a fingerprint of the Identity security stamp. Tokens issued before this change require a fresh sign-in. Both endpoints share the `PasswordReset` rate limit (default 10 requests per 15 minutes per IP).

`GET /api/auth/me` requires `Authorization: Bearer <accessToken>`. It returns only the current user's public profile. Missing, expired, incorrectly signed, incorrectly issued/audienced tokens and tokens belonging to deleted users return 401. Signature algorithm is restricted to HS256; lifetime validation has zero clock skew.

## Account settings

**Settings** (`SettingsPage` + `SettingsViewModel`, route `settings`) opens from the gear beside **Sign out** on
My Trips. Every endpoint needs a signed-in user and only touches that user (`AccountController`, `api/account`):

| Endpoint | What it does |
|---|---|
| `GET /api/account` | `{ email, displayName, preferredCurrency }` |
| `PUT /api/account/profile` | Saves the display name (1–100 characters) and the preferred currency, one of `Currencies.Supported` (USD, EUR, GBP, LBP, AED, SAR, TRY, EGP, JOD, CAD, AUD, CHF, JPY) or null. The currency is only stored on the user (`ApplicationUser.PreferredCurrency`, migration `AddPreferredCurrency`); prices aren't converted yet. |
| `POST /api/account/change-password` | `{ currentPassword, newPassword }`. A wrong current password returns 400 and counts towards the lockout (5 tries, 5 minutes); the failed attempt is saved before any transaction starts, so it can't be rolled back. Then Identity's `ChangePasswordAsync` sets the new password. On success the security stamp changes, every other device is signed out (refresh tokens revoked, old access tokens rejected) and the answer is a new sign-in for this device, which the app saves. |
| `DELETE /api/account` | `{ password }`. Deletes the user; the database cascades to their trips (with plans and generation runs), their own interests, saved places and refresh tokens. Other users' data is untouched. A wrong password returns 400 and counts towards the lockout. |

In the app, the name and currency are saved together with **Save changes** (the My Trips greeting updates at once).
**Change password** checks the length, that the two new passwords match and that the new one differs before calling the
API. **Delete my account** first shows a password box, then a confirmation dialog; after deleting, the app signs out.

## Client behavior

`LoginViewModel`, `MyTripsViewModel`, `SessionService`, and the bearer handler live in Core so they can be tested without starting a MAUI device. The MAUI `SecureTokenStore` wraps `SecureStorage.Default` and handles storage failures. Passwords are never saved. The Login page links to a Register page (`RegisterViewModel`), which checks the email, minimum length and password confirmation locally and shows the server's password-policy message when one is returned. After registering, or when login reports an unconfirmed email, the app opens the Confirm Email page (`ConfirmEmailViewModel`). It accepts the 6-digit code (spaces and dashes are ignored), can request a new code, and confirms through the same `SessionService` flow as login to save the token and open My Trips (see TRIPS_UI.md). "Forgot password?" on the Login page opens the Forgot Password page (`ForgotPasswordViewModel`) with the typed email: step one sends the code, step two takes the code, the new password and its confirmation, with "Send a new code" and "Use another email". A successful reset signs in through `SessionService.ResetPasswordAsync` and opens My Trips. The shared authenticated `HttpClient` adds the current bearer token to API requests and refuses requests to other API origins. It does not follow redirects.

`SecureTokenStore` saves the refresh token next to the access token (as `<unix expiry>:<token>`). At startup the app shows a progress indicator and discards malformed saved tokens. An access token that has expired, or has less than a minute left, is renewed with the refresh token without asking for the password; otherwise it is validated with `/me` before showing Home. Network failure preserves the saved tokens but keeps protected pages closed. While the app is open, `SessionService.GetAccessTokenAsync` renews the access token in its last minute before a request is sent; requests at the same time share one renewal, and a renewal never resets navigation. Offline in that last minute the current token is still used; after it, requests fail as network errors and the next one tries again. A 401 from refresh ends the session and returns to Login. Local expiry is a convenience check; only the API validates token trust. A timer ends the session when the refresh token runs out (or the access token, for a sign-in without one), and the app resume check and 401 handler also end it. Sign-out removes the saved tokens, clears session memory, replaces the root page with Login (removing the authenticated back stack), and then tells the API to revoke the refresh token without waiting for it. When offline, a revocation-only fingerprint is saved in SecureStorage and retried at reconnect, resume, startup or sign-in. Server revocation requires connectivity. Ordinary logout leaves an already-issued access token valid until expiry. A password reset invalidates it immediately.

## Verification

```powershell
dotnet test TravelPlanner.Core.Tests
dotnet test TravelPlanner.Api.Tests
dotnet build TravelPlanner.Maui -f net9.0-windows10.0.19041.0 -p:MauiTargetFrameworks=net9.0-windows10.0.19041.0
```

Integration tests use the development PostgreSQL credentials from user secrets or `TRAVELPLANNER_TEST_DATABASE`, create a uniquely named `travelplanner_auth_tests_<guid>` database, apply the real migrations, seed test-only Identity users, and drop only that isolated test database on completion. They never seed accounts into `travelplanner`. The PostgreSQL role needs permission to create/drop its test database.

Unit tests cover input validation, loading/retry behavior, error states, session restoration, expiry boundaries/timers, token persistence, storage failure, sign-out, bearer headers, rejected tokens, and late responses from previous sessions. Integration tests run the real Identity password checks, JWT middleware, `[Authorize]`, and PostgreSQL schema, including invalid credentials, lockout, invalid configuration, and untrusted tokens.
