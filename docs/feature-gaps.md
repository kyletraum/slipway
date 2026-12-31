# What the platform does not do yet

**Status:** a working list, 2026-12-31. The first section is agreed, and planned as slices [06](slices/06-people.md),
[07](slices/07-sample-feature.md) and [08](slices/08-running-it-well.md). The rest is not.

**The aim:** a new app starts with sign-in, security, laptop and phone access, containers and a way to grow already
solved, so that the work goes into what the app is for.

It compares the platform with what its [three audiences](brief.md) need. The [security slice](slices/05-security.md)
has its own plan, so its work is not repeated here.

**One question sets the order: can it be added to an app later?** A template fix does not reach a project already
generated. Whatever changes the platform's tables, sign-in or the code people copy costs least before the template.
Whatever stands on its own can wait for an app that needs it.

## Before the template

| Gap | Today | Smallest useful version | Size |
|---|---|---|---|
| **A second passkey** | Only enrollment makes a passkey, so each person has one. An owner who loses it needs `reset-owner`, on the host | The signed-in person adds, names and removes passkeys, but never the last one | Small |
| **Email** | The app cannot send any, and knows nobody's address | One or more confirmed addresses for each person, used for account messages and for getting back in after losing every passkey | Large |
| **Members can join** | The member role exists and is tested, and nobody can get it | An admin invites an address, with a link that works once and expires | Medium |
| **Managing people** | No list of users. `revoke-sessions` signs out everybody or nobody | An admin sees who has access, removes a person, and ends one person's sessions | Medium |
| **An example of shared data** | An event does not record who added it, cannot be deleted, and the last of two edits silently wins | The sample feature shows all three, because it is the code people copy | Medium |
| **More than one page** | One page, with no addresses inside it, and nothing to read without signing in | A router, a public page and a signed-in page | Medium |
| **Lists that grow** | The page shows the latest 100 events, with no way to reach the rest | Paging in the sample feature | Small |
| **At home on a phone** | It opens in a phone's browser. It cannot be installed properly, and no test uses a phone's screen | A manifest, icons, and tests at a phone's size | Small |
| **Knowing what went wrong** | A deployed app sends its logs, traces and metrics nowhere. A page error stays in the visitor's browser, and an error has no reference to quote | A reference on each error, page errors reported, a few counts, and nothing personal in any of it | Medium |
| **Measuring speed** | A developer's dashboard times one request at a time. Nothing measures load, the slowest queries or the page, and nothing notices when a change makes them worse | One command that measures the API, the database and the page, and checks that count queries and page weight | Medium |
| **A health check that checks** | `/api/v1/system/health` answers "ok" without asking the database | A second check that does. The hosted demo borrows the sign-in page's request for this | Small |

## With the first app that holds other people's data

The [brief](brief.md) puts offsite backups here. Invitations, recovery and email used to be here too, and moved to the list
above.

- **Hosting that keeps its data.** [Decision 6](decisions/0006-container-apps.md) covers demos only. This needs a
  database that persists, an address of its own and a way to update without losing anything. It is the largest gap, and
  it needs a cost estimate and a decision.
- **Backups that run by themselves**, leave the machine, and raise an alert when one fails. Today a person runs them.
- **Being told that it is broken.** [Slice 08](slices/08-running-it-well.md) makes the app ready to report. This chooses the
  service it reports to, how long that keeps the data, and two alerts to start with: the app is down, and errors are
  climbing. Compare the costs first. Speed as real people meet it goes the same way: the slowest endpoints and queries, and
  how long pages take on their devices. Today Azure's alerts cover a demo's cost and lifetime only.
- **A provider for email, and a domain to send from.** The platform sends through whichever the app chooses.
- **Personal data.** Finding, exporting and deleting what is held about one person. The audit log keeps user names and
  addresses, and refuses every deletion. [Slice 06](slices/06-people.md) limits that to six months, because it changes a
  table that every app will have. Finding and exporting are still open.

## When an app asks for it

- Files and pictures
- Work in the background or on a schedule, such as reminders
- Search
- Notifications
- Import and export, such as a calendar file for events
- Tests of the page's own logic. Today the browser tests are its only tests, and they run only on a developer's machine
- Other languages
- Bringing a platform fix to an app already generated, which the brief leaves for a second project to show

## On a phone

**Suggestion: make the web app installable first. Add an Expo app only when an app needs a store or a native feature.**

