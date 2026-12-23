# Doorway on Azure

`main.bicep` describes everything Doorway runs on in Azure. GitHub Actions (`.github/workflows/api.yml`) deploys it
on every push to `main` that touches the API, its data or this folder.

| Resource | Tier | What it's for |
|---|---|---|
| App Service plan (Linux) and web app `doorway-<suffix>` | F1 (free) by default; B1 with `APP_SERVICE_SKU=B1` | The API and the web map at `/`. .NET 10, HTTPS only |
| Azure Database for PostgreSQL, flexible server `doorway-pg-<region>-<suffix>` | Burstable B1ms, 32 GB, Postgres 16 | Buildings, floors, places, walk logs. Password sign-in is off: only Microsoft Entra ID |
| Log Analytics workspace and Application Insights | Pay as you go, capped at 1 GB a day | Requests, failures, database calls and logs from the API |
| Alerts (`modules/monitoring.bicep`) | Free | More than 5 server errors in 15 minutes. An availability test on `/healthz` (three US locations every 5 minutes) is there but off: it costs about $13 a month. Turn it on with `availabilityTest=true` |
| Uptime check (`.github/workflows/uptime.yml`) | Free (GitHub Actions) | `/healthz`, search, a route and the web map every 30 minutes; GitHub emails you when a run fails |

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
  gets a short-lived token for the managed identity `doorway-github`, which can only change `rg-doorway`.

## One-time setup

Done once, in [Azure Cloud Shell](https://shell.azure.com) (Bash). The deploy identity is a user-assigned managed
identity, not an app registration: the UCF directory doesn't let students register apps, and a managed identity
needs only rights on the subscription. The Azure for Students subscription allows only some regions (westus3,
northcentralus, belgiumcentral, norwayeast, canadacentral). The resource group and the deploy identity live in North
Central US, but its App Service quota is 0 (F1 and B1), so `main.bicep` puts the app in West US 3, where F1 validates.
Postgres B1ms failed in West US 3 (SkuNotAvailable) and North Central US (no capacity), so the database is in Canada Central. Check another region with
`az deployment group validate -g rg-doorway -f infra/main.bicep -p appKey=test location=<region>`.

```bash
SUB=$(az account show --query id -o tsv)
for p in Microsoft.Web Microsoft.DBforPostgreSQL Microsoft.Insights Microsoft.OperationalInsights Microsoft.ManagedIdentity; do az provider register -n $p; done
az group create -n rg-doorway -l northcentralus

az identity create -g rg-doorway -n doorway-github
PRINCIPAL_ID=$(az identity show -g rg-doorway -n doorway-github --query principalId -o tsv)
# GitHub's token names the repository with its owner and repository ids (repo:<owner>@<id>/<repo>@<id>:...).
# Find them with: curl -s https://api.github.com/repos/rabraham06/doorway | jq '.owner.id, .id'
for f in "gh-production-id:environment:production" "gh-pull-request-id:pull_request"; do
  az identity federated-credential create -g rg-doorway --identity-name doorway-github --name ${f%%:*} \
    --issuer https://token.actions.githubusercontent.com --subject "repo:rabraham06@187062734/Doorway@1416050138:${f#*:}" \
    --audiences api://AzureADTokenExchange
done
az role assignment create --assignee-object-id $PRINCIPAL_ID --assignee-principal-type ServicePrincipal \
  --role Contributor --scope /subscriptions/$SUB/resourceGroups/rg-doorway

echo "AZURE_CLIENT_ID=$(az identity show -g rg-doorway -n doorway-github --query clientId -o tsv)"
echo "AZURE_TENANT_ID=$(az account show --query tenantId -o tsv)"; echo "AZURE_SUBSCRIPTION_ID=$SUB"
```

Then on GitHub, under the repository's **Settings → Secrets and variables → Actions**:

- **Variables:** `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID` (the values printed above). Optional:
  `APP_SERVICE_SKU` = `B1` when you want the site always awake, and `ALERT_EMAIL` = the address alerts should email.
  Without `ALERT_EMAIL` the alerts still fire, but only show in the portal under Monitor → Alerts.
- **Secret:** `DOORWAY_APP_KEY`, any long random string (for example from `openssl rand -hex 32`). The Android app
  will send it with walk-log uploads.

Under **Settings → Environments**, create an environment named `production`. It needs no variables of its own; add
yourself as a required reviewer there if you want to approve each deploy.

## Deploying

Push to `main`, or run the workflow by hand (Actions → API test and deploy → Run workflow). The run's summary links
the live site. To see what a change would do first, open a pull request: its "preview" job prints Azure's what-if.

To delete everything: `az group delete -n rg-doorway` (this deletes the deploy identity too; redo the setup to deploy again).
