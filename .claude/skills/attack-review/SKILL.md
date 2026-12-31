---
name: attack-review
description: Attack a throwaway copy of this app, check what the attacker reports, and record the result. Use before the app goes online, before it holds other people's data, every six months while it is online, after a major change, or when somebody asks for a security review of the running app.
---

# Attack review

A separate agent tries to break into throwaway copies of this app. You check its work. The fresh eyes are the point:
whoever built a defense tends to miss the same thing twice.

`docs/process.md` says when to do this. The attack never touches a hosted copy, or one that holds real data.

## 1. Prepare

1. Bring `docs/threat-model.md` up to date. Compare it with what was added since the last record in `docs/reviews`:
   new data, ways in, outgoing requests, uploads, AI features.
2. Commit, then build the images from that commit: `aspire do build`. The attacker reads the committed code, so the two
   must match.
3. Start the copies in a new folder outside the repository:
   `python3 scripts/attack_target.py start <folder>`
4. **Ask the owner before starting an agent.** It uses their plan, and may take an hour. Say what it will attack, and that
   its limits are instructions and not a barrier: it runs with the same access as you.

## 2. Attack

Give a new agent the text of [attacker.md](attacker.md), with the folder filled in. Add an area for each thing that is new
since the last review. Do not tell it what you suspect, or how the defenses were built.

Do not run other Docker-heavy tests meanwhile. They would slow each other and spoil the measurements.

**Look at how long it took and what it ran.** An agent can stop after a few minutes with a good-looking report. If it only
read an area, send a second one there, and say that reading does not count.

## 3. Check its work

Trust neither half of the report before you have looked:

- **Repeat every finding yourself**, with a script of your own where you can. Drop what you cannot repeat, and say so.
- **Spot-check what it calls safe**, at least once in each area. Start with anything that writes to the database: measure
  how many rows one machine can add in ten seconds, also with a cookie that was signed out.
- **Check that it kept to its limits.** Look at the other copies' logs for requests that nobody else made.

Then bring the owner the findings, before changing anything. Give each a severity in plain words, and say what was not
tested.

## 4. Fix

- Write a test for each finding, and see it fail first. If the flaw depends on requests that overlap, hold them with a
  database lock until all of them wait. `PostgresFixture.TogetherAsync` does that.
- **A serious finding stops the launch.** A lesser one may be accepted, in the threat model, with the reason.
- **Never describe an unfixed flaw that somebody could use** in a file, commit or pull request. Use a private GitHub
  security advisory until the fix is out.

## 5. Finish

1. `python3 scripts/attack_target.py stop <folder>` removes the copies, and what the attacker started beside them. The
   folder stays. It holds only passwords of copies that no longer exist.
2. Add a record to `docs/reviews`, named by its date: what was attacked, the findings and what became of each, what held,
   and what was not tested. Write it from the reports and pull requests, not from memory. **A clean report is not proof.**
