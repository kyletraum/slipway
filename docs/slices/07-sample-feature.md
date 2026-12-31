# Slice 07: a sample feature worth copying

**Status:** draft. It starts after [slice 06](06-people.md).

## Outcome

The events feature shows how to do what most apps need, on a laptop and on a phone. Whoever adds a feature copies it, so
what it leaves out is left out of every app.

## Demo

On a phone, add the app to the Home Screen and open it from there. Read the public page without signing in, then sign in
and add an event. Change it on the laptop while the phone still has the old version open, save on the phone, and be told
that somebody changed it. Then delete it.

## Scope

Nine pull requests, in this order. Each is useful without the ones after it:

1. **Shared data.** An event records who added it. It can be deleted. A save based on an old version is refused, and what
   was typed is kept. Members change their own events, and the admin changes any.
2. **Pages.** Each has an address, so links and the Back button work. One is public. The list has pages of its own, and
   the browser tests cover it at the size of a phone.
3. **On the Home Screen.** A manifest, icons, and a message while a sleeping app starts. Nothing works offline.
4. **Finding events.** Search, and a choice of coming or past.
5. **"I'm coming."** A member says so, or changes their mind. An event can have a limit on places, and two people who want
   the last one cannot both get it. An event can be added to a calendar, if that stays small.
6. **Reminders by email**, the day before, to those who are coming. It shows work on a schedule, and a message that a person
   can turn off.
7. **Knowing what went wrong.** On a developer's machine the Aspire dashboard shows logs, traces and metrics. Deployed, an
   app keeps almost none of it. This makes the app ready to report to any service that takes OpenTelemetry:
   - an error shows a reference, which finds its trace and its log lines
   - an error in the page reaches the server, with limits on how many and how long
   - counts of failed sign-ins, refused requests, emails that were not sent, and reminders sent and missed
   - no email address, secret or typed text in any of it
8. **Ready to run anywhere.** A health check that asks the database. Nothing here may depend on
   [the host, or on there being one copy](../feature-gaps.md#containers-and-growth).
9. **Measuring speed.** One command fills a throwaway copy with far more events than the page shows, puts it under load, and
   writes down:
   - **API:** how long each endpoint takes, for a typical request and for the slowest in twenty, and how many people one copy
     serves within its memory limit
   - **Database:** how many queries each request makes, and which queries take the most time
   - **Page:** how much a first visit downloads, how soon it shows its content, and how fast it answers a press, on a
     simulated slow phone

   **How to measure is the platform's, and the targets are each app's**, because they depend on what it does and where it
   runs. The sample sets some as an example.

**Not in this slice:** pictures and other uploads, which wait for an app that needs them, notifications on a phone,
working offline, and apps for the stores. Where the reports are sent, how long they are kept and what raises an alert is
[chosen with the first real app](../feature-gaps.md#with-the-first-app-that-holds-other-peoples-data), because it has a cost.

## To settle first

- **What happens to a removed person's events?** Proposed: they stay, without a name.
- **Do demo visitors delete?** Proposed: only what they added. Otherwise one visitor could empty the demo for the others.
- **What does the public page show?** Proposed: coming events, without who added them, and off unless an app turns it on.

## Done when

- [ ] A member cannot change or delete another's event, by the page or by calling the API directly.
- [ ] Of two edits made from the same version, the second is refused and loses nothing that was typed.
- [ ] Every event can be reached, however many there are.
- [ ] Two people who ask for the last place at the same moment do not both get it.
- [ ] A reminder goes out once, even if the app restarts while sending, and never to somebody who turned it off.
- [ ] The public page shows only what it is meant to, and a test holds the list of its fields.
- [ ] Every page works on a phone's screen without scrolling sideways, and passes the accessibility check.
- [ ] It opens from the Home Screen of a real iPhone and a real Android phone, and a passkey works there.
- [ ] The health check fails when the database is down.
- [ ] The reference on an error leads to its trace and its log lines, for an error in the API and one in the page.
- [ ] A deployed copy on a developer's machine sends its logs, traces and counts to a collector, by settings alone.
- [ ] A test puts an email address and a secret through every form, and finds neither in what is sent.
- [ ] The app works as before when the collector is down, or none is set.
- [ ] The number of people one copy serves is written down, with how it was measured and on what machine.
- [ ] One command measures the API, the database and the page, and two runs on one machine agree closely enough to compare.
- [ ] A pull request that adds a query for each row of a list fails a check, and so does one that makes the page much
      heavier. Both were tried.
- [ ] The README's steps for adding a feature match what this one now does.

## Risks

- **The sample grows too big to copy.** Each addition must be something most apps need. Anything else goes on
  [the list](../feature-gaps.md).
- **A sleeping app sends no reminders.** A demo stops when nobody visits, so reminders need a host that stays awake or wakes
  on a schedule. The sample shows them working locally.
- **Reports can carry personal data** without anybody meaning it: an error message, an address in a link, the text of a
  database command. The test above has to look at everything that is sent.
- **Anybody can send a false page error.** They are limited, kept apart from the app's own, and never trusted.
- **Timings differ from one machine to the next**, and most of all on GitHub's shared ones. So only counts and sizes can
  block a merge: queries for each request, and the weight of the page. Timings are compared on one machine.
- **A fast laptop says little about a small host.** The first real app measures again where it will run. A sleeping demo's
  first answer is the host's time, and is counted apart.
- **A public page can leak.** It gets a response type of its own, not the signed-in one with fields left out.
- **A health check that asks the database can restart a healthy app** while the database is busy. It should decide whether
  the app receives visitors, not whether it is restarted.
