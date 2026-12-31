# Project brief

Agreed 2026-12-26.

## Who it is for

- **Me**, starting a pet project, a demo, or an app for a society I like, without rebuilding
  the platform each time.
- **Prospective employers**, who open a live demo, use it with generated data, and read the code.
- **Later, perhaps, the public.** The documentation is written as if that has already happened.

## What v1 does

1. **Generates a new project under its own name**, using `dotnet new`. Two generated projects can
   run on one machine without sharing volumes, cookies, ports or keys.
2. **Separates local, demo and production.** Seeding and resetting data are refused in production,
   and a test proves it.
3. **Supports three roles:** visitor, member and admin.
4. **Offers a demo that anybody can look at.** A visitor who confirms an email address can change
   generated data. Visitors share that data, and it resets.
5. **Runs demos on demand.** They start when someone visits, stop when idle, and have cost controls.
6. **Explains itself:** a README, an architecture page, how-to guides, a runbook and short
   decision records.

## Hosting

Demos are planned for Azure Container Apps. The app and its PostgreSQL run together on temporary
storage, so stopping a demo also resets it. **This is untested**;
[slice 02](slices/02-azure-spike.md) tests it. The fallback is a small virtual machine that starts
and stops automatically.

An Azure budget sends alerts but does not stop spending, so each demo has several controls:

- at most one running copy
- a daily cap on logs
- a budget alert that triggers an automatic shut-off
- an expiry date, after which it is deleted unless renewed

## Not in v1

- **Offsite backups.** They arrive with the first app that
  holds other people's data, and before it launches. That app also needs its own hosting decision,
  because its data must persist.
- **SQL reports in public demos.** One report can exhaust PostgreSQL's memory and restart it.
- **A private copy of the data for each visitor.**
- **Updating projects already generated.** A template fix does not reach them. Shared packages may
  follow, once a second project shows which parts are stable.

## Build order

1. Extract the platform, with a small sample app.
2. Test the hosting design.
3. Add environments, roles and demo mode.
4. Put the sample app online as the first live demo.
5. Review and harden its security, because a template fix does not reach projects already generated.
6. Let people join, leave and recover, by email, on a laptop or a phone.
7. Make the sample feature worth copying, and the app at home on a phone.
8. Find out what goes wrong and how fast it is, and try Kubernetes on one machine.
9. Package the template, and prove it by generating a second project beside the first.

## When v1 is finished

A project generated under a new name passes its tests, runs beside another without collisions, and
goes online as a demo that starts, resets and stops by itself.
