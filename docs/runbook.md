# Running the hosted demo

One Azure resource group, `slipway-demo`, holds everything. The commands need the
[Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli), signed in as the subscription's owner, and work in
any shell. The [plan](slices/04-first-live-demo.md) has the cost.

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

1. Create the group and what the demo stands on. The comment at the top of
   [`demo.bicep`](../deploy/azure/demo.bicep) has both commands.
2. In GitHub, make an environment named `demo` that admits `main` only and needs an approval. Give it three secrets:
   `AZURE_CLIENT_ID`, which the deployment printed as `deployerClientId`, `AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID`.
3. **Verify the email address.** Azure sends a code to an address it has not seen before, and it is good for 30 minutes.
   In the Azure portal, open the action group `slipway-demo-tell`, find `owner` and enter it. Until then, warnings may
   not arrive.
4. [Deploy](#deploy).

## Deploy

Merging does not deploy. On GitHub, open **Actions**, **deploy-demo**, **Run workflow**, on `main`. Then approve it. It
takes about three minutes, and what visitors wrote is lost. If the demo is stopped, [start it](#start-it) first: the run ends
by visiting it, and fails if nothing answers.

A change to `demo.bicep` is not in that run. Repeat its deployment command by hand. That also renews the demo.

## Renew it

Give it a new last day. It deletes itself that day, soon after 09:00 UTC, when Azure checks the date.

```sh
az group update --name slipway-demo --set tags.expires=2027-06-30
```

**If you let it expire, check the next day that it is gone.** What deletes it is in the group too, and goes early, so nothing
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
