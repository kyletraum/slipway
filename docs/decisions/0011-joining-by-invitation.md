# 11. People join by invitation, from a link that proves their address

2027-01-01

**Decision.** An admin invites an email address. Whoever opens the link that arrives there chooses a user name, makes a passkey,
and is a member, with that address confirmed. The link works once, for seven days, and only while whoever sent it is an
admin. Inviting the same address again sends a new link and ends the last one. An invitation also goes when somebody who is
here already confirms its address.

**Reason.** Passkeys leave nothing to hand over: an admin cannot make an account for somebody else. Something has to reach the
person, and an email also proves the address that they will need to [get back in](0010-way-back-in.md).

**Nobody has an account before they finish.** Until then there is an invitation, which is the address, who sent it, and a hash of
the link. The account, its passkey and its address are saved together, or none of them is.

**Inviting asks for the admin's passkey.** Otherwise a stolen session could invite its thief, who would still be there after the
session ended.

**The admin is told when an address already belongs to somebody here.** Nobody else can ask. An admin may know who uses the app.

**Everybody joins as a member.** An admin makes another admin afterward, which is a change of its own.

**Limits.** An admin causes at most ten emails an hour and one address gets at most five a day, in `RateLimits:Mail`. A copy
that sends no email can invite nobody. An invitation that is too old stays on the admin's list, marked, until the address is
invited again: an admin cannot cancel one yet. After `reset-owner` the page offers only set-up, so members cannot sign in until the
new admin has enrolled.

**What would change it.** An app that anybody may join. That needs a public form that sends email, so it also needs a limit on
all the emails that the app sends in a day.
