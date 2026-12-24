# Acolher · Booking API

> A Portuguese version of this project is available at
> [github.com/anagreghi/clinica-api](https://github.com/anagreghi/clinica-api).

REST API built with **ASP.NET Core (.NET 10)** that handles session bookings for Acolher, a **fictional**
psychology clinic based in Brazil. It is the English version of the API behind the
[Acolher · Psychology Clinic](https://github.com/anagreghi/clinica-psicologia) Blazor website.

Interactive documentation (OpenAPI + Scalar) at `/docs`.

> **Live demo:** interactive docs at https://acolher-api-en.onrender.com/docs (free plan: the first request may take about a minute while the service wakes up).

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
The restriction is enforced by the API, not by the UI: another professional's session returns 404. Routes:

| Method | Route | What it does |
| --- | --- | --- |
| `POST` | `/api/dashboard/login` | Exchanges username (`admin` or the professional's id) and password for an 8-hour token |
| `GET` | `/api/dashboard/appointments?from=&to=&professionalId=` | Sessions in the period, with the patient's details |
| `POST` | `/api/dashboard/appointments/{protocol}/cancel` | Cancels on behalf of the clinic, with no minimum notice |
| `GET` | `/api/dashboard/time-off` | Periods without appointments, from today onwards |
| `POST` | `/api/dashboard/time-off` | Blocks dates (whole day or a time range) |
| `DELETE` | `/api/dashboard/time-off/{id}` | Removes the time off and reopens the slots |

Blocked slots disappear from availability and can't be booked. Sessions already booked in the period are not
cancelled: the response says how many there are, so the staff can decide what to do.

The admin password comes from `Dashboard:Password` and each professional's from `Dashboard:Passwords:{id}`
(on Render, `Dashboard__Password` and `Dashboard__Passwords__marina`, `__rafael`, `__beatriz`). Users without a
configured password can't sign in. For local development: `dotnet user-secrets` or the `Dashboard__Password`
environment variable.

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
  adding up every address. Networks the user already signed in from are not blocked, so nobody can lock the staff out.
  The counters live in memory and reset when the service restarts.
- **CORS** restricted to the website and an injected `TimeProvider` (the tests control the clock)

## Tests

70 tests with xUnit: unit tests for the rules and **integration tests** with `WebApplicationFactory`, which run
the API in memory with an isolated SQLite database and a fixed clock (`FakeTimeProvider`).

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
pick the repository and confirm. The `render.yaml` already allows `https://anagreghi.github.io` to call the API
(CORS).

> On the free plan the service "sleeps" after a while without traffic: the first request takes about a minute,
> and the disk is not persistent (bookings reset when the service restarts), which is fine for a demo.

GitHub Actions (`.github/workflows/ci.yml`) runs the tests and builds the Docker image on every push.
