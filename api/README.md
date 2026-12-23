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

## How it fits the app

- **Same routing as the phone.** The project compiles the app's own `FloorPlan.cs`, `Walkable.cs` and `Router.cs`
  from `Assets/Navigation/Scripts` against a small Unity shim (`Doorway.Api/Unity/UnityShim.cs`). A change to the
  router changes both. The tests check routes against `Tools/tests/routing.py`.
- **Same floor data.** `seed` loads `Assets/Navigation/Data/<building>-floor<n>.json`, checks each with the app's
  `FloorPlan.Validate`, and keeps it whole (jsonb) plus its places as searchable rows. A floor whose file hasn't
  changed is left alone.
- **Same walk-log reading.** `Walks/WalkLog.cs` reads logs the way `Tools/databricks/doorway_logs.py` does. The
  tests compare its numbers with the Python's on a recorded field walk.

## Walk logs from phones

The app's `WalkUploader.cs` sends each finished log here, when its user has turned on **Share walk logs** in Settings.

- **Building an APK that can upload:** set the environment variable `DOORWAY_APP_KEY` to the API's key before
  opening Unity or running `BuildNavigateScene.BuildApk`. Without it the switch says "Not available in this build".
  The key goes into the generated scene (`Assets/Scenes/Navigate.unity`), which git ignores: never commit it.
- **What the key is worth:** it's inside the APK, so someone determined can take it out. It lets them add logs, not
  read, change or delete any. Uploads are limited to 30 a minute, 8 MB each and `Doorway:MaxWalksPerDay` a day.
  If it's abused, change the `DOORWAY_APP_KEY` secret on GitHub, deploy, and build a new APK; old APKs stop uploading.
- **Who a log is from:** the phone's model and random digits made at the first upload, not a serial or an account.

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
| `Doorway:MaxWalksPerDay` | `Doorway__MaxWalksPerDay` | New walk logs accepted in any 24 hours, from everyone together (200 unless set) |
| `Database:SeedFrom` | `Database__SeedFrom` | Load changed floor files from this folder at start (`data`, deployed with the API) |
| `Database:UseEntraAuth` | `Database__UseEntraAuth` | Sign in to Postgres with the managed identity's Entra token instead of a password (Azure) |
| `APPLICATIONINSIGHTS_CONNECTION_STRING` | same | Send telemetry to Application Insights |

Azure sets these itself: see [infra/README.md](../infra/README.md).
