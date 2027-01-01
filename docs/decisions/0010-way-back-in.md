# 10. A lost passkey is replaced through an emailed link

2026-12-31

**Decision.** Somebody who has lost every passkey asks for a link at an address they confirmed. The link works once, for an
hour. It lets them make a new passkey, signs them in, and ends every other session. Their other passkeys stay, for them to
remove.

**Reason.** Without a password there is nothing to reset, and an admin who is asked for help cannot tell who is asking. A
confirmed address is the one other thing that the app knows to be theirs.

**The price: whoever reads the mailbox can take the account.** So it does not happen quietly. Every confirmed address is told, and
when it is an admin, every other admin is told too. An app that holds sensitive data can close this way for admins, with
`WayBackIn:Admins` set to `false` in `src/Api/appsettings.json`. What is left for them is `reset-owner`, on the server.

**Asking tells a stranger nothing.** The app gives everybody the same answer before it has looked the address up. The
lookup and the email happen afterward, out of sight. So the page cannot say that an email failed, or that an address
is unknown, and says what to do when nothing arrives instead.

**A limit of its own.** One address gets at most three of these links an hour. They do not count toward the limit on other emails,
because then anybody could use it up and keep the owner out. The limit lasts no longer than a link does. When it is
reached, the newest link in the mailbox still works.

**Removing a passkey ends the other sessions too.** The usual reason is a lost device, and that device is often still signed in.

**Limits.** The requests wait in memory, so a restart loses them, and the person asks again. Somebody who loses the mailbox
as well as every passkey needs an admin, or the server.

**What would change it.** An app where a mailbox is not proof enough, which would need a second proof or an admin's approval.
