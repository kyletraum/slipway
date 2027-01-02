# Running the hosted demo

One Azure resource group, `slipway-demo`, holds everything. The commands need the
[Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli), signed in as the subscription's owner, and run in any
shell from the repository's folder. Setting up also needs the [GitHub CLI](https://cli.github.com), signed in as the repository's owner. The [plan](slices/04-first-live-demo.md) has the cost.

## When an email arrives

| It says | What happened | What to do |
|---|---|---|
| Fired: `slipway-demo-running-too-long` | It ran for more than six of the last 24 hours, and was stopped | [Start it](#start-it), once you know why |
| A budget at 100% | The month's budget is spent, and it was stopped | Look at the cost before starting it |
| A budget at 50%, or a forecast | Nothing yet | Look at the cost |
| Fired: `slipway-demo-expire-failed` | It deletes itself within a week, or the expiry is broken | [Renew it](#renew-it). If the date is further away, look at the last run of the workflow `slipway-demo-expire` |
| Fired: `slipway-demo-stop-failed` | It should have been stopped, and may still be running | [Stop it](#stop-it) by hand now |
| Resolved: any of them | The cause has passed | Nothing |

## Set it up

Once for each new resource group.

1. **Create the group.**

   ```sh
   az group create --name slipway-demo --location eastus
   ```

2. **Ask GitHub how it names this repository** in the tokens it gives Azure.

   ```sh
   gh api "repos/{owner}/{repo}/actions/oidc/customization/sub" --jq .sub_claim_prefix
   ```

3. **Create what the demo stands on.** Put your address in place of `ADDRESS`, and the last step's answer in place of
   `PREFIX`. It prints the `deployerClientId` that the next step needs.

   ```sh
   az deployment group create --resource-group slipway-demo --template-file deploy/azure/demo.bicep --parameters alertEmail=ADDRESS githubSubject=PREFIX:environment:demo --query properties.outputs
   ```

4. **Let GitHub in.** The first time, make an environment named `demo` in the repository's settings that admits `main` only
   and needs an approval. Then give it three secrets. Each command asks for the value.

   ```sh
   gh secret set AZURE_CLIENT_ID --env demo
   gh secret set AZURE_TENANT_ID --env demo
   gh secret set AZURE_SUBSCRIPTION_ID --env demo
   ```

   The first is `deployerClientId`, and it is new for each group. `az account show` prints the other two, as `tenantId` and
   `id`.
5. **Verify the email address.** Azure sends a code to an address it has not seen before, and it is good for 30 minutes.
   In the Azure portal, open the action group `slipway-demo-tell`, find `owner` and enter it. Until then, warnings may
   not arrive.
6. [Deploy](#deploy).
7. [Compare what is there](#what-is-there) with the list.
8. [Find its address](#find-its-address), and correct it wherever it was shared. A group made again gets a different one.

## Find its address

It is not written in this public repository, and the deployment's log hides it.

```sh
az resource show --resource-group slipway-demo --name slipway-demo --resource-type Microsoft.App/containerApps --query properties.configuration.ingress.fqdn --output tsv
```

That is the name Azure gives it. Once it has [a domain name of its own](#give-it-a-domain-name), it refuses this one.

## Give it a domain name

**Not tried yet.** Optional. `app.demo.example.com` stands for the name below.

**A certificate makes the name public.** Each one is listed in public logs, which bots read, so expect visits that nobody
invited. They wake the demo, and count toward the hours after which it is stopped.

1. **Deploy without the name first**, so that there is an app to point it at. If `demo.bicep` changed since the group was made,
   repeat step 3 of [setting it up](#set-it-up) too: GitHub needs the permission to make a certificate.
2. **Print the two values** for the DNS records: [the name Azure gives it](#find-its-address), and this one.

   ```sh
   az resource show --resource-group slipway-demo --name slipway-demo --resource-type Microsoft.App/containerApps --query properties.customDomainVerificationId --output tsv
   ```

3. **Add two DNS records** by hand.

   | Name | Type | Value |
   |---|---|---|
   | `app.demo.example.com` | CNAME | The name Azure gives it. Directly, and not through a proxy such as Cloudflare's |
   | `asuid.app.demo.example.com` | TXT | The value from step 2 |

4. **Give GitHub the name.** It asks for the value: the name alone, without `https://`.

   ```sh
   gh secret set CUSTOM_DOMAIN --env demo
   ```

5. [Start it](#start-it) if it is stopped, and [deploy](#deploy). Azure cannot make or renew a certificate for an app that is
   stopped.

To go back, delete that secret and deploy. **When the demo is deleted or expires, delete both DNS records the same day.** One that is
left could let somebody else answer at your address. A group made again gets another name from Azure, so start again at step 1, with the
secret deleted.

## Let it send email

**Not tried yet.** Optional. Without these settings it sends none, and the demo is for looking only: changing something takes an
[email address that was confirmed](decisions/0012-demo-guests.md). The provider must know the domain that it sends from.
**Give the demo a password or key of its own**, which can only send, and only from that domain. Then one that leaks can be
canceled without stopping another app's email. Best is an account of its own, because anybody can make the demo send email and use up
what the account allows in a day.

```sh
gh variable set EMAIL_HOST --env demo --body smtp.example.com
gh variable set EMAIL_USERNAME --env demo --body the-user-name
gh secret set EMAIL_FROM --env demo
gh secret set EMAIL_PASSWORD --env demo
gh secret set DEMO_TELL_ADDRESS --env demo
```

The last three ask for the value: the address it sends from, the password or API key, and your own address. That one gets an email
for each person who confirms theirs. **The page promises them six months at most**, so make a rule in that mailbox that deletes those
emails in time. If the address it sends from has no mailbox, set the secret `EMAIL_REPLY_TO` to one that has, and answers go
there. It uses port 587 with `StartTls`. For a
provider that wants the other kind, set the variables `EMAIL_PORT` to `465` and `EMAIL_SECURITY` to `Tls`.

[Deploy](#deploy), open the demo so that it is running, and send yourself a test from inside it:

```sh
az containerapp exec --resource-group slipway-demo --name slipway-demo --container api --command "dotnet /app/Api.dll test-email you@example.com"
```

## What is there

```sh
az resource list --resource-group slipway-demo --query "[].[type, name]" --output tsv
```

It should print these twelve, and a certificate if it has a domain name of its own:

| Type | Name | What it is for |
|---|---|---|
| `Microsoft.App/containerApps` | `slipway-demo` | The demo |
| `Microsoft.App/managedEnvironments` | `slipway-demo` | Where it runs |
| `Microsoft.ContainerRegistry/registries` | `slipway` and 13 characters | The private images. The only fixed cost |
| `Microsoft.ManagedIdentity/userAssignedIdentities` | `slipway-demo-pull` | Reads the images |
| `Microsoft.ManagedIdentity/userAssignedIdentities` | `slipway-demo-deploy` | GitHub deploys as this |
| `Microsoft.Logic/workflows` | `slipway-demo-stop` | Stops the demo |
| `Microsoft.Logic/workflows` | `slipway-demo-expire` | Deletes the group when it expires |
| `Microsoft.Insights/actiongroups` | `slipway-demo-stop` | Calls the first workflow and sends an email |
| `Microsoft.Insights/actiongroups` | `slipway-demo-tell` | Sends an email |
| `Microsoft.Insights/metricalerts` | `slipway-demo-running-too-long` | Comes with the first deployment, not before |
| `Microsoft.Insights/metricalerts` | `slipway-demo-stop-failed` | Watches the first workflow |
| `Microsoft.Insights/metricalerts` | `slipway-demo-expire-failed` | Watches the second |

That list leaves out a budget named `slipway-demo`, and three roles: `Deploy slipway-demo`, `Stop slipway-demo` and
`Expire slipway-demo`.

## Deploy

Merging does not deploy. On GitHub, open **Actions**, **deploy-demo**, **Run workflow**, on `main`. It builds and tries
the images first, then waits for your approval. Approve it within a day, because the images are kept no longer. What
visitors wrote is lost. If the demo is stopped, [start it](#start-it) first: the run ends by visiting it, and fails if
nothing answers.

A change to `demo.bicep` is not in that run. Repeat step 3 of [setting it up](#set-it-up) by hand. That also renews the demo.

## Renew it

Give it a new last day. It deletes itself that day, soon after 09:00 UTC, when Azure checks the date.

```sh
az group update --name slipway-demo --set tags.expires=2027-06-30
```

**If you let it expire, delete the DNS records of [its domain name](#give-it-a-domain-name), if it has one, and check the next
day that it is gone.** What deletes it is in the group too, and goes early, so nothing
would try again or send an email if Azure could not finish. This should print `false`:

```sh
az group exists --name slipway-demo
```

## Stop it

Visitors get an error until it is started again.

```sh
az resource invoke-action --action stop --api-version 2025-07-01 --resource-group slipway-demo --name slipway-demo --resource-type Microsoft.App/containerApps
```

## Start it

```sh
az resource invoke-action --action start --api-version 2025-07-01 --resource-group slipway-demo --name slipway-demo --resource-type Microsoft.App/containerApps
```

**After it ran too long, wait for the "Resolved" email if you can.** The alert fires once and then waits until the last 24
hours are back under the limit. A demo started before that has only the budget to stop it.

## Clear what visitors wrote

It clears itself when nobody has visited for about ten minutes. To do it at once, [stop it](#stop-it) and
[start it](#start-it).

## Delete it

**If it has [a domain name of its own](#give-it-a-domain-name), delete that name's two DNS records first.**

This cannot be undone, but [setting it up](#set-it-up) again takes a few minutes. Nothing in it is worth keeping.
Deleting can take half an hour.

```sh
az group delete --name slipway-demo
```

Azure keeps the definitions of its three roles, which then grant nothing. To remove them too:

```sh
az role definition delete --name "Deploy slipway-demo"
az role definition delete --name "Stop slipway-demo"
az role definition delete --name "Expire slipway-demo"
```
