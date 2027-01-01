// The admin's section: invite an address, and see which invitations are waiting.
import { useId, useState, type FormEvent } from 'react';
import { ceremonyMessage } from '../api/passkey';
import { ApiError, isSignedOut, useInvitations, useInvite } from '../api/queries';
import { showMoment } from '../when';

export function InvitationsSection() {
  const invitations = useInvitations();
  const invite = useInvite();
  const [address, setAddress] = useState('');
  const [done, setDone] = useState('');
  const headingId = useId();
  const inputId = useId();
  const hintId = useId();
  const errorId = useId();

  function send(to: string, after?: () => void) {
    if (invite.isPending) return;
    setDone('');
    invite.mutate(to, { onSuccess: () => { setDone(`We sent an invitation to ${to}. It works for 7 days.`); after?.(); } });
  }

  function submit(e: FormEvent) {
    e.preventDefault();
    send(address, () => setAddress(''));
  }

  const refused = invite.error instanceof ApiError ? invite.error.fields.address?.[0] : undefined;
  const failed = invite.error && !refused ? ceremonyMessage(invite.error, location.hostname) : null;
  const data = invitations.data;
  return (
    <section aria-labelledby={headingId}>
      <h2 id={headingId}>Invite people</h2>
      <p className="hint">{data && !data.emailIsOn
        ? 'This copy of the app sends no email, so nobody can be invited.'
        : 'Whoever joins is a member: they can use the app, and cannot invite others.'}</p>
      {invitations.isPending && <p>Loading the invitations…</p>}
      {invitations.isError && !isSignedOut(invitations.error) && <p role="alert" className="form-error">Could not load the invitations: {invitations.error.message}</p>}
      {data && data.invitations.length !== 0 && (
        <ul className="addresses" aria-label="Waiting to join">
          {data.invitations.map(i => (
            <li key={i.id}>
              <span><strong>{i.address}</strong> <span className="hint">
                Invited by {i.invitedBy}. {i.works ? `Works until ${showMoment(i.expiresAt)}` : 'No longer works'}
              </span></span>
              {data.emailIsOn && (
                <span className="actions">
                  <button type="button" aria-disabled={invite.isPending} aria-label={`Invite again: ${i.address}`} onClick={() => send(i.address)}>Invite again</button>
                </span>
              )}
            </li>
          ))}
        </ul>
      )}
      {data?.emailIsOn && (
        <form onSubmit={submit} aria-label="Invite somebody">
          <div className="field">
            <label htmlFor={inputId}>Their email address</label>
            <input id={inputId} type="email" value={address} onChange={e => setAddress(e.target.value)} required maxLength={254}
              autoComplete="off" aria-invalid={refused ? true : undefined} aria-describedby={refused ? `${errorId} ${hintId}` : hintId} />
            {refused && <p id={errorId} className="field-error">{refused}</p>}
            <p id={hintId} className="hint">You will be asked for your passkey, and then we send them a link. Your user name is in the email.</p>
          </div>
          <button type="submit" aria-disabled={invite.isPending}>Send invitation</button>
        </form>
      )}
      <p role="status">{invite.isPending ? 'Working…' : done}</p>
      {failed && !isSignedOut(invite.error) && <p role="alert" className="form-error">{failed}</p>}
    </section>
  );
}
