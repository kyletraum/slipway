// The admin's section: who signed in lately, from the audit log.
import { useId } from 'react';
import { isSignedOut, useActivity } from '../api/queries';
import type { components } from '../api/schema';
import { showMoment } from '../when';

const WHAT: Record<components['schemas']['AuditEventKind'], string> = {
  enrollment: 'Enrolled',
  signInSucceeded: 'Signed in',
  signInFailed: 'Sign-in refused',
  signOut: 'Signed out',
  sessionsRevoked: 'Sessions revoked',
  ownerReset: 'Owner reset',
  addressConfirmed: 'Email address confirmed',
  addressRemoved: 'Email address removed',
  passkeyAdded: 'Passkey added',
  passkeyRemoved: 'Passkey removed',
  wayBackUsed: 'Got back in by email',
  invitationSent: 'Invited somebody',
  joined: 'Joined',
};

export function ActivitySection() {
  const activity = useActivity();
  const headingId = useId();
  return (
    <section aria-labelledby={headingId}>
      <h2 id={headingId}>Recent sign-ins</h2>
      {activity.isPending && <p>Loading sign-ins…</p>}
      {activity.isError && !isSignedOut(activity.error) && <p role="alert" className="form-error">Could not load sign-ins: {activity.error.message}</p>}
      {activity.data && (
        <div className="table-scroll" tabIndex={0} role="group" aria-label="Recent sign-ins, latest first">
          <table>
            <caption>Only an admin sees this. Latest first, in your time zone</caption>
            <thead><tr><th scope="col">When</th><th scope="col">What</th><th scope="col">Who</th></tr></thead>
            <tbody>
              {activity.data.map((a, i) => (
                <tr key={`${a.occurredAt}-${i}`}><td>{showMoment(a.occurredAt)}</td><td>{WHAT[a.kind]}</td><td>{a.actor}</td></tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
