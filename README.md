# SIM swap fraud check

A bank sign-in that refuses to log a customer in when their phone's SIM changed in the
last 24 hours, asked through the [CAMARA SIM Swap API](https://github.com/camaraproject/SimSwap).

SIM swap fraud works like this: someone talks a mobile operator into moving the victim's
number to a new SIM, then receives their one-time codes. A bank that asks the operator
"did this number change SIM recently?" before trusting the phone can stop it.

This repository is the whole loop, built the way a production system would be: an
operator side that publishes SIM changes to Kafka, a CAMARA-conformant API built from
those events, and a bank that checks it at sign-in and signs people out when a SIM moves.

[![CI](https://github.com/SuperMo0/sim-swap-fraud-check/actions/workflows/ci.yml/badge.svg)](https://github.com/SuperMo0/sim-swap-fraud-check/actions/workflows/ci.yml)

## Architecture

```mermaid
flowchart LR
    subgraph operator[Mobile operator]
        sim[Network simulator<br/>+ admin API] -->|one transaction| outbox[(network DB<br/>subscribers + outbox)]
        outbox --> relay[Outbox relay]
        api[simswap-api<br/>CAMARA SIM Swap 2.2.0] --> store[(simswap DB)]
    end
    subgraph bank[Bank]
        fg[fraud-guard<br/>sign-in page + API] --> sessions[(fraudguard DB)]
    end
    relay -->|SimChanged, Protobuf<br/>key = phone number| kafka[[Kafka<br/>sim-changes.v1]]
    kafka --> api
    kafka -->|end sessions,<br/>block sign-in| fg
    fg -->|POST /check, maxAge 24<br/>OAuth 2.0 client credentials| api
    kc[Keycloak] -. tokens .-> fg
```

| Service | What it does |
| --- | --- |
| `sim-events-producer` | The operator's record of which SIM each number is on. Every change writes the subscriber row and an outbox row in one transaction; a relay publishes the outbox to Kafka. Has an admin API (`POST /v1/sim-changes`) and a simulator. |
| `simswap-api` | The CAMARA SIM Swap API (`/check`, `/retrieve-date`), answered from a store it builds by consuming `sim-changes.v1`. |
| `fraud-guard` | The bank. Checks the password, then asks simswap-api about the last 24 hours. Consumes `sim-changes.v1` too, ends every open session of a number whose SIM changes, and refuses new ones for 24 hours. |

What happens at sign-in:

```mermaid
sequenceDiagram
    participant B as Browser
    participant FG as fraud-guard
    participant KC as Keycloak
    participant API as simswap-api
    B->>FG: POST /api/v1/login {phoneNumber, password}
    FG->>FG: verify password (same timing for unknown numbers)
    FG->>KC: client credentials, scope sim-swap:check (cached)
    FG->>API: POST /sim-swap/v2/check {phoneNumber, maxAge: 24}
    alt swapped: false, and no recent swap event
        FG-->>B: 200, session cookie
    else swapped: true, or a recent swap event
        FG-->>B: 403 sim-swap-detected
    else operator can't vouch, or can't be reached
        FG-->>B: 403 or 503: fails closed
    end
```

## Run it

You need Docker. From the repository root:

```bash
docker compose up --build
```

It starts Kafka, Schema Registry, SQL Server, Keycloak, the Aspire dashboard and the three
services. SQL Server takes about half a minute to start and up to 2 GB of memory (leave Docker
about 4 GB for everything), and its image is x64 only: on Apple
silicon Docker Desktop has to emulate it, which Microsoft doesn't support. **Every password
and secret in `docker-compose.yml` and `deploy/` is a local-only throwaway value.**

| URL | What |
| --- | --- |
| http://localhost:5100 | The bank's sign-in page (English and Arabic) |
| http://localhost:5101/openapi/v2.json | simswap-api's OpenAPI document |
| http://localhost:5102/openapi/v1.json | The operator's admin API (OpenAPI document) |
| http://localhost:18888 | Aspire dashboard: traces, metrics and logs of all three services |
| http://localhost:8080 | Keycloak (`admin` / `admin`) |

### Try it

All demo accounts use the password `demo-password`. The simulator gives their numbers
this history:

| Phone number | SIM history | Sign-in |
| --- | --- | --- |
| `+99999990001` | Active for months | Allowed |
| `+99999990002` | SIM swapped 2 hours ago | **Blocked** (403) |
| `+99999990003` | SIM swapped 10 days ago | Allowed |

Then swap a SIM yourself and watch the sign-in, and any open session, end:

```bash
# A token for the operator's staff tool (local-only client secret)
TOKEN=$(curl -s -d grant_type=client_credentials -d client_id=network-console \
  -d client_secret=local-only-network-console-secret -d scope="sim-events:write sim-swap:check" \
  http://localhost:8080/realms/simswap/protocol/openid-connect/token | jq -r .access_token)

# Record a SIM swap for +99999990001
curl -s http://localhost:5102/v1/sim-changes -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' -H "Idempotency-Key: \"$(uuidgen)\"" \
  -d '{"msisdn":"+99999990001","reason":"SIM_SWAP"}'

# Ask the CAMARA API directly
curl -s http://localhost:5101/sim-swap/v2/check -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' -d '{"phoneNumber":"+99999990001","maxAge":24}'
# {"swapped":true}
```

`./scripts/smoke-test.sh` runs these steps against a running stack; CI runs it on every
pull request.

To put it online, see [DEPLOY.md](DEPLOY.md): one small ARM server on AWS (2 GB, paid
from the free plan's credits) or Oracle Cloud (Always Free), with HTTPS on the sign-in page.
Those servers can't run SQL Server, so they run the last version that used Postgres.

## Design decisions

### The API contract

- **CAMARA SIM Swap 2.2.0 (release r4.3), exactly.** `spec/` holds the unmodified
  OpenAPI and Gherkin files. Every CAMARA response in the tests is validated against that
  OpenAPI document, so the API is compared with the spec, not with itself. That includes
  the strictness: undeclared properties are `400 INVALID_ARGUMENT`, `maxAge` above the
  monitored period is `400 OUT_OF_RANGE`, a 2-legged token without `phoneNumber` is
  `422 MISSING_IDENTIFIER`, a 3-legged token with one is `422 UNNECESSARY_IDENTIFIER`.
  Errors use CAMARA's `ErrorInfo` (`status`, `code`, `message`); `x-correlator` is
  validated and echoed.
- **Problem details everywhere else** ([RFC 9457](https://www.rfc-editor.org/rfc/rfc9457)).
  Each `type` links to [docs/problems.md](docs/problems.md). Status codes and methods
  follow [RFC 9110](https://www.rfc-editor.org/rfc/rfc9110): `201` with `Location` for a
  recorded change, `409` for conflicts, `422` for a reused idempotency key.
- **Versioned URLs** (`/sim-swap/v2`, `/v1/sim-changes`, `/api/v1/login`), and OpenAPI
  generated from the code.

### Security

- **OAuth 2.0 client credentials** ([RFC 6749 §4.4](https://www.rfc-editor.org/rfc/rfc6749#section-4.4))
  with JWT bearer tokens ([RFC 6750](https://www.rfc-editor.org/rfc/rfc6750),
  [RFC 7519](https://www.rfc-editor.org/rfc/rfc7519), `typ` `JWT` or `at+jwt` per
  [RFC 9068](https://www.rfc-editor.org/rfc/rfc9068)). The APIs check issuer, audience,
  lifetime and CAMARA scopes (`sim-swap:check`, `sim-swap:retrieve-date`, `sim-swap`).
  fraud-guard gets and caches its token with Duende.AccessTokenManagement.
- **Fail closed.** If the operator says the number is unknown, can't serve it, times out,
  or the circuit breaker is open, nobody signs in. A fraud check that fails open is a
  fraud check an attacker only has to break.
- **Sessions live on the server.** The cookie (`__Host-` prefix, `HttpOnly`, `Secure`,
  `SameSite=Strict`, per [RFC 6265bis](https://datatracker.ietf.org/doc/draft-ietf-httpbis-rfc6265bis/))
  names a session row that is checked on every request, so a SIM change or a sign-out ends
  it at once, everywhere.
- **Two sources for a SIM swap.** simswap-api and fraud-guard hear of a swap through separate
  Kafka consumers, so simswap-api can be behind and still answer "not swapped". fraud-guard
  keeps the latest swap it heard of on the account, and checks that under a lock in the transaction
  that stores the session: a sign-in either sees the swap or has its session ended by it.
- **No account enumeration.** A wrong number and a wrong password get the same `401`,
  in the same time (an unknown number is checked against a dummy hash), and the operator
  is only asked after the password is right.
- **Rate limits.** `429` ([RFC 6585](https://www.rfc-editor.org/rfc/rfc6585)) with
  `Retry-After`; simswap-api adds `RateLimit-Policy` and `RateLimit` from the IETF
  [RateLimit header fields draft](https://datatracker.ietf.org/doc/draft-ietf-httpapi-ratelimit-headers/),
  per client id. The sign-in page has a strict Content-Security-Policy; CORS is closed
  unless origins are configured.
- **No personal data in logs.** Phone numbers are logged only as `+999******01`, through
  Microsoft.Extensions.Compliance redaction, and never put in exception messages, metric
  tags or span attributes.
- **No secrets in the repo**, and only fake numbers: `+999…` (country code 999 is
  unassigned in [E.164](https://www.itu.int/rec/T-REC-E.164)) and ICCIDs starting
  `89999` with a valid Luhn check digit ([E.118](https://www.itu.int/rec/T-REC-E.118)).

### Events and Kafka

- **Transactional outbox.** A SIM change and its event are written in one database
  transaction, so the event can't be lost or sent for a change that rolled back. One relay
  publishes at a time (a SQL Server application lock), in order, with backoff while Kafka is
  down. A row that can never be serialized is parked, not retried forever.
- **Idempotent producer** (`enable.idempotence`, `acks=all`), and **records keyed by
  phone number**, so all changes of one number stay in order on one partition.
- **Protobuf with Schema Registry**, subject compatibility `BACKWARD`, so a new event
  version can't break the consumers that are already running.
- **Idempotent consumers.** Each consumer records the event id in the same transaction as
  its effect, so redelivery is harmless. Offsets are committed only after that. A message
  that can never succeed goes straight to a dead-letter topic
  (`<topic>.<group>.dlt`, with the error in headers); anything else is retried with
  exponential backoff and jitter, then dead-lettered.
- **SQL Server set up for this.** Text is compared by code point (`Latin1_General_100_BIN2`),
  because the default collation would treat the idempotency keys `abc` and `ABC` as one.
  Read committed snapshot isolation is on, so readers don't wait for writers. The first
  migration of each service sets both.
- **Older events don't overwrite newer ones**: the store keeps the latest change by
  occurrence time, whatever order events arrive in.

**Why two pieces are hand-written.** No maintained .NET library stores an idempotent
response in the *same transaction* as the business write: IdempotentAPI keeps responses
in a cache. So `Idempotency-Key`
([IETF draft](https://datatracker.ietf.org/doc/draft-ietf-httpapi-idempotency-key-header/),
keys as [RFC 9651](https://www.rfc-editor.org/rfc/rfc9651) strings) is about a hundred
lines on EF Core and SQL Server: a retried request gets the stored response with
`Idempotent-Replayed: true`, a reused key with another body gets `422`, a key still in
flight gets `409`. And the outbox libraries (CAP, MassTransit, Wolverine) wrap messages in
their own envelopes instead of Confluent's Schema Registry serializers, which the
consumers rely on. Everything else is a well-known library.

### Running it like production

- **OpenTelemetry** traces, metrics and logs over OTLP. W3C
  [Trace Context](https://www.w3.org/TR/trace-context/) is stored with each outbox row and
  sent in Kafka headers, so a consumer's work continues the trace of the request that made
  the change.
- **Health checks**: `/health/live` (the process) and `/health/ready` (SQL Server, Kafka).
- **Resilience** with Microsoft.Extensions.Http.Resilience (Polly): total timeout,
  retry with exponential backoff and jitter, circuit breaker, per-attempt timeout.
- **Graceful shutdown** (30 s to finish in-flight work), configuration from environment
  variables, JSON logs, and chiseled, non-root container images that build for x64 or arm64.

## Develop

```bash
dotnet build                          # .NET 11; warnings are errors
dotnet test                           # needs Docker: real SQL Server, Kafka and Schema Registry
dotnet format --verify-no-changes
```

Tests run at the seams: HTTP through `WebApplicationFactory`, event handlers through the
real host, all on real SQL Server and Kafka in Testcontainers. fraud-guard's tests fake the
operator over real HTTP, and every answer the fake gives for a status the spec declares
is validated against the spec. `tests/EndToEnd.Tests` runs the producer and simswap-api
together: a change made through the admin API must reach the CAMARA answer through the
outbox and Kafka, a poison message must land on the dead-letter topic, and the consumer's
span must continue the relay's trace.

CI runs lint, build and test with coverage, CodeQL, the three container images and the
Compose smoke test. Work goes issue → branch → pull request; see [AGENTS.md](AGENTS.md)
for the conventions, which coding agents also follow.

## License

[Apache-2.0](LICENSE). The files in `spec/` are from the CAMARA project, also Apache-2.0.
