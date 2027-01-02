# 12. Anybody may look at a demo, and changing it takes a confirmed email address

2027-01-02. It replaces the part of [decision 5](0005-demo-visitors.md) that let every visitor change things.

**Decision.** "Explore the demo" still signs in a visitor with one press, and a visitor only reads. To change something they type
an email address, and press the button that the emailed link leads to. That makes them a **guest**, a role of its own, and
whoever runs the demo gets an email with the address. The link works once, for an hour.

**Reason.** The owner wants to know who tries the demo. Asking at the door would turn away people who only want a look, and they
would leave without a trace. Somebody who wants to change something is already interested.

**A role, and not a flag on a visitor.** Every endpoint names the roles it accepts already, so one that forgets guests refuses
them, and the test that lists each endpoint's roles covers them.

**Only the browser that presses the button gets in.** The one that asked stays a visitor. Otherwise somebody could type a
stranger's address, wait for them to press the button, and act in their name.

**No passkey.** It would outlive the guest, whom the demo forgets when it stops. Somebody who comes back gets a new link, and is
the same guest while the demo still knows them.

**Limits.**

- **5 links an hour** to one caller, **3 a day** to one address and **30 a day** in all, in `RateLimits:DemoLink`. They are counted
  in memory, so a demo that stops and starts again begins at zero. The mail provider's own limit is what holds then, so give
  a demo an account that no other app depends on.
- **A confirmed address says who reads a mailbox, and not who they are.** Throwaway addresses work.
- **Six months.** The page promises that an address is deleted by then. The app deletes its own copy. The email to the owner is the
  only lasting one, and deleting that is the owner's work.
- **A demo that sends no email is for looking only.** One that sends email does not start without `Demo:TellAddress`.
- Everything decision 5 says about shared data, the number of changes and the size of the demo holds for guests.

**What would change it.** A demo that turns people away by asking, or one that needs to know more than an address.
