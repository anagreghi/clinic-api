# Acolher · Booking API

> A Portuguese version of this project is available at
> [github.com/greghiapm/clinica-api](https://github.com/greghiapm/clinica-api).

REST API built with **ASP.NET Core (.NET 10)** that handles session bookings for Acolher, a **fictional**
psychology clinic based in Brazil. It is the English version of the API behind the
[Acolher · Psychology Clinic](https://github.com/greghiapm/clinica-psicologia) Blazor website.

Interactive documentation (OpenAPI + Scalar) at `/docs`.

> **Live demo:** interactive docs at https://acolher-api-en-7ucm.onrender.com/docs (free plan: the first request may take about a minute while the service wakes up).

Because the clinic is in Brazil, a few things are intentionally Brazilian: prices are in **BRL**, times are in
the `America/Sao_Paulo` time zone, phone numbers use the Brazilian format with area code, professional license
numbers are Brazilian (`CRP`), the calendar follows **Brazilian national holidays**, and bookings require
consent under the **LGPD** (Brazil's data protection law).

## Endpoints

| Method | Route | What it does |
|---|---|---|
| GET | `/api/services` | Services offered (duration, price, whether online sessions are allowed) |
| GET | `/api/professionals` | Team, the services each professional offers and their working hours |
| GET | `/api/availability?serviceId=&professionalId=&date=` | Free time slots |
| POST | `/api/appointments` | Books a session and returns a protocol and an access code |
| GET | `/api/appointments/{protocol}` | Looks up an appointment (`X-Access-Code` header) |
| POST | `/api/appointments/{protocol}/cancel` | Cancels an appointment (`X-Access-Code` header) |
| GET | `/health` | Health check (includes the database) |

Ready-to-run examples in [`ClinicApi.http`](ClinicApi.http).

## Staff dashboard

Each professional sees and cancels **only their own sessions**; the admin sees all of them.
The restriction is enforced by the API on every request and in every query, not by the UI: another professional's
session or time off returns 404, as if it didn't exist. Routes (all under `/api/dashboard`):

| Method | Route | What it does |
| --- | --- | --- |
| `POST` | `/login` | Username (`admin` or the professional's id) and password → session token |
| `POST` | `/passkeys/login/options` · `/passkeys/login` | Sign in with a passkey, without typing the username |
| `POST` | `/reauthenticate` | Confirms the identity with the password, without a new session |
| `POST` | `/passkeys/reauthenticate/options` · `/passkeys/reauthenticate` | Confirms the identity with a passkey |
| `POST` | `/logout` | Ends this session |
| `POST` | `/logout-all` | Ends every session of the user, on every device **R** |
| `GET` | `/passkeys` | The user's own passkeys |
| `POST` | `/passkeys/options` · `/passkeys` | Registers a new passkey **R** |
| `DELETE` | `/passkeys/{id}` | Removes one of the user's own passkeys **R** |
| `GET` | `/appointments?from=&to=&professionalId=` | Sessions in the period, with the patient's details |
| `POST` | `/appointments/{protocol}/cancel` | Cancels on behalf of the clinic, with no minimum notice **R** |
| `GET` | `/time-off` | Periods without appointments, from today onwards |
| `POST` | `/time-off` | Blocks dates (whole day or a time range) |
| `DELETE` | `/time-off/{id}` | Removes the time off and reopens the slots **R** |
| `GET` | `/security-events?limit=` | Latest security events and whether the hash chain is intact (admin only) |

**R** needs a **recent authentication**: signing in or confirming the identity in the last 10 minutes. Otherwise the
API answers `401` with a Problem Details whose `type` and `code` are `reauthentication_required`; the website then
asks for the password or passkey and repeats the action.

Blocked slots disappear from availability and can't be booked. Sessions already booked in the period are not
cancelled: the response says how many there are, so the staff can decide what to do.

The admin password comes from `Dashboard:Password` and each professional's from `Dashboard:Passwords:{id}`
(on Render, `Dashboard__Password` and `Dashboard__Passwords__marina`, `__rafael`, `__beatriz`). Users without a
valid password can't sign in, not even with a passkey. For local development: `dotnet user-secrets` or the
`Dashboard__Password` environment variable (15 characters or more).

## Email notifications

When a session is booked, the professional gets an email with the service, date, mode and protocol.
The patient's details are **not** included in the email: they stay in the dashboard, which requires a password.
Sending runs in the background through [Brevo](https://www.brevo.com)'s HTTP API, and a failure there never
affects the booking.

| Variable | Value |
| --- | --- |
| `Notifications__ApiKey` | Brevo API key |
| `Notifications__Sender` | Sender address verified in Brevo |
| `Notifications__DefaultEmail` | Receives the notices for professionals without their own email |
| `Notifications__Emails__marina` (`rafael`, `beatriz`) | Optional: each professional's email |
| `Notifications__DashboardUrl` | Optional: link to the staff dashboard, included in the email |

Without an API key or sender, notifications are turned off.

## Business rules

- Slots are generated from each professional's **working hours**, the service **duration** and a mandatory
  **buffer** between sessions
- A long session blocks every slot that overlaps it (including the buffer)
- Fixed and movable **Brazilian national holidays** (Carnival, Good Friday and Corpus Christi, computed from Easter)
- 12 h minimum notice, schedule open 21 days ahead and cancellation up to 24 h before the session
  (configurable in `appsettings.json`, validated at startup)
- Up to 5 sessions booked per visitor every 24 h (`Scheduling:BookingsPerDay`)
- In-person-only services reject the online mode
- All times are in the clinic's time zone (`America/Sao_Paulo`), not the server's

## Technical decisions

- **Minimal APIs** with `TypedResults`, so the OpenAPI document is generated from the return types themselves
- **EF Core + SQLite** with migrations and seed data (`HasData`)
- **No double booking**: the availability check and the insert go through a lock, and a **filtered unique index**
  (`ProfessionalId + Start` where `Status = 'Confirmed'`) stops anything that slips through. A test fires
  5 simultaneous bookings for the same slot and checks that only one wins.
- **Access code** instead of a login: generated with `RandomNumberGenerator`, stored only as a **SHA-256 hash**
  and compared in constant time. An unknown protocol and a wrong code get the same response (404), so the API
  doesn't reveal which protocols exist.
- Errors follow **Problem Details (RFC 9457)**: 400 with per-field errors, 404, 409 (slot taken),
  422 (cancellation past the deadline)
- **Usage limits**: new bookings per minute and per day for each visitor, and wrong dashboard passwords per username,
  adding up every address (see [Security](#security)). A visitor is one IPv4 address or one IPv6 `/64` network.
  The counters live in memory and reset when the service restarts.
- **CORS** restricted to the website and an injected `TimeProvider` (the tests control the clock)
- Staff sign-in with **passkeys** (WebAuthn/FIDO2) and passwords, short in-memory sessions and an append-only,
  hash-chained security log: see [Security](#security)

## Tests

145 tests with xUnit: unit tests for the rules and **integration tests** with `WebApplicationFactory`, which run
the API in memory with an isolated SQLite database and a fixed clock (`FakeTimeProvider`). The passkey tests use a
software authenticator written for them (a P-256 key generated per test, `authenticatorData`, `clientDataJSON` and a
`none` attestation built by hand), and the breached-password check is replaced by a stub: the tests never go out to
the internet. Every password in the tests is generated at random when they run.

```bash
dotnet test
```

## Running locally

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet run --project src/ClinicApi      # http://localhost:5190/docs
```

The `clinic.db` database is created and migrated on startup.

## Free deployment (Render)

The repository includes a `Dockerfile` and a `render.yaml`. On [Render](https://render.com): **New → Blueprint**,
pick the repository and confirm. The `render.yaml` already allows `https://greghiapm.github.io` to call the API
(CORS).

> On the free plan the service "sleeps" after a while without traffic: the first request takes about a minute,
> and the disk is not persistent (bookings reset when the service restarts), which is fine for a demo.
> **The same goes for passkeys**: after a restart they have to be registered again. The password still works for
> that: sign in with it and add the passkey again under "Passkeys". Sessions and the security log start over too.

GitHub Actions runs on every push: tests, the vulnerable-package check, gitleaks and the Docker image with its SBOM
(`.github/workflows/ci.yml`), and CodeQL (`.github/workflows/codeql.yml`). See [Security](#security).

## Security

Item by item, how the API follows the security standard used across these projects (based on OWASP Top 10:2025,
OWASP ASVS 5.0 level 2, NIST SP 800-63B-4 and the LGPD), and what applies only to the demo.

1. **Sign-in.** Passkeys (WebAuthn/FIDO2, `Fido2` 4.3.3) are the main way in: discoverable credentials (no username
   to type), **user verification required** (biometrics, PIN or device password), `none` attestation, a server-side
   challenge that lasts 5 minutes, works once and only for its purpose (sign-in, reauthentication or registration).
   The origin and the RP ID are checked by the library; a phishing page on another domain gets nothing.
   Passwords remain as the alternative: **15 to 128 characters**, no composition rules and no forced periodic change.
   On startup every configured password is checked against **Have I Been Pwned** with the k-anonymity range API
   (only the first 5 hex characters of the SHA-1 leave the server, with `Add-Padding`, 3-second timeout): a breached
   password, or one outside 15–128 characters, leaves its account disabled, with a warning in the log (never the
   password). If the service is down, the check fails open with a warning. No SMS anywhere.
   **10 wrong passwords in 15 minutes**, adding up every address they come from, pause password sign-in for that
   username for 15 minutes (`429`), from any network, with exactly the same answers for usernames that don't exist;
   passkeys keep working. Each attempt is counted before the password is checked, so simultaneous attempts can't get
   past the limit. The per-IP limit (5 per minute) stays.
2. **Least privilege.** Every dashboard route is denied without a valid session, checked on every request. The
   professional's id comes from the session, never from the request, and is part of each query (appointments,
   time off, passkeys): another person's record returns 404. The security log is admin-only.
3. **Sessions.** An opaque **256-bit** token (`RandomNumberGenerator`), stored on the server only as its
   **SHA-256**, in memory, with user, created, last used and authenticated times and the method (password or
   passkey). It ends after **15 minutes without use** or **12 hours** after sign-in. Real logout (`/logout`) and
   "sign out of all devices" (`/logout-all`). **Recent authentication** (10 minutes) for: cancelling a session,
   removing time off, registering or removing a passkey and signing out everywhere. The website is on another domain,
   so there are no cookies: the token is sent as `Authorization: Bearer` and the website keeps it **in memory only**.
4. **Transport and secrets.** HTTPS is handled by Render; the API sends **HSTS** (1 year) on every response.
   Passwords and keys only come from environment variables (Render → Environment), never from the repository.
5. **Security log.** Append-only table chained by hash: `hash = SHA-256(previous hash + canonical content)`, with
   SQLite triggers that reject `UPDATE` and `DELETE`. Events: sign-in succeeded/failed, lockout, logout, logout
   everywhere, reauthentication, passkey registered/removed/used/rejected, session cancelled by the clinic, time off
   created/removed. No passwords, tokens or patient names, phone numbers or emails (the protocol identifies a session);
   the username typed for an account that doesn't exist is not logged either. The chain is verified on startup (error
   in the log if broken) and by `GET /api/dashboard/security-events` (admin only).
6. **Code and dependencies.** Exact package versions; base images pinned by digest; GitHub Actions pinned by commit.
   CI runs the tests, fails on **any** package with a known vulnerability (`dotnet list package --vulnerable
   --include-transitive`), runs **CodeQL** (`security-extended`), **gitleaks** over the whole history, and produces
   a **CycloneDX SBOM** of the image as an artifact. **Dependabot** watches NuGet, GitHub Actions and Docker.
   EF Core queries are parameterised.
7. **Configuration.** `Content-Security-Policy: default-src 'none'; frame-ancestors 'none'` on the API;
   `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, `X-Frame-Options: DENY`, a closed
   `Permissions-Policy` and `Cross-Origin-Opener-Policy: same-origin` everywhere; `Cache-Control: no-store` on the
   dashboard. The `/docs` page (Scalar) gets its own CSP: scripts only from this server plus the page's one inline
   script, allowed by the SHA-256 hash of the HTML actually served; Scalar injects styles at runtime, so styles (only)
   allow `'unsafe-inline'` there. CORS only for the configured origins, without credentials. Errors are Problem
   Details without internal details. Rate limits on bookings (per minute and per day), logins and passkey requests,
   per visitor (an IPv4 address or an IPv6 `/64`; a `Proxy__IpHeader` value that isn't an IP address is ignored).
   Responses with patient data or access codes are sent with `Cache-Control: no-store`.
8. **Backups.** None in the demo (see Limits). In production: daily encrypted backups of the database, restore tested,
   kept for a fixed period.
9. **LGPD.** The booking asks for consent; only what the booking needs is stored; the email to the professional has
   no patient details; the security log has no patient data. In production the clinic would also need a retention
   policy, a way for patients to ask for their data to be deleted and a data processing agreement with the hosting.

### Environment variables

Set in **Render → Environment** for `acolher-api-en` (values are never in the repository):

| Variable | What it is |
| --- | --- |
| `Dashboard__Password` | Admin password, 15 to 128 characters |
| `Dashboard__Passwords__marina` (`__rafael`, `__beatriz`) | Each professional's password, 15 to 128 characters |
| `Passkeys__RpId` | The website's domain (`render.yaml`: `greghiapm.github.io`); empty turns passkeys off (routes answer 503) |
| `Passkeys__Origins__0` | The website's origin (`render.yaml`: `https://greghiapm.github.io`) |
| `Passkeys__RpName` | Name shown by the browser when creating a passkey (optional) |
| `Dashboard__LoginsPerMinute` | Optional: password attempts per IP per minute (default 5) |
| `Dashboard__PasskeyRequestsPerMinute` | Optional: passkey requests per IP per minute (default 20) |

The `Passkeys__*` values are already in `render.yaml`; Render asks for the passwords when the service is created.

### Limits

- **Ephemeral storage on the free plan:** SQLite lives on the container's disk, so bookings, passkeys and the
  security log are lost when the service restarts or sleeps. The hash chain proves the log wasn't edited, but not
  that the whole file wasn't replaced: in production the log would also be shipped to separate, write-once storage.
- **Sessions, lockouts and passkey challenges are in memory:** a restart signs everybody out and clears the
  counters, and they don't work across several instances (a shared store such as Redis would be needed).
- **Passwords come from environment variables**, so the API never stores a password hash (no Argon2id needed here);
  it keeps only a SHA-256 digest in memory for a constant-time comparison. Accounts are fixed (admin and the three
  professionals), so there is no password change or reset in the API: the admin replaces the variable.
- **Lockout as denial of service:** anyone can pause password sign-in for a username for 15 minutes; passkeys keep
  working during that time, which is why they are the main way in.
- **RP ID shared with the other sites under `greghiapm.github.io`:** GitHub Pages serves every project of the account
  from the same origin, so the browser may offer passkeys created for another project there; the API only accepts
  its own.
- **No pentest or DAST** was done; the checks are the automated tests, CodeQL, gitleaks and the vulnerable-package
  check.
- **TLS** (certificates, protocol versions, HTTP→HTTPS redirect) is controlled by Render, not by the app.
