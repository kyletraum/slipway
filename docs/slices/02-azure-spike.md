# Slice 02: Azure spike

**Status:** planned. It needs approval of the subscription and estimated cost before it creates
anything.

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
