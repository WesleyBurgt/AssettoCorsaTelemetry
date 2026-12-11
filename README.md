# Assetto Corsa Telemetry

Capture real-time telemetry from **Assetto Corsa**, store it in a **TimescaleDB** hypertable and explore it in **Grafana**.

While you drive, the app receives physics data over Assetto Corsa's UDP remote telemetry interface (speed, throttle, brake, gear, RPM, G-forces, per-wheel slip/load/camber/suspension, car position, lap time and more), pushes it through RabbitMQ and bulk-inserts it into the database. A provisioned Grafana dashboard lets you overlay your laps right away.

## How it works

```
Assetto Corsa ──UDP:9996──▶ Listener ──▶ RabbitMQ ──▶ Processor ──▶ TimescaleDB ──▶ Grafana
```

| Project | Role |
|---|---|
| `AssettoCorsaTelemetry.Listener` | Worker service. Sends the UDP handshake to Assetto Corsa, publishes a `SessionReceived` message (car, driver, track, layout), subscribes to the telemetry stream and publishes a `TelemetryReceived` message for every packet. |
| `AssettoCorsaTelemetry.Processor` | Worker service. MassTransit batch consumers: telemetry is retrieved in batches and written with Postgres binary `COPY`. Sessions also create the car and track records if they don't exist yet. |
| `AssettoCorsaTelemetry.Core` | Entities, interfaces and services (domain logic). |
| `AssettoCorsaTelemetry.Dal` | EF Core / Npgsql data access, repositories and migrations (including the TimescaleDB hypertable setup). |
| `AssettoCorsaTelemetry.Dtos` | Message contracts shared between Listener and Processor. |
| `AssettoCorsaTelemetry.Benchmarks` | Load test for the ingestion pipeline (NBomber + Testcontainers). |

Infrastructure from `compose.yaml`: TimescaleDB (PostgreSQL 16), RabbitMQ (with management UI), Grafana and Adminer.

## Getting started

### Prerequisites

- [Docker](https://www.docker.com/) with Docker Compose
- [.NET 10 SDK](https://dotnet.microsoft.com/download) (for running migrations and the benchmark)
- Assetto Corsa on a PC that Docker can reach (Docker Desktop on the same Windows machine works out of the box)

### 1. Configure the environment

```bash
cp .env.example .env
```

Adjust the values if needed. The important ones:

| Variable | Default | Description |
|---|---|---|
| `POSTGRES_DB` / `POSTGRES_USER` / `POSTGRES_PASSWORD` | `appdb` / `postgres` / `postgres` | Database credentials |
| `RABBITMQ_HOST` / `RABBITMQ_USER` / `RABBITMQ_PASSWORD` | `rabbitmq` / `admin` / `admin` | RabbitMQ connection |
| `AC_IP` | `host.docker.internal` | Address of the machine running Assetto Corsa |
| `AC_PORT` | `9996` | Assetto Corsa UDP port |
| `GRAFANA_USER` / `GRAFANA_PASSWORD` | `admin` / `admin` | Grafana admin account |

### 2. Start the infrastructure

```bash
docker compose up -d db rabbitmq grafana adminer
```

### 3. Create the database schema

The Processor does **not** apply migrations itself, so run them once (the database must be reachable on `localhost:5432`):
```bash
dotnet ef database update --project AssettoCorsaTelemetry.Dal
```

The design-time factory reads `POSTGRES_DB`, `POSTGRES_USER` and `POSTGRES_PASSWORD` from your environment and falls back to `appdb` / `postgres` / `postgres`. If you changed these in `.env`, export them in your shell first.

### 4. Start the processor

```bash
docker compose up -d processor
```

### 5. Start a driving session, then the listener

Launch Assetto Corsa and **get into the car on track** first. The listener performs the UDP handshake when it starts, so there has to be a live session to answer it.

```bash
docker compose up -d listener
```

Check the logs with `docker compose logs -f listener`. You should see the handshake with car, driver and track, followed by "Subscribed to car telemetry". If it times out, make sure you are actually in a session and that `AC_IP` / `AC_PORT` are correct. Start the listener again whenever you begin a new session.

### 6. Look at your data

| Service | URL |
|---|---|
| Grafana | http://localhost:3000 (anonymous admin access is enabled for local use) |
| RabbitMQ management | http://localhost:15672 |
| Adminer | http://localhost:8081 |

The **speed dashboard** (folder *Assetto Corsa*) is provisioned automatically and plots speed over lap time for each completed lap, so you can compare laps directly.

> Compose mounts `./grafana/provisioning` and `./grafana/dashboards`. On a case-sensitive file system (Linux) make sure the folder names in the repository match this casing.

## Running the benchmark locally

The benchmark checks how well the ingestion pipeline keeps up under load. It is fully self-contained: it uses Testcontainers to spin up a **fresh TimescaleDB, RabbitMQ and Processor container** on every run, applies the migrations, publishes synthetic telemetry at a fixed rate, waits for the Processor to drain the queue and reports the results.

You don't need the main compose stack running (and it's best to stop it to avoid port clashes and skewed results). You only need Docker and the .NET 10 SDK.


### Start through Docker Compose

```bash
docker compose --profile benchmark run --rm benchmarks
```

This mounts the Docker socket so the benchmark container can start its own containers. Results are written to `./benchmark-output/`.

The first run takes a while because it pulls the images and builds the Processor image.

### Configuration

All settings are environment variables (see `.env.example`):

| Variable | Description | Default |
|---|---|---|
| `BENCH_MESSAGES_PER_SECOND` | Injected message rate | `1000` |
| `BENCH_SESSION_COUNT=10` | Amount of different SessionIds the benchmark runs with | `5`
| `BENCH_DURATION_SECONDS` | Test duration | `30` |
| `BENCH_WARM_UP_SECONDS` | Warm-up before measuring | `10` |
| `BENCH_INTERVAL_SECONDS` | Injection interval | `1` |
| `BENCH_MIN_DELIVER_RATE` | Minimum average delivery rate (msg/s) to pass | `333` |
| `BENCH_MAX_LOSS_PCT` | Maximum allowed share of messages not inserted | `0.1` |
| `BENCH_OUTPUT` | Path of the JSON summary | `benchmark-results.json` |

### Reading the results

The console prints how many messages were published to RabbitMQ, delivered to consumers and actually inserted into `PhysicsData`, the percentage that never made it into the database, and the average and peak delivery rates. The same numbers are saved to the JSON file at `BENCH_OUTPUT`, and NBomber writes its own report to a `reports` folder.

The run **fails with exit code 1** if the loss exceeds `BENCH_MAX_LOSS_PCT` or the average delivery rate drops below `BENCH_MIN_DELIVER_RATE`.

### CI

`.github/workflows/benchmark.yml` runs the same benchmark on pull requests that touch the application code (and on manual dispatch) at 500 msg/s for 30 seconds, adds the results to the job summary and uploads them as an artifact.

## Development notes

Add a migration after changing the model:

```bash
dotnet ef migrations add <Name> --project AssettoCorsaTelemetry.Dal
```

Each Assetto Corsa physics packet is a fixed-size struct (`RTCarInfo`), so the Listener ignores packets smaller than 328 bytes.