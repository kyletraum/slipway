# Slice 06: people

**Status:** in progress. Sending email, addresses, passkeys, the way back in and joining by invitation are built.
Open sign-up comes next.

## Outcome

An app can have more than one person in it, and more than one admin. Everybody with an account has confirmed that an email
address is theirs, so the admins know who uses the app. Somebody who loses a device gets back in without help.

It comes before the template because it changes sign-in and the tables under it, which are hard to change in an app
already generated.

## Demo

As the admin, invite somebody by email. Open the link on a phone, join as a member, and add a second address. Then pretend
the phone is lost: on a laptop, ask for a way back in, follow the emailed link, and make a new passkey. Every address of
that person is told. Last, remove the member, and see the laptop signed out within a minute.

## Why there is no password to reset

People sign in with a passkey, which the phone or laptop keeps and which no fake site can collect. Most are copied
between a person's devices by Apple, Google or a password manager. **What can be lost is every copy of it**, so the thing
to build is a way back in, and email is how.

## Scope

Six pull requests, in this order:

1. **Sending email.** One small interface, with a provider chosen by a setting. Under `aspire run` a local mailbox catches
   everything, and nothing leaves the machine.
2. **Addresses.** A person has one or more, each confirmed by a link sent to it. One is the main one, for account messages.
   They are kept in a table of their own, because Identity has room for one.
3. **Passkeys and the way back in.** A person adds, names and removes passkeys. Somebody with none left asks for a link at
   a confirmed address, and makes a new one.
4. **Joining.** The admin invites an address. The link works once, expires, and confirms the address too. Open sign-up, the
   setting for an app that anybody may join, is a pull request of its own, because a public form that sends email needs a
   daily limit first.
5. **Managing people.** An admin sees who has access, at which address, and when each last signed in. An admin ends one
   person's sessions, removes a person, cancels an invitation, and makes a member an admin or an admin a member.
6. **The demo's way in.** Anybody may look. Changing something asks for an address, and confirming it lets them.

**Account messages**, sent to every confirmed address: a passkey or an address was added or removed, a way back in was used.
They cannot be turned off. An app's own messages, such as reminders, can, and are not in this slice.

### Confirming an address

1. Somebody types an address, or an admin invites one.
2. The app sends it a link that works once and expires within an hour. An invitation lasts for days.
3. The link opens a page with a button. Only pressing the button confirms, because mail filters open links by themselves.
4. Until then the address is marked as unconfirmed. It gets no other message, cannot be used to get back in, and gives
   nobody an account.

**No account exists without a confirmed address**, except in an app for one person that sends no email.

**Not in this slice:** passwords, signing in by email alone, signing in with Google or Apple, and
newsletters.

## Decided

2026-12-31:

- **Everybody can get back in by email**, admins included.
- **Every address is confirmed before it counts.**
- **There can be several admins.** Any of them can add or remove another. The last one cannot be removed or made a member,
  and every admin is told when the admins change.

- **A demo is open to look at, and asks for a confirmed address before anything can be changed.** Asking at the door would
  turn some employers away, and asking nothing would tell us nothing. When it is built, a new decision record replaces
  [decision 5](../decisions/0005-demo-visitors.md), which lets anybody change things without a name.

- **Six months, then deleted:** the addresses of demo visitors, with the emails about them, and the names and network
  addresses in the audit log.

- **A person's name in the app is still their user name.** Addresses can then change without losing who they are, and
  other members never see them.
- **Adding or removing a passkey or an address asks for a passkey first.** Otherwise a stolen session could give itself a
  way back in.
- **The way back in ends every session** and leaves the other passkeys for the person to remove.
- **When an admin gets back in by email, every other admin is told.** An app that holds sensitive data can turn this off for
  admins, and use the host command instead.
- **`reset-owner` stays as the last resort**, for when no admin can get in. It removes them all today, and must say so before
  it does.
- **A real app is by invitation.** One that anybody may join is a setting, off by default, and still confirms addresses.
- **An app for one person runs without email**, as today. Inviting needs it.
- **An address belongs to one person at a time**, once confirmed. An unconfirmed one reserves nothing.
- **Only a hash of a link is stored**, and its secret goes after the `#`, which a browser does not send to a server.

### What six months means

- **The audit log refuses every deletion today**, on purpose. Only entries older than six months may go, removed by something
  other than the API, whose login still cannot delete any. How becomes a decision record.
- **Backups hold older copies.** Old entries are removed again after a restore, and the runbook says to delete backups older
  than six months.
- **The emails to the owner are outside the app.** The owner's mailbox needs a rule that deletes them.
- **When somebody last signed in is kept with the person**, not worked out from the log.

### What that means for a demo

- **A demo forgets its people when it stops**, so the app emails the owner when somebody confirms.
- **The link signs the visitor in**, without a passkey, which would outlive the account it belongs to.
- **The page says why it asks**, who sees the address, and that it is kept for six months.
- **A public form that sends email will be abused** to bother strangers. It needs strict limits for each address and
  each visitor, and a daily cap.
- **It needs a domain name to send from**, which is still to be chosen. Until then this part can be built and tried with the
  local mailbox, and a hosted demo stays as it is.

## Cost

Building it costs nothing, with the local mailbox. A real app needs a provider and a **domain name** to send from, which it
also needs for passkeys that outlive a change of host. The first real app chooses the provider. For a small app, expect
little or nothing a month beyond the domain.

## Done when

- [ ] An address does nothing until it is confirmed, and a test tries each thing it must not do. The last confirmed one cannot
      be removed.
- [ ] Opening a link without pressing the button confirms nothing.
- [ ] Two admins who remove each other at the same moment leave one admin.
- [ ] Asking for a way back in gives the same answer, in about the same time, whether or not the address is known.
- [ ] In a demo, a visitor without a confirmed address can read and is refused every change, by the page and by the API.
- [ ] The owner is told when a demo visitor confirms an address.
- [ ] Asking repeatedly does not flood a mailbox.
- [ ] A link works once. A used, expired or canceled one is refused, and two people who open one together cannot both use it.
- [ ] A person with two passkeys signs in with either.
- [ ] Every confirmed address is told of each change listed above.
- [ ] A member is refused every admin function, and the test that lists each endpoint's roles covers the new ones.
- [ ] A removed person is refused within a minute, on every device, and their addresses are deleted.
- [ ] An audit entry older than six months is deleted, also after an old backup is restored. A newer one cannot be, and the
      API's login can delete neither.
- [ ] No email address appears in a log.
- [ ] When the provider is down, the page says so and nothing is half done.
- [ ] An owner from before this slice still signs in after the upgrade, and a backup from before it restores.
- [ ] The threat model includes links, addresses and passkeys. Each pull request has had a focused review.
- [ ] It works on a real phone and a laptop.

## Risks

- **Whoever controls the mailbox can take the account.** That is the price of a way back in without the admin. The
  messages to every address make it visible. **An admin's mailbox is now a key to the whole app**, so it needs a strong
  sign-in of its own.
- **Addresses are personal data.** From here on an app can hold other people's data, so the
  [review](05-security.md) that goes with it applies before a real launch.
- **Mail filters open links.** Following a link must only show a page, and a button does the work.
- **An invitation can be used to annoy strangers.** Only an admin invites, with a limit on how many.
- **Messages that land in spam** look like a broken app. Test with the real provider before a launch.
- **A phone cannot reach `localhost`.** The phone check needs a hosted copy, so it needs approval and a cost first.