| Option | What it reuses | What stands in the way |
|---|---|---|
| **Installable web app** | All of `web` | People add it to an iPhone's Home Screen by hand |
| **Expo (React Native)** | The generated API types and the way data is fetched. Screens are rewritten | Sign-in work, below. [Its cloud](https://expo.dev/pricing) builds for an iPhone without a Mac |
| **Capacitor** | Most of `web` | The page inside it has another origin, which our cookies and cross-site rule refuse. Apple may turn away [a wrapped website](https://developer.apple.com/app-store/review/guidelines/) |
| **.NET MAUI** | C#, but no screens | [Passkeys](https://learn.microsoft.com/dotnet/maui/platform-integration/communication/passkeys) need .NET 11, and [an iPhone build](https://learn.microsoft.com/dotnet/maui/ios/pair-to-mac) needs a Mac |
| **Flutter, or Swift and Kotlin** | Nothing | New languages for the kit |

The installable version needs a manifest, icons, a check of the layout on a phone, and a message while a sleeping demo
starts. It needs no change to sign-in. Working offline is not included.

Any native app also needs:

- **Its origin accepted.** Android signs a passkey with `android:apk-key-hash:…` and not a web address.
  `Auth:AllowedOrigins` looks able to hold that. Untested.
- **A decision between cookies and tokens.** Microsoft advises against cookies for native calls. A token would be a
  credential in a response, which the platform does not allow today.
- **An address that stays the same and always answers.** Apple and Android read a file there before a passkey works. A
  demo sleeps, and gets a new address each time it is made again.
- **Members**, or only the owner could use it with an account of their own.
- **The stores.** Google asks a new personal account for
  [12 testers over 14 days, in its Play Console help](https://support.google.com/googleplay/android-developer/).

So a spike comes first: one passkey sign-in and one event added, on a real iPhone and a real Android phone. **None of
this has been tried**; it comes from reading the code and the vendors' pages.

## Containers and growth

**Containers are mostly solved.** The API, the Migrator and the database run as pinned images with memory limits, on one
machine or on Azure, and every pull request builds and tries them. The security slice tightens them.

An app moves up a step when it has a reason to, and not before:

| Step | For | Where it stands |
|---|---|---|
| 1. One machine, Docker Compose | Personal apps | Works |
| 2. One copy on Azure Container Apps | Demos | Works, and forgets its data on purpose |
| 3. The same, with a database that persists | The first app with other people's data | Not designed |
| 4. Several copies | More people than one copy serves, or updates without a pause | The table below |
| 5. Kubernetes | Several apps on one cluster, or a host that requires it | Not tried |

[Slice 08](slices/08-running-it-well.md) measures how far one copy goes. A second copy, on any host, needs:

| What | Why |
|---|---|
| Limits that are shared | Sign-in and visitor limits are counted in each copy's memory, so two copies allow twice as much |
| Sign-in keys that are shared | They are files on a volume. Two copies on different machines would refuse each other's sessions |
| A cap on database connections | None is set for each copy, and PostgreSQL has a limit for all of them |
| Migrations the old version survives | While an update rolls out, old code runs against the new tables |

### Kubernetes

**Suggestion: use Aspire's own support, and not Aspirate.** Aspire [makes a Helm chart](https://aspire.dev/deployment/kubernetes/clusters/)
from the app model and installs it on an existing cluster. Its package,
[Aspire.Hosting.Kubernetes](https://www.nuget.org/packages/Aspire.Hosting.Kubernetes), left preview with version 17, which this
repository uses. [Aspirate](https://github.com/prom3theu5/aspirational-manifests) did the same job earlier, but its last
release, 9.1.0, was in March 2025, and its last change a month later. So Kubernetes would not mean leaving Aspire.

**Aspire does not replace Kubernetes**, and [says so](https://aspire.dev/get-started/faq/). It describes the app, runs it on a
developer's machine, and writes the files another host uses. That host keeps it running: Compose, Container Apps or
Kubernetes. Container Apps already restarts, updates and scales an app without a cluster to look after, so most apps should
stop at step 4.

What is tied to one host today, and would need an answer:

- **The app model's deployment settings are for Compose:** health checks, memory limits, restarts, and the loopback address.
- **The Migrator runs once, then the API starts.** Azure already needed a workaround, because it restarts whatever exits.
  Kubernetes has jobs for this, but Aspire's pages do not say whether it makes one.
- **Backup and restore are Compose commands.**
- **The database.** A managed one is safer than running PostgreSQL in the cluster.
- **Secrets, a certificate and an address**, which a cluster does not supply by itself.

**Rules that keep the way open, from now on:**

- A feature keeps nothing in memory, or on disk, that must outlive a request.
- Settings come from the environment. Code never asks which host it runs on.
- The same image runs everywhere.
- What only one host needs stays in `src/AppHost` or `deploy`.

**A spike in [slice 08](slices/08-running-it-well.md) settles the rest, for nothing:** publish the sample app to a cluster on
a developer's machine, sign in, and list what breaks. It comes then because every app gets a copy of the app model.

## Licenses

**Slipway stays under the [MIT license](../LICENSE).** It is a toolkit and an example of work, not a product for sale, and anybody
may copy it.

For the template, suggested and not agreed:

- **It asks which license a new app gets, and gives none unless told.** Otherwise a private app, or a society's, would carry
  a note that lets anybody take it.
- **A shipped app includes the notices of the code it uses.** Most of those licenses ask for that. A check lists every
  package's license, and fails on one that nobody has looked at. The .NET packages have not been checked yet.

## To do outside the code

- [ ] **Choose and buy a domain name.** Email needs one to send from, and passkeys belong to an address, so changing it later
      means everybody makes a new one. To compare: the yearly price at renewal and not only the first year, privacy of the
      owner's details, who manages its DNS, and one domain for all the apps (`events.example.com`) or one each. Needed
      before a hosted app sends email. Building does not wait for it.

## Order

1. The [security slice](slices/05-security.md), under way.
2. [People](slices/06-people.md).
3. [A sample feature worth copying](slices/07-sample-feature.md), with the installable web app.
4. [Running it well](slices/08-running-it-well.md): errors, health, speed, and the Kubernetes spike on a local cluster.
5. The template.
6. Hosting that keeps its data, with the first real app.
