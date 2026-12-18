# Deploying CadenceHub to Azure Container Apps

This puts CadenceHub on a public HTTPS address in your Azure subscription. You need:

- An Azure subscription where you can create resource groups.
- The Azure CLI (`az`), signed in with `az login`.
- About 20 minutes.

What gets created (in one resource group):

| Resource | Why |
|---|---|
| Container App `cadencehub` | Runs the app, with HTTPS and an `*.azurecontainerapps.io` address |
| Container registry | Holds the app's images |
| Azure SQL (serverless) | The database; pauses itself after an hour without use |
| Storage account + file share | Keeps uploaded import files across restarts |
| Log Analytics | App logs and errors |
| Managed identity | Lets the app pull images without a password |

Rough cost at low use: about USD 25–40 a month, mostly the SQL database and the always-on app.

## 1. Create the resource group

```powershell
az group create --name rg-cadencehub --location centralindia
```

## 2. First pass: everything except the app

Copy `main.parameters.example.json` to `main.parameters.json`, and put your email in `adminEmail`. Then run the following. It asks for the SQL password and the first admin's temporary password, so they are never saved in a file.

```powershell
az deployment group create --resource-group rg-cadencehub --template-file deploy/main.bicep --parameters deploy/main.parameters.json
```

The output has `registryName`. Keep it for the next steps.

## 3. Build the image in Azure

You don't need Docker on your computer: the registry builds the image. Run this from the repository folder:

```powershell
az acr build --registry <registryName> --image cadencehub:1.0.0 --build-arg VERSION=1.0.0 .
```

## 4. Second pass: start the app

```powershell
az deployment group create --resource-group rg-cadencehub --template-file deploy/main.bicep --parameters deploy/main.parameters.json image=<registryName>.azurecr.io/cadencehub:1.0.0
```

The output `appUrl` is CadenceHub's address. The first start creates the database tables, which takes up to a minute. After that:

1. Open the address and sign in with `adminEmail` and the temporary password you typed.
2. CadenceHub asks you to choose your own password.
3. Go to **Settings → Users** to add your team.

## 5. Automatic deployments from GitHub (optional)

`.github/workflows/deploy-azure.yml` runs the tests on every push. On `main`, it also builds a new image and rolls it out. Set it up once:

1. Create an app registration for GitHub, with a federated credential for your repository's `main` branch:

   ```powershell
   az ad app create --display-name cadencehub-github
   ```

   Then, in the Azure portal, open the app registration and go to **Certificates & secrets → Federated credentials → GitHub Actions**. Choose your organisation, the repository and branch `main`, and environment `production`.
2. Give it **Contributor** on the resource group:

   ```powershell
   az role assignment create --assignee <app-id> --role Contributor --scope /subscriptions/<sub-id>/resourceGroups/rg-cadencehub
   ```

3. In GitHub, go to **Settings → Secrets and variables → Actions** and add the following.
   - **Secrets:**
     - `AZURE_CLIENT_ID`: the app registration's ID.
     - `AZURE_TENANT_ID`: your tenant ID.
     - `AZURE_SUBSCRIPTION_ID`: your subscription ID.
   - **Variables:**
     - `AZURE_REGISTRY_NAME`: the registry name from step 2.
     - `AZURE_CONTAINER_APP`: `cadencehub`.
     - `AZURE_RESOURCE_GROUP`: `rg-cadencehub`.

## Turning on Outlook and calling

These come from the app's settings, never from files in the repository.

- **Outlook:**
  1. In the app registration from the main README, add the redirect URI `https://<your app address>/Mailbox/Callback`.
  2. Deploy again with `microsoftClientId=<id>` and `microsoftClientSecret=<secret>`.
- **Twilio:** deploy again with `telephonyProvider=Twilio`, plus `twilioAccountSid`, `twilioAuthToken` and `twilioFromNumber`.

**Settings** in CadenceHub shows whether each one is set up.

## Your own domain (optional)

In the portal, open the Container App and go to **Custom domains → Add**. Pick a free managed certificate and add the DNS records it shows. Remember to update the Outlook redirect URI to the new address.

## Good to know

- **Always on.** `minReplicas` is 1 because background work (imports, wait steps, automatic emails, reply checks) runs inside the app. Don't set it to 0.
- **Health checks.** `/health/live` says the app is running; `/health/ready` also checks the database. Azure uses both.
- **Logs.** In the portal, open the Container App and go to **Log stream**. For history, go to **Logs** and query `ContainerAppConsoleLogs_CL`.
- **Database updates** run automatically when a new version starts.
- **Backups.** Azure SQL keeps 7 days of point-in-time backups by default. You can raise this in the portal under **SQL database → Backups**.
- **Secrets.** Passwords and keys are stored as Container App secrets. To change one, run the deployment again with the new value; the app restarts with it.
