# Doorway on Azure

`main.bicep` describes everything Doorway runs on in Azure. GitHub Actions (`.github/workflows/api.yml`) deploys it
on every push to `main` that touches the API, its data or this folder.

| Resource | Tier | What it's for |
|---|---|---|
| App Service plan (Linux) and web app `doorway-<suffix>` | F1 (free) by default; B1 with `APP_SERVICE_SKU=B1` | The API and, later, the web page. .NET 10, HTTPS only |
| Azure Database for PostgreSQL, flexible server `doorway-pg-<suffix>` | Burstable B1ms, 32 GB, Postgres 16 | Buildings, floors, places, walk logs. Password sign-in is off: only Microsoft Entra ID |
| Log Analytics workspace and Application Insights | Pay as you go, capped at 1 GB a day | Requests, failures, database calls and logs from the API |

`<suffix>` is a hash of the resource group's id, so the names stay the same on every deploy and don't clash with
anyone else's.

## How the pieces connect

- **No database password anywhere.** The web app has a system-assigned managed identity, made the Postgres server's
  Entra administrator (`modules/postgres-admin.bicep`). The API asks Azure for a token as that identity and uses it as
  its password (`Database:UseEntraAuth`).
- **Postgres only answers Azure.** Its firewall allows Azure services and nothing else.
- **The app sets up its own database.** On start-up the API applies any new migrations and loads any floor file
  that changed (`Database:MigrateOnStartup`, `Database:SeedFrom`). The floor files ship inside the deploy package,
  so GitHub never needs to reach the database.
- **GitHub signs in with OpenID Connect.** No Azure password or publish profile is stored in GitHub. The workflow
  gets a short-lived token for the app registration `doorway-github`, which can only change `rg-doorway`.

## One-time setup

In [Azure Cloud Shell](https://shell.azure.com) (Bash):

```bash
SUB=$(az account show --query id -o tsv)
for p in Microsoft.Web Microsoft.DBforPostgreSQL Microsoft.Insights Microsoft.OperationalInsights; do az provider register -n $p; done
az group create -n rg-doorway -l eastus2

APP_ID=$(az ad app create --display-name doorway-github --query appId -o tsv)
az ad sp create --id $APP_ID
az role assignment create --assignee $APP_ID --role Contributor --scope /subscriptions/$SUB/resourceGroups/rg-doorway

az ad app federated-credential create --id $APP_ID --parameters '{"name":"gh-production","issuer":"https://token.actions.githubusercontent.com","subject":"repo:rabraham06/doorway:environment:production","audiences":["api://AzureADTokenExchange"]}'
az ad app federated-credential create --id $APP_ID --parameters '{"name":"gh-pull-request","issuer":"https://token.actions.githubusercontent.com","subject":"repo:rabraham06/doorway:pull_request","audiences":["api://AzureADTokenExchange"]}'

echo "AZURE_CLIENT_ID=$APP_ID"; echo "AZURE_TENANT_ID=$(az account show --query tenantId -o tsv)"; echo "AZURE_SUBSCRIPTION_ID=$SUB"
```

If `eastus2` is refused, the error lists the regions your subscription allows: use one of those.

Then on GitHub, under the repository's **Settings → Secrets and variables → Actions**:

- **Variables:** `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID` (the values printed above). Optional:
  `APP_SERVICE_SKU` = `B1` when you want the site always awake.
- **Secret:** `DOORWAY_APP_KEY`, any long random string (for example from `openssl rand -hex 32`). The Android app
  will send it with walk-log uploads.

Under **Settings → Environments**, create an environment named `production`. It needs no variables of its own; add
yourself as a required reviewer there if you want to approve each deploy.

## Deploying

Push to `main`, or run the workflow by hand (Actions → API test and deploy → Run workflow). The run's summary links
the live site. To see what a change would do first, open a pull request: its "preview" job prints Azure's what-if.

To delete everything: `az group delete -n rg-doorway`.
