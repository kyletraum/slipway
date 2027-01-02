# Slice 03: environments, roles and demo mode

**Status:** finished.

## Outcome

The app knows whether it is local, a demo or in production, and who may do what. A visitor can open a
demo and use it without an account.

## Demo

Start the app as a demo, press "Explore the demo", and change one of the generated events. Ask for the
list of recent sign-ins, which is the admin's, and be refused. Then ask a production copy for sample data,
and see it refuse to start.

## Scope

Three pull requests, in this order:

1. **Environments.** Local, demo and production, with generated events for the first two.
2. **Roles.** Visitor, member and admin. Today there is one owner, and any session may do everything.
3. **Demo mode.** "Explore the demo" signs a visitor in without an account, in a demo only.

Decided:

- **The person who enrolls with the setup code is the admin.** An owner who already exists becomes one.
- **Members exist and are tested, but nobody can join as one yet.** Joining arrives with invitations,
  which [the brief](../brief.md) leaves out of v1.
- **Visitors share one set of data.** They can change it, and cannot reach an admin function.
- **The demo's own reset is the host's job.** On Azure Container Apps, stopping the app
  [clears the data](02-azure-spike.md), so a demo only has to add its events when it starts. The virtual
  machine fallback would need a reset of its own, and gets one only if it is chosen.

## Done when

- [x] Production refuses to add or reset sample data, and so does a copy whose environment is missing
      or misspelled. A test proves each.
- [x] A new demo starts with sample events, and starting it again leaves visitors' changes alone.
- [x] A reset removes the app's data only: the owner, passkeys and audit log stay.
- [x] Every endpoint names the roles it accepts, and a test holds the list.
- [x] An existing owner is the admin after the upgrade, with the same passkey.
- [x] A visitor can change events, is refused everything else, and can enter only a demo.
- [x] Roles and demo mode have each had a focused review.

## Risks

- **Sample data in a real database.** Only named environments may have it. Anything else counts as
  production.
- **The upgrade could lock out an existing owner.** Test it on a database made by the version before.
- **An open door in production.** The visitor's sign-in must not exist outside a demo, rather than
  being hidden there.
- **Visitors can write anything**, and other visitors see it. Text is already shown as text and limited
  in length, and [decision 5](../decisions/0005-demo-visitors.md) limits how much they can add. Later,
  [a confirmed address](../decisions/0012-demo-guests.md) came first.

## Finish

**Shipped:** everything under "Done when", in three pull requests, and one thing the plan did not name: a
list of recent sign-ins for the admin. Nothing was the admin's alone until then, so there was nothing to
refuse anybody. Decisions [3](../decisions/0003-environments.md), [4](../decisions/0004-roles.md) and
[5](../decisions/0005-demo-visitors.md) have the reasons and limits.

**Surprises:**

- Under `aspire run` the Migrator was never told its environment, so it took itself for production and
  refused sample data. Only a browser test that started the whole stack showed it.
- The generated migration gave existing users no valid role, which would have locked an owner out.
- The reviews found what the tests had not: a visitor's session that outlived the demo, a full demo that
  hid its own sample events, and a command to end all sessions that could stop part way.

**Owed:**

- **With the first online demo:** none has run in Azure yet. It must name the environment for both the
  Migrator and the API, and set `Proxy__Trusted`.
- **Before the next deploy over data worth keeping:** a backup. The upgrade to roles was tested on throwaway
  databases, and not with `aspire deploy` over an existing one.
- **With invitations:** after `reset-owner`, the page offers only set-up until a new admin enrolls, so a
  member cannot sign in meanwhile. [Decision 11](../decisions/0011-joining-by-invitation.md) accepts that.

**Next:** continue, with [the first live demo](04-first-live-demo.md).
