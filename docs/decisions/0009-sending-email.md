# 9. Email goes out over SMTP, and a run copy has a mailbox of its own

2026-12-31

**Decision.** The app sends email through one small interface, `IMailer`, over SMTP. The server is a setting. Without one
the app sends no email and still works. `aspire run` starts Mailpit, a local mailbox that takes every email and
delivers none.

**Reason.** Nearly every provider accepts SMTP, so an app can change providers without a change to its code. A
provider's own library would tie every app to it. An app for one person needs no email, so it should not need a provider
either.

**MailKit does the talking.** .NET has a client of its own, but Microsoft advises against it for new work and
names MailKit instead.

**What a caller gets back** is one of four answers: sent, off, refused (that address will not work) or failed (try again
later). "Sent" means that the mail server took it. It does not mean that it arrived.

**Limits.** The caller waits for the server, 15 seconds at most, and a failed email is not tried again. A person who asked for a
link can ask again. An email that nobody waits for, such as a reminder, would need a queue. The local mailbox uses no
encryption and no password, so they are first used together against a real provider: that is what `test-email` is for.

**What would change it.** An app that sends many emails, or that must know whether each one arrived.
