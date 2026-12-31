# 8. Refused requests are counted, and nobody is recorded

2026-12-31

**Decision.** The app counts the requests it refuses, by reason, for the last hour and the last 24 hours. An admin sees
the counts beside the recent sign-ins. They are kept in memory. They never say who sent a request, or what it asked for.

**Reason.** Before this, nothing would have told the owner of an attack: the hosted demo keeps no logs, on purpose. A
count costs nothing and is not personal data. In memory it has a fixed size, where a row for each refusal would let
a stranger fill the database.

**Limits.** Somebody has to look: nothing sends a message. The counts begin again when the app starts, and each running
copy has its own. A count shows that something is happening, and not who or where from. Two refusals are not counted,
because the web server makes them by itself: a wrong host name, and a request that is too large. An attack that is
never refused does not show at all.

**What would change it.** Once the app can send email, it could tell the admin when a count is far above the usual.
