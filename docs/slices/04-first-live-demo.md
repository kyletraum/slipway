# Slice 04: the first live demo

**Status:** in progress. [Decision 6](../decisions/0006-container-apps.md) chose the hosting. The demo is online,
with its shut-off and expiry. The [runbook](../runbook.md) says how to run it.

## Outcome

Anybody can open a link in the README and use the sample app. The demo starts when visited, resets when it
stops, and cannot run up a large bill. Files in this repository create it, so it can be deleted and made
again.

## Demo

From a phone, open the link while the demo is stopped. Wait for it to start, press "Explore the demo" and
change an event. Come back after it has stopped, and find the sample events as they were. Then merge a small
change, approve the deployment, and see it online.

## Scope

Three pull requests, in this order:

1. **The demo as files.** One Bicep template for the app, its registry and its cost controls, in a new
   resource group. It sets what the spike set by hand, and what demo mode added:
   - `DOTNET_ENVIRONMENT=Demo` for both the Migrator and the API, and `Proxy__Trusted`
   - a probe that keeps visitors away until the Migrator is done
   - passwords and a setup code made for each deployment, kept as Container Apps secrets, never in a file
     or a log
2. **Deploying from GitHub.** Started by hand, from `main` only, after an approval. GitHub signs in to Azure
   with a short-lived token, so no Azure password is stored, and its identity can reach this resource group
   only. The run also brings PostgreSQL's image, because Azure's own copying was refused by two public sources,
   which limit anonymous downloads:
   - by the pinned digest, for the one platform Azure runs, and checked against that digest on arrival
   - before the run signs in to Azure, and with a few retries. If it still fails, the live demo is untouched
   - at every deployment, because only a run that has signed in can see what the registry holds. What is already
     there is not sent again.

   The template becomes two files. `demo.bicep` hands out permissions, so the owner deploys it, once. `app.bicep` is
   the app alone, and GitHub deploys it with a role that cannot delete anything, read a secret or grant a permission.
3. **Stopping and expiring.** The spike's shut-off, moved into the template, and an expiry date, 90 days
   ahead, after which Azure deletes the demo unless it is renewed. Then the runbook: deploy, renew, stop, start and delete.

   How they are built:
   - **The alert that stops the app is deployed with the app**, so there is never one without the other.
   - **The expiry is a date on the resource group.** A workflow in Azure reads it once a day and deletes the group when
     it has passed. From a week before, it sends an email each day.
   - **A shut-off or an expiry that fails sends an email.** A workflow that stops running altogether does not.

