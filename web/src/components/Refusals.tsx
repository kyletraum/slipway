// The admin's section: how many requests were refused lately, and why. Nothing here says who sent them.
import { useId } from 'react';
import { isSignedOut, useRefusals } from '../api/queries';
import type { components } from '../api/schema';
import { showMoment } from '../when';

const WHY: Record<components['schemas']['RefusalReason'], string> = {
  noSession: 'Not signed in',
  role: 'Not allowed for their role',
  crossSite: 'Sent by another website',
  csrfToken: 'Missing or old security token',
  tooMany: 'Too many requests',
  passkey: 'Passkey not accepted',
  setupCode: 'Wrong setup code',
  link: 'Emailed link that no longer works',
};

export function RefusalsSection() {
  const refusals = useRefusals();
  const headingId = useId();
  return (
    <section aria-labelledby={headingId}>
      <h2 id={headingId}>Refused requests</h2>
      {refusals.isPending && <p>Loading refused requests…</p>}
      {refusals.isError && !isSignedOut(refusals.error) && <p role="alert" className="form-error">Could not load refused requests: {refusals.error.message}</p>}
      {refusals.data && (
        <>
          <p>A few are normal: opening the page while signed out counts as one. Many more than usual can mean somebody is trying to get in.</p>
          <div className="table-scroll" tabIndex={0} role="group" aria-label="Refused requests, by reason">
            <table>
              <caption>Only an admin sees this. Counted since the app last started, {showMoment(refusals.data.countedSince)}. Who sent them is not recorded here</caption>
              <thead><tr><th scope="col">Why</th><th scope="col">Last hour</th><th scope="col">Last 24 hours</th></tr></thead>
              <tbody>
                {refusals.data.counts.map(c => (
                  <tr key={c.reason}><th scope="row">{WHY[c.reason]}</th><td>{c.lastHour}</td><td>{c.lastDay}</td></tr>
                ))}
              </tbody>
            </table>
          </div>
        </>
      )}
    </section>
  );
}
