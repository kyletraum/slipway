# Process

Enough planning to build the right thing, with extra care only where a mistake is costly.

## 1. Brief

One page per project: who it is for, what they can do, what is out of scope, and when it is
finished.

## 2. Slice

Half a page, written before the work starts:

- **Outcome:** what will be true afterward.
- **Demo:** how we will see it working. A slice ends in something you can use; a spike ends in an
  answer.
- **Done when:** a short list that can be checked.
- **Risks:** what could make the plan wrong.

## 3. Build

- Work in small pull requests, and merge only when the checks pass.
- See each important test fail before trusting it.
- Run the real thing. Reading the code is not a substitute for deploying it, twice if it will be
  deployed twice.

**Extra care** applies to sign-in, personal data, destructive operations, public exposure and
spending. That work gets:

- a **spike** for any assumption the design depends on: the smallest thing that can prove it wrong
- **one focused review** before it merges

## 4. Finish

Add a few lines to the slice: what shipped, what surprised us, and what is still owed. Then choose:
**continue, change direction, or call it done.** There is no default, and no quota to meet.

A "what I learned" note is welcome and optional.

## Security review

**What decides its depth is the data the app holds, not whether its code is public.**

| When | What |
|---|---|
| Every pull request | The checks. A focused review too, if it touches sign-in, personal data, uploads, outgoing requests or AI features |
| Before going online, with invented data | [The threat model](threat-model.md) is brought up to date, and the app is attacked |
| Before holding other people's data | The same, an incident runbook, and an outside reviewer if one can be found |
| While online | Alerts are read monthly. The full review is repeated every six months, and after a major change |

The [attack review](../.claude/skills/attack-review/SKILL.md) is a skill that Claude Code can follow, and a person can too. It
attacks throwaway local copies only. Each one leaves a record in [`reviews`](reviews), which also shows when the next is due.

A serious finding stops the launch. A lesser one may be accepted, in writing and with the reason.

## Decisions

A choice that outlasts its slice gets a short record in `docs/decisions/`: the decision, the reason,
and what would change it. A later record replaces an earlier one; the old one stays.

## Always

- No secrets or personal data in the repository. Sample data is invented.
- Say what was tested and what was not.
- Creating cloud resources needs Kyle's approval first, with an estimated cost.