**Before the second one, a pull request of its own updates PostgreSQL.** The pinned 18.3 is from May 2026, and 18.7
is current. [The releases between them](https://www.postgresql.org/support/security/18/) fix many security problems,
several of which let a database user run code on the server. It covers the local copy, the tests and the demo:

- Move to 18.7 by digest, then run the integration tests with the backup and restore drills, and the browser tests.
  A backup made on 18.3 must restore on 18.7.
- Make a newer release visible. Dependabot does not read a version held in C#, so the image goes in a file that it
  does read, and a test keeps the two the same.

The link goes in the README last, with a note that the first visit takes about half a minute. Held back on 2026-12-31
until there was more to show, and added on 2027-01-01, with a domain name of its own.

Decided:

- **The demo lasts 90 days**, and one command renews it for another 90.
- **The image registry stays private**, in Azure, at about $5 a month.

**Not in this slice:** a domain name of its own, a waiting page during a cold start, and more than one demo.

## Cost

From Azure's public price list for East US, 2026-12-28. The app is 1 vCPU and 2 GiB, about $0.11 for each
hour it runs. The month's free allowance covers about the first 50 hours, if nothing else in the subscription uses it.

| | A month |
|---|---|
| Nobody visits: the registry only | $5 |
| Just under the shut-off's limit, 6 hours a day | about $20 |
| Awake all month, if every control failed | about $80 |

Network traffic and the alert rule are extra, and expected to be small.

## Done when

- [x] An empty resource group becomes a working demo from the repository's files alone, twice.
- [x] A visitor can use it without an account, from a phone and from a computer.
- [x] Visitors on two networks get separate limits.
- [x] After it stops, the next visit finds the original events.
- [x] A deployment from GitHub works, and one from another branch is refused. *A fork was not tried. It has neither the
      approval's environment nor its three secrets.*
- [x] The shut-off stops it, and the expiry deletes a test copy. Both are seen happening.
- [ ] PostgreSQL is a current release, and a newer one opens a pull request by itself.
- [x] An empty registry gets PostgreSQL's image from the deployment.
- [x] The public exposure and the spending controls have had a focused review.
- [x] The resources created match a written list, and the runbook has been followed once from start to end.

## Risks

- **Slice 02 may reject Container Apps.** Then the first and third pull requests change completely, so they
  start only after its decision.
- **The images have only been built on one machine.** Aspire builds them during a local deployment. Building
  the same ones in GitHub Actions, with the page inside the API's image, is the first thing to try.
- **Background traffic could keep it awake**, using the allowance and reaching the shut-off. A stopped demo is
  a dead link until somebody starts it. Slice 02 measures a day of this, but at an address nobody has
  published. Measure again once the link is public.
- **Visitors can write anything**, and the next visitor may be an employer. The text goes when the demo stops,
  but steady traffic would delay that. The runbook needs a quick way to restart it.
- **An expiry that stops halfway.** The workflow that deletes the group is deleted with it, so it cannot try again. The
  runbook says to check.
- **An expiry that fails silently.** Azure should run it and not GitHub, which turns off scheduled workflows
  in a public repository after 60 days without activity.
- **The template comes next.** Names belong in one place, so that the template can change them.

## Findings

### The template, 2026-12-30

Deployed twice from nothing, in a resource group of its own that was deleted after each try. It held PostgreSQL 18.3,
because the update came later.

- **It worked both times without a change to it.** A visitor came in without an account, found the sample events and
  changed one, and a second visitor saw the change.
- **The first answer came 35 and 37 seconds after the second deployment finished.** From an empty group to a working
  demo took under five minutes.
- **It reset itself.** Left alone it stopped within about 10 minutes, and the next visit, after 53 seconds, found the
  original events.
- **It makes four resources and a budget**: the registry, the identity that reads it, the hosting environment and the
  app. Nothing else was in the group.
- **Azure could not copy PostgreSQL's image from a public source.** Docker Hub and Amazon's mirror both answered that too
  many had been asked for.
- **Deleting is slow.** The first group took 27 minutes, nearly all for the hosting environment.

### The first deployment from GitHub, 2026-12-30

- **It worked the first time**, in two and a half minutes, with the short list of permissions. Fetching PostgreSQL's
  image took three seconds.
- **It was used from a phone and from a computer** without an account.
- **Two networks have separate limits.** While a computer used up the sign-in limit, a phone on mobile data came in, and
  the same phone on the computer's network was refused.

### Stopping and expiring, 2026-12-30

Tried on a copy in a resource group of its own.

- **The shut-off works.** With the limit lowered, Azure stopped the demo after about two minutes and sent the email.
  A visit did not wake it.
- **The expiry deletes nothing by mistake.** With 90 days left it did nothing. With three days left, no date, or a date that
  is not one, the run failed and deleted nothing. A failed run raises the alert.
- **The expiry deletes when the date has passed.** Azure accepted it within two seconds. The permission to delete the group
  was enough, without one for each kind of thing in it. The group was gone after about 25 minutes.
- **Deploying `demo.bicep` again would have failed from the next month on.** Azure refuses a new start date for a budget. The
  first one is now kept as a tag on the group, and a deployment after a change of month worked.

### The review of exposure and spending, 2026-12-30

- **Running time is the main limit on the cost**, and only one copy can run. The budget is slower, because Azure's cost
  figures arrive hours late.
- **Between a stop and the "Resolved" email, only the budget guards a demo that was started again.** That could cost about
  $2.60 a day.
- **Network traffic has no limit of its own.** It ends when the running time does.
- **The shut-off can only stop the app, and the expiry can only delete its own group.** GitHub's identity can do neither, but
  it can change the alert, so the approval before a deployment guards the shut-off too.
- **The email address is in Azure only**, not in the repository or in what the deployment prints.
- **Changed after the review:** the runbook now says to check that an expired demo is gone.
- **GitHub's identity can deploy the alert.** The next deployment put it in the live demo, with the short list of
  permissions.

### Following the runbook, 2026-12-31

The live demo was deleted and made again by the runbook, from start to end.

- **It took 35 minutes**, and 25 of them were Azure deleting the old one. Creating what the demo stands on took just over two
  minutes, and the deployment three.
- **The twelve resources, the budget and the three roles match the runbook's list**, and nothing else is in the group.
- **The address changed.** Every link that somebody saved or shared stopped working.
- **Azure did not ask for the email code again.** That step was last followed on the spike.
- **GitHub refused a deployment from another branch** before its first step.

### A domain name of its own, 2027-01-01

- **One deployment from GitHub gave the demo its name and its certificate**, at the first try, with the short list of permissions.
  The two DNS records were there before it. Azure took just over five minutes.
- **The name works as the only address.** Azure's own name for the demo is refused, and plain HTTP is sent on to HTTPS.
- **The certificate lasts six months**, and Azure should renew it. That has not been seen yet.
- **The demo sends no email.** Whether an app in Azure can reach a mail server is still to be tried.
