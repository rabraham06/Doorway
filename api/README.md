# Doorway API

A small web service for Doorway: buildings, floors and room search across campus, walking routes, and the walk logs
phones upload. ASP.NET Core 10 and PostgreSQL. It runs on Azure App Service with Azure Database for PostgreSQL
([infra/](../infra/README.md)), and on your computer with Docker.

The app keeps working offline. The API adds what needs a network: floors updated without a new APK, search across
buildings, and walk logs that reach the team without `adb`.

## Endpoints

| Method and path | Returns |
|---|---|
| `GET /api/buildings` | Every building with its floors and their data versions |
| `GET /api/floors/{id}` | One floor's plan, in the JSON shape the app bundles (`ETag` is its data version, so an unchanged floor is a 304) |
| `GET /api/search?q=107` | Rooms across buildings, best first: an exact name, then fuzzy matches (`pg_trgm`) |
| `GET /api/route?floor=ba1-floor1&from=119&to=107` | A walking route from a place (or walkway node) to a place's nearest door, with turn-by-turn steps |
| `POST /api/walks` | A walk log as `PoseLog.cs` writes it (gzip welcome). Headers `X-Doorway-Key`, `X-Doorway-Device`, `X-Doorway-Log`. The same log sent twice is stored once |
| `GET /api/stats` | Per app version: logs, walks, arrival rate, checkpoint count and median checkpoint error |
| `GET /healthz` | 200 when the database answers and its schema is current |
| `GET /` | The web map: pick a building, search rooms and get walking directions (`wwwroot/`) |
| `GET /maps/{floor}.png` | A floor's map picture, for the web map |

The API and `/healthz` are for programs: the web map's scripts, the Android app, the deploy's smoke test and Azure's
availability test. A browser tab opened on them (the browser sends `Sec-Fetch-Dest: document`) gets a 404. This
keeps them off casual browsing only: the web map itself calls the API, so anyone can still see those calls in the
browser's developer tools or make them with curl. Writes (`POST /api/walks`) need the app key.

## How it fits the app

- **Same routing as the phone.** The project compiles the app's own `FloorPlan.cs`, `Walkable.cs` and `Router.cs`
  from `Assets/Navigation/Scripts` against a small Unity shim (`Doorway.Api/Unity/UnityShim.cs`). A change to the
  router changes both. The tests check routes against `Tools/tests/routing.py`.
- **Same floor data.** `seed` loads `Assets/Navigation/Data/<building>-floor<n>.json`, checks each with the app's
  `FloorPlan.Validate`, and keeps it whole (jsonb) plus its places as searchable rows. A floor whose file hasn't
  changed is left alone.
- **Same walk-log reading.** `Walks/WalkLog.cs` reads logs the way `Tools/databricks/doorway_logs.py` does. The
  tests compare its numbers with the Python's on a recorded field walk.

## Run it

With Docker (nothing else to install):

```sh
cd api
docker compose up --build -d              # API on http://localhost:8080 (floors load at start), Postgres on localhost:5432
curl "http://localhost:8080/api/route?floor=ba1-floor1&from=119&to=107"
```

With the .NET 10 SDK, against the compose Postgres (`docker compose up -d db`) or your own:

```sh
cd api/Doorway.Api
dotnet run -- seed      # migrates, then loads ../../Assets/Navigation/Data
dotnet run              # Development settings: appsettings.Development.json
```

## Test it

```sh
cd api
docker compose up -d db
dotnet test
```

Each run creates its own database, migrates and seeds it, and drops it at the end. Set `DOORWAY_TEST_POSTGRES`
to a connection string (without a database) to use another server. GitHub Actions runs the same tests against a
Postgres service on every change to the API, the routing code or the floor data (`.github/workflows/api.yml`).

## Database changes

The schema is EF Core migrations in `Doorway.Api/Data/Migrations`. After changing `Data/DoorwayDb.cs`:

```sh
cd api
dotnet tool restore
dotnet ef migrations add <Name> --project Doorway.Api --output-dir Data/Migrations
```

## Settings

| Setting | Environment variable | What |
|---|---|---|
| `ConnectionStrings:Doorway` | `ConnectionStrings__Doorway` | The Postgres connection string |
| `Database:MigrateOnStartup` | `Database__MigrateOnStartup` | Apply new migrations at start |
| `Doorway:AppKey` | `Doorway__AppKey` | The key the app sends with uploads. Without it, uploads are refused |
| `Database:SeedFrom` | `Database__SeedFrom` | Load changed floor files from this folder at start (`data`, deployed with the API) |
| `Database:UseEntraAuth` | `Database__UseEntraAuth` | Sign in to Postgres with the managed identity's Entra token instead of a password (Azure) |
| `APPLICATIONINSIGHTS_CONNECTION_STRING` | same | Send telemetry to Application Insights |

Azure sets these itself: see [infra/README.md](../infra/README.md).
