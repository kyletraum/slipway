# Slice 02: Azure spike

**Status:** in progress. The app runs in Azure in a throwaway resource group with a $20 budget alert.
Results so far are under Findings, and [Still open](#still-open) lists what is left. The hosting is
decided, in [record 6](../decisions/0006-container-apps.md).

## Outcome

We know whether a demo can start on demand, reset itself, stop when idle and stay within a cost
limit on Azure Container Apps.

## Demo

Open the link to a stopped demo, watch it start, change some data, and leave. Return after it has
stopped and find the original data.

## Questions to answer

| Question | Good enough |
|---|---|
| Can the app, Migrator and PostgreSQL start together in one container app? | Yes, ten times out of ten |
| Does a one-shot Migrator work there, or must its job move elsewhere? | A working arrangement, written down |
| How long does a cold start take? | Under 60 seconds, to be confirmed by trying it |
| Does it return to zero when idle, and how soon? | Yes, without intervention |
| Is the data reset after each stop? | Yes, every time |
| Do sign-in and rate limiting work behind Azure's HTTPS proxy? | Yes, with each visitor's own address |
| Can background web traffic keep it awake? | Measured over a day |
| Does the budget alert shut it off? | Shown with a test alert |
| What does it cost at rest, and at worst for a month? | Both figures, with their sources |

## Method

- Use a throwaway resource group that holds everything, so one deletion removes it all.
- Allow at most one running copy, and set the log cap and budget alert before the app is deployed.
- Deploy from GitHub Actions with short-lived credentials and no stored Azure password.
- Delete the resource group at the end, and check that nothing is left.

## Done when

- [ ] Every question has an answer, with how it was found.
- [x] A decision record chooses Container Apps or the virtual machine fallback.
- [ ] The resource group is gone.

## Risks

- **The containers may not start in a usable order.** Test this first, because it decides the design.
- **Costs that remain at zero use**, such as an image registry or logs. List every resource created.
- **Cost data arrives late**, so the shut-off can overshoot. The one-copy limit is the real bound.

## Findings

### Before Azure, 2026-12-28

One replica was imitated with Docker: the three real images on one shared network, started at the same
moment, always restarted, and limited to 1 vCPU and 2 GiB in total.

- **The containers start in a usable order.** Ten fresh starts out of ten were ready, in 9 to 12
  seconds, two at a time. This leaves out Azure's own start-up and downloading the images, so it is a
  lower bound.
- **The Migrator cannot stay a one-shot.** Always restarted, it ran again twice in about 30 seconds. It
  cannot be an init container either: those finish before PostgreSQL starts. It works beside the
  others with the command `dotnet /app/Migrator.dll && exec sleep infinity`, and no change to its code.
- **The API answers 500 for a few seconds, until the Migrator is done.** Nothing makes it wait, so a
  probe must keep visitors away until `/api/v1/auth/state` answers 200.

Four things assumed `localhost` and would have stopped sign-in at an Azure address. Each is now a
setting, off unless given:

- `Auth__PasskeyDomain`: the host name passkeys belong to. The API tells the page.
- `AllowedHosts`: the app's address, and `localhost` for the probe, which must send an accepted name.
- `Proxy__Trusted`: read the visitor's address and scheme from the proxy. Azure appends to what the client
  sent, so [only the rightmost address](https://learn.microsoft.com/en-us/azure/container-apps/ingress-overview)
  is used.
- With a trusted proxy, the sign-in limit is counted per visitor. It was one window for everybody.

### In Azure, 2026-12-28

One container app in East US: three containers, 1 vCPU and 2 GiB in total, at most one copy, no stored
logs, and images from a private registry that the app reads with a managed identity.

- **The first start worked**, about 50 seconds after the create command was sent, with no container
  restarted.
- **It returned to zero without intervention.** Azure's count of running copies
  and its processor use both ended 8 to 9 minutes after the last request. The list of copies was only
  seen empty later, so the time that is billed still has to be confirmed.
- **A cold start from zero took 23 seconds.** One measurement. The visitor's request waited, then succeeded.
- **The data was reset.** The Migrator applied its migrations to an empty database again.
- **Rate limiting works behind the proxy.** Ten sign-in attempts were accepted and the next refused,
  also with a made-up `X-Forwarded-For`. That two real visitors get separate windows is shown by an
  integration test, not yet from two networks.
- **Plain HTTP is redirected to HTTPS**, and an unknown host name gets 404 from Azure.
- **Sign-in works at the Azure address.** A person enrolled with the setup code and a real passkey, signed
  out, and signed in again. The passkey stops working once the demo stops, because its data is reset.

### Left alone for a day, 2026-12-28 to 29

Nobody opened the demo's address from 15:55 UTC, and Azure's own metrics were read afterward.

- **Nothing woke it in 24 hours.** Azure counted no requests and no running copies, in all 288 samples. The same
  query over the hours before found both, so the zeros are real.
- **This holds only for an address nobody has published.** Measure again once the link is public.

### The database's open door

**PostgreSQL's image accepts any user from its own machine without a password**, and in one container app the API
is on the same machine. So the API's limited login limited nothing: code running there could have become the
superuser. This was seen in Docker with the same arrangement, not tried in Azure. The spike still has it. The
template must set the password method, as the local deployment does.

### The shut-off

A budget alone reacts too late. Cost data can arrive days after the use, and Azure compares it with a budget
about once a day. So there are two triggers and one action:

- **Running too long:** an alert on the app's count of running copies, more than six hours in the last 24,
  checked every five minutes. The count is sampled twice a minute, so the limit is a total of 720. An average
  does not work: samples from before the app existed are missing, and it read too high at once.
- **Spending too much:** the budget, at 100% of actual cost.
- **Both email the owner and stop the app.** A small Logic App sends the stop request, as an identity that may
  do only that, to this one app. It ignores the message that an alert has cleared, which would otherwise stop a
  demo that somebody had just started again.

Tested on 2026-12-29, with the limit lowered from 720 samples to 4 and then put back:

- **Running too long stopped it**, about seven minutes after the limit was lowered. That is how far a real
  overrun could go past the limit.
- **A visit does not wake a stopped demo.** Four visits got 404, and no copy started. Only a start command does.
- **A restarted demo stayed up when the alert cleared**, 14 minutes after the restart. The message arrived, and
  the stop was skipped.
- **The budget's path stopped it within 12 seconds** of Azure's sample budget alert. A real overspend has not been
  seen, so how late a real alert arrives is unknown.
- **One of the three emails did not arrive**, and it was the one that matters: that the demo had run too long and was
  stopped. The one for the budget did, and so did the one saying the alert had cleared. Azure's record shows the
  same action group running each time, and not why. The stop itself does not depend on the email.
- These went to whoever owns the subscription. Microsoft says that needs an address in
  [their directory profile](https://learn.microsoft.com/en-us/azure/azure-monitor/alerts/action-groups), which this
  owner's lacks. An address given directly must be verified by hand with a code, within 30 minutes. The template
  should take an address, and the runbook must include that step.
- **With a verified address, the missing email arrived.** The test was repeated on 2026-12-30: the demo was stopped
  about eight minutes after the limit was lowered, and the email came at once.

### More cold starts, 2026-12-29 and 30

Eleven starts from zero, counting the first one. **All eleven answered the first request, in 23 to 53 seconds, with a
median of 32.** Three took more than 45. Two followed many hours unused, and eight were made in a row, each about ten
minutes after the last.

In those eight, each start was a new copy, no container restarted, and the Migrator applied every migration to an
empty database. The first visit after a start command, which is not counted, took 39.6 seconds.

### Cost

From Azure's public price list for East US, read 2026-12-29. **Calculated.** Azure's own figures so far, which can
still change, show $0.17 for the first full day, all but a fraction of a cent of it for the registry.

| | A month |
|---|---|
| At rest: the registry, at $0.1666 a day | $5 |
| Six hours a day, just under the shut-off's limit | about $20 |
| Awake all month, if every control failed | about $80 |

The app is 1 vCPU and 2 GiB: $0.108 for each hour it runs, after a monthly free allowance of about 50 hours that
the whole subscription shares. Network traffic and the alert rule are extra, and expected to be small.

### Deploying from GitHub, 2026-12-30

- **It works without a stored Azure password.** Started by hand from `main` and approved, the workflow built and tried
  the images, pushed them and updated the app, in three and a half minutes. Azure then ran the images with that
  commit's tag, and no container restarted.
- **A run from another branch was refused** by GitHub before its first step. That Azure would also refuse a token
  from anywhere else is how it is set up, and was not tried.
- **The first visit after the deployment got no answer within 90 seconds.** The next one did. Why is not known;
  downloading the new images is likely. The workflow makes that visit, so that no person has to.
- GitHub names this repository in its tokens with ID numbers, `repo:owner@id/name@id:environment:demo`. Azure must be
  given exactly that form.
- Azure's built-in role for updating an app can also delete it and read its secrets. The real demo needs a
  narrower one.

### Still open

- [ ] The cost once Azure's figures have settled. The app has shown none, which fits its free allowance.
- [ ] Two visitors on different networks get separate limits.
- [ ] Deleting the resource group, and the custom role made for the shut-off, which is not in the group.
