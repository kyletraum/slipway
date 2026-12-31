# 7. A session ends after 30 days, however often it is used

2026-12-31

**Decision.** A session ends 7 days after its last use, as before, and at most 30 days after the sign-in. The time of the
sign-in is kept inside the encrypted cookie, and renewing the cookie does not change it.

**Reason.** A session renewed on every use never has to end. Whoever copied its cookie could keep it alive for good,
and nobody would notice. Signing in takes one touch of a passkey, so once a month is a small price.

**Limits.** A copied cookie can still work for up to 30 days. Signing out, or `revoke-sessions`, ends it sooner. A session
from before this change has no time in it, and ends at once.

**What would change it.** An app that holds sensitive data may want days instead of weeks.
