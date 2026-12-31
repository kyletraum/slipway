# Slice 08: running it well

**Status:** draft. It starts after [slice 07](07-sample-feature.md).

## Outcome

Whoever runs an app can find out what went wrong, whether it is up and how fast it is. We know what it would take to move
one to Kubernetes.

It comes before the template because every app gets a copy of this code and of the app model.

## Demo

Break the sample app on purpose. Quote the reference on the page, and find the trace and the log lines behind it. Stop the
database, and see the health check fail. Run the speed command, and read what it says. Then open the app on a Kubernetes
cluster on the same laptop, and sign in.

## Scope

Three pull requests and a spike, in this order. Each is useful without the ones after it:

1. **Knowing what went wrong.** On a developer's machine the Aspire dashboard shows logs, traces and metrics. Deployed, an
   app keeps almost none of it. This makes the app ready to report to any service that takes OpenTelemetry:
   - an error shows a reference, which finds its trace and its log lines
   - an error in the page reaches the server, with limits on how many and how long
   - counts of failed sign-ins, refused requests, emails that were not sent, and reminders sent and missed
   - no email address, secret or typed text in any of it
2. **A health check that asks the database**, for whichever host runs the app.
3. **Measuring speed.** One command fills a throwaway copy with far more events than the page shows, puts it under load, and
   writes down:
   - **API:** how long each endpoint takes, for a typical request and for the slowest in twenty, and how many people one copy
     serves within its memory limit
   - **Database:** how many queries each request makes, and which queries take the most time
   - **Page:** how much a first visit downloads, how soon it shows its content, and how fast it answers a press, on a
     simulated slow phone

   **How to measure is the platform's, and the targets are each app's**, because they depend on what it does and where it
   runs. The sample sets some as an example.
4. **The Kubernetes spike.** Publish the sample app with Aspire's own support to a cluster on a developer's machine, use it,
   and list what breaks. [The list of gaps](../feature-gaps.md#kubernetes) says what to look at. It ends in an answer and a
   decision record, not in support for Kubernetes.

**Not in this slice:** where the reports are sent, how long they are kept and what raises an alert. That has a cost, and is
[chosen with the first real app](../feature-gaps.md#with-the-first-app-that-holds-other-peoples-data). Neither is running
several copies.

## Cost

Nothing. All of it runs on a developer's machine.

## Done when

- [ ] The reference on an error leads to its trace and its log lines, for an error in the API and one in the page.
- [ ] A deployed copy on a developer's machine sends its logs, traces and counts to a collector, by settings alone.
- [ ] A test puts an email address and a secret through every form, and finds neither in what is sent.
- [ ] The app works as before when the collector is down, or none is set.
- [ ] The health check fails when the database is down, and passes again when it is back.
- [ ] One command measures the API, the database and the page, and two runs on one machine agree closely enough to compare.
- [ ] The number of people one copy serves is written down, with how it was measured and on what machine.
- [ ] A pull request that adds a query for each row of a list fails a check, and so does one that makes the page much
      heavier. Both were tried.
- [ ] A person signed in and added an event on a local cluster, or the reason that they could not is written down.
- [ ] What must change for Kubernetes is listed, with what is worth changing before the template.

## Risks

- **Reports can carry personal data** without anybody meaning it: an error message, an address in a link, the text of a
  database command. The test above has to look at everything that is sent.
- **Anybody can send a false page error.** They are limited, kept apart from the app's own, and never trusted.
- **A health check that asks the database can restart a healthy app** while the database is busy. It should decide whether
  the app receives visitors, not whether it is restarted.
- **Timings differ from one machine to the next**, and most of all on GitHub's shared ones. So only counts and sizes can
  block a merge: queries for each request, and the weight of the page. Timings are compared on one machine.
- **A fast laptop says little about a small host.** The first real app measures again where it will run. A sleeping demo's
  first answer is the host's time, and is counted apart.
- **The spike could grow into a project.** Stop when the list is written.
