# Slice 05: security review and hardening

**Status:** in progress.

## Outcome

The platform has been attacked on purpose, and what that found is fixed. Every app made from it starts with the
same defenses and checks, and with a review to pass before it goes online.

It comes before the template because [a template fix does not reach a project already generated](../brief.md).
Whatever is missed here is copied into every app.

AI makes attacks faster and cheaper. A model can read this public code, or turn a published fix into an attack, in
little time. So the plan is to look first, to update quickly, and to limit what one mistake exposes.

## Demo

Open a pull request that adds a package with a known serious flaw, and see that it cannot merge. Then give a fresh AI
session the code and a throwaway copy of the app, ask it to break in, and read its report. Each confirmed finding has a
test that failed before the fix.

## Scope

Four pull requests, in this order:

1. **The repository.**
   - Every check must pass before a merge. Today the web build, the images, the contract and the time zones can fail
     without blocking one.
   - The same free checks in every app, public or private: a secret scan, .NET's security analyzers, OSV-Scanner for
     packages and zizmor for workflows. NuGet gets lock files, which OSV-Scanner reads.
   - A script that turns on GitHub's protections and reports any that are missing, because a template cannot carry
     settings. For a private repository, it says which protections the plan does not include.
   - `SECURITY.md`, which says how to report a flaw privately.
2. **The threat model.** One page: what is protected, from whom, and the test that proves each defense. It includes the
   AI agents that work on the code, which text in an issue or a package could mislead.
3. **The app and its containers.**
   - a session ends after a fixed time, however often it is used
   - HTTPS is enforced by the browser (HSTS) on a hosted copy, and never on `localhost`, where it would affect every port
   - a limit on the size of a request, and on how often one visitor may read
   - containers that cannot gain privileges, with a read-only file system wherever the app allows it
   - a decision on how the owner learns of an attack. The hosted demo keeps no logs, on purpose, so it may be a count
     of refusals and not a record of them
4. **The attack, and the review that every app gets.** The exercise in the demo above, then its instructions as a skill
   that ships with the template. [The process](../process.md) gains the review below.

## The review every app gets

**What decides its depth is the data the app holds, not whether its code is public.**

| When | What |
|---|---|
| Every pull request | The checks. A focused review too, if it touches sign-in, personal data, uploads, outgoing requests or AI features |
| Before going online, with invented data | The threat model is brought up to date, and the attack is repeated |
| Before holding other people's data | The same, an incident runbook, and an outside reviewer if one can be found |
| While online | Alerts are read monthly. The full review is repeated every six months, and after a major change |

A serious finding stops the launch. A lesser one may be accepted, in writing and with the reason.

## Decided

- **Public is the usual case.** GitHub's own scanning, merge rules and deployment approval are free there. The other
  checks run as well, so that making a repository private never removes them all.
- **A private app that holds other people's data needs a paid GitHub plan**, because the free one cannot block a merge.
  No personal plan can require an approval before a private repository deploys.
- **CodeQL is for public repositories.** Its license does not allow private code without a paid plan. Opengrep is an
  optional replacement there.
- **Every tool is pinned by its hash**, and runs with read-only access and no secrets. A scanner can be attacked too.
- **An unfixed flaw that somebody could use is not described in this repository.** It goes in a private GitHub security
  advisory until the fix is out.
- **The attack runs against a throwaway local copy only**, never the hosted demo or anything that holds real data.

**Not in this slice:** a paid penetration test, a web application firewall, and reviewing apps other than the sample.

## Cost

Nothing in Azure. The tools are free, and so is GitHub Actions for a public repository.

## Done when

- [x] Secret scanning, push protection, code scanning and private vulnerability reporting are on. *Done by hand on
      2026-12-31. The script must find the same.*
- [x] CodeQL's first results are each fixed, or dismissed with a reason.
- [x] A pull request cannot merge when any check fails, or when it adds a package with a serious known flaw. *Both were
      tried at once on 2026-12-31: an old `lodash` failed the package check, and GitHub refused the merge.*
- [x] No open dependency alert is left without a fix or a written reason.
- [x] Each defense in [the threat model](../threat-model.md) names the test that proves it.
- [x] Each change to the app and its containers has a test that was seen to fail first.
- [x] The attack has run, and every confirmed finding is fixed or accepted in writing. *[The record](../reviews/2026-12-31.md).*
- [x] The app, its backup and its restore still work with the tighter containers.
- [ ] The review has been followed once, on the sample app. *In part on 2027-01-01: [the attacker's results were not
      repeated](../reviews/2027-01-01.md).*

## Risks

- **Checks that cry wolf get ignored.** Start with serious findings only, and remove a tool that finds nothing useful.
- **A new advisory could block unrelated work.** Only a serious one that has a fix blocks a merge. An exception needs a
  reason and an end date.
- **An AI review can miss a flaw, or invent one.** Only what can be reproduced counts, and a clean report is not proof.
- **Tighter containers could break the backup, the restore or the sign-in keys**, which write to volumes. Run them for
  real.
- **Ending sessions sooner could annoy the owner.** Choose the time with that in mind.
