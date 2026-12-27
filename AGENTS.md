# Agent guide

A SIM swap fraud check: a bank login that blocks sign-in when the CAMARA SIM Swap
API says the phone's SIM changed in the last 24 hours. Three .NET 11 services and
Kafka. Read `README.md` for the architecture and the reasoning behind each choice.

## Layout

| Path | What it is |
| --- | --- |
| `spec/` | Unmodified CAMARA SimSwap r4.3 (sim-swap 2.2.0) OpenAPI and Gherkin files. The contract. Never edit. |
| `src/SimSwap.Contracts` | Protobuf event schema (`SimChanged`) and topic names. |
| `src/SimSwap.ServiceDefaults` | Logging with phone masking, OpenTelemetry, health checks, Kafka consumer worker with retry and dead-letter topic. |
| `src/SimSwapApi` | The CAMARA API. Answers from a SQL Server store built from consumed events. |
| `src/SimEventsProducer` | Network simulator, transactional outbox, outbox relay, admin API with `Idempotency-Key`. |
| `src/FraudGuard` | Bank login that calls SimSwapApi, and a consumer that revokes sessions and blocks sign-in on a SIM change. |
| `tests/SimSwap.Testing` | Shared fixtures: SQL Server, Kafka and Schema Registry in Testcontainers, test JWTs, CAMARA spec validator. |
| `tests/EndToEnd.Tests` | Producer and SimSwapApi together on real Kafka: outbox to CAMARA answer, redelivery, dead-letter topic, trace across Kafka. |
| `deploy/` | Config for `docker-compose.yml`: Keycloak realm (clients and CAMARA scopes), `https/` for HTTPS on a public server, and `small/` for a 2 GB server. The public servers run the last Postgres commit, not `main` (see `DEPLOY.md`). |
| `scripts/smoke-test.sh` | Checks a running Compose stack end to end; CI runs it. |
| `scripts/limit-memory.sh` | CI helper: caps the Compose containers at a memory limit, to prove the 2 GB setup fits. CI runs the copy in the deployed commit (see `DEPLOY.md`). |

## Commands

```bash
dotnet restore --locked-mode                 # NuGet versions are pinned in packages.lock.json
dotnet build                                 # warnings are errors
dotnet test                                  # needs Docker: integration tests start real containers
dotnet format --verify-no-changes            # what CI's lint job runs
dotnet ef migrations add <Name> -p src/<Service> -s src/<Service> -o Data/Migrations
docker compose up --build                    # the whole system
./scripts/smoke-test.sh                      # against the running stack: demo sign-ins, then a new swap is blocked
```

After changing a package version, run `dotnet restore --force-evaluate` to update the lock files.

## Rules

- **The spec wins.** CAMARA endpoints must match `spec/sim-swap.yaml` exactly: paths,
  status codes, error codes, request strictness (undeclared properties are 400). Every
  CAMARA response in tests goes through `CamaraSpec.Validate`.
- **No personal data in logs.** Log phone numbers only through `[LoggerMessage]` methods
  with the parameter marked `[PhoneNumberData]`, so the redactor masks them. Never put a
  phone number in an exception message, a metric tag or a span attribute. SQL Server's
  duplicate key errors contain the key value, so never log such an exception as it is.
- **Kafka consumers are idempotent.** Record the event id in the same database
  transaction as the effect. Throw `InvalidMessageException` for a message that can never
  succeed; any other exception is retried, then dead-lettered.
- **Use the well-known library** (ASP.NET Core, EF Core, Confluent.Kafka, Polly through
  Microsoft.Extensions.Http.Resilience, OpenTelemetry, Duende.AccessTokenManagement)
  before writing your own. Explain in the PR when you don't.
- **Test at the seams.** HTTP endpoints through `WebApplicationFactory`, handlers through
  `IMessageHandler<T>`, both on real SQL Server/Kafka. Expected values come from the spec or
  worked examples, never recomputed the way the code does.
- **No secrets in the repo.** Configuration comes from the environment; local values live
  only in `docker-compose.yml` and `deploy/`, and are marked as local-only.
- **Fake numbers only:** `+999…` (country code 999 is unassigned) and ICCIDs starting `89999`.

## Workflow

1. Work starts from a GitHub issue. Use the `to-tickets` or `to-spec` skill to write them.
2. Branch from `main` (`feat/…`, `fix/…`, `chore/…`), implement with the `implement` skill
   (red, green, then review), one PR per issue.
3. Write the PR body with the `pr` skill. Link the issue with `Closes #N`.
4. Review with the `code-review` skill before asking for merge. CI must be green.
5. Commits follow Conventional Commits. **No `Co-Authored-By` trailers.**
