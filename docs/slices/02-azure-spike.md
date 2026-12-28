# Slice 02: Azure spike

**Status:** in progress. The app runs in Azure in a throwaway resource group with a $20 budget alert.
First results are under Findings.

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
- [ ] A decision record chooses Container Apps or the virtual machine fallback.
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
