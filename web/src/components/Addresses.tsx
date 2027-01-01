// A person's own email addresses: add one, confirm it from the email, choose the main one, remove one.
import { useId, useRef, useState, type FormEvent } from 'react';
import { ceremonyMessage } from '../api/passkey';
import { ApiError, isSignedOut, useAddresses, useChangeAddress, type Address, type AddressChange } from '../api/queries';

export function AddressesSection() {
  const addresses = useAddresses();
  const change = useChangeAddress();
  const [address, setAddress] = useState('');
  const [done, setDone] = useState('');
  const headingId = useId();
  const inputId = useId();
  const hintId = useId();
  const errorId = useId();
  const heading = useRef<HTMLHeadingElement>(null);

  // A copy that sends no email has nothing to offer here, unless it did once.
  if (addresses.data && !addresses.data.emailIsOn && addresses.data.addresses.length === 0) return null;

  function apply(what: AddressChange, said: string, after?: () => void) {
    if (change.isPending) return;
    setDone('');
    change.mutate(what, { onSuccess: () => { setDone(said); after?.(); } });
  }

  function add(e: FormEvent) {
    e.preventDefault();
    apply({ kind: 'add', address }, `We sent a link to ${address}. Open it within an hour to confirm the address.`, () => setAddress(''));
  }

  const refused = change.error instanceof ApiError ? change.error.fields.address?.[0] : undefined;
  const failed = change.error && !refused ? ceremonyMessage(change.error, location.hostname) : null;
  return (
    <section aria-labelledby={headingId}>
      <h2 id={headingId} ref={heading} tabIndex={-1}>Your email addresses</h2>
      <p className="hint">Only you see these. Messages about your account go to every confirmed address.</p>
      {addresses.isPending && <p>Loading your addresses…</p>}
      {addresses.isError && !isSignedOut(addresses.error) && <p role="alert" className="form-error">Could not load your addresses: {addresses.error.message}</p>}
      {addresses.data && addresses.data.addresses.length !== 0 && (
        <ul className="addresses">
          {addresses.data.addresses.map(a => (
            <Row key={a.id} address={a} canSend={addresses.data.emailIsOn} busy={change.isPending}
              onChange={(what, said) => apply(what, said, what.kind === 'remove' ? () => heading.current?.focus() : undefined)} />
          ))}
        </ul>
      )}
      {addresses.data?.emailIsOn && (
        <form onSubmit={add} aria-label="Add an email address">
          <div className="field">
            <label htmlFor={inputId}>Email address</label>
            <input id={inputId} type="email" value={address} onChange={e => setAddress(e.target.value)} required maxLength={254}
              autoComplete="email" aria-invalid={refused ? true : undefined} aria-describedby={refused ? `${errorId} ${hintId}` : hintId} />
            {refused && <p id={errorId} className="field-error">{refused}</p>}
            <p id={hintId} className="hint">You will be asked for your passkey, and then we send a link to this address.</p>
          </div>
          <button type="submit" aria-disabled={change.isPending}>Add address</button>
        </form>
      )}
      <p role="status">{change.isPending ? 'Working…' : done}</p>
      {failed && !isSignedOut(change.error) && <p role="alert" className="form-error">{failed}</p>}
    </section>
  );
}

function Row({ address: a, canSend, busy, onChange }: {
  address: Address; canSend: boolean; busy: boolean; onChange: (what: AddressChange, said: string) => void;
}) {
  return (
    <li>
      <span><strong>{a.address}</strong> <span className="hint">{a.isMain ? 'Main address' : a.confirmed ? 'Confirmed' : 'Not confirmed yet'}</span></span>
      <span className="actions">
        {!a.confirmed && canSend && (
          <button type="button" aria-disabled={busy} aria-label={`Send again to ${a.address}`}
            onClick={() => onChange({ kind: 'link', id: a.id }, `We sent a new link to ${a.address}. The old one no longer works.`)}>Send again</button>
        )}
        {a.confirmed && !a.isMain && (
          <button type="button" aria-disabled={busy} aria-label={`Make main: ${a.address}`}
            onClick={() => onChange({ kind: 'main', id: a.id }, `${a.address} is now your main address.`)}>Make main</button>
        )}
        <button type="button" aria-disabled={busy} aria-label={`Remove ${a.address}`}
          onClick={() => onChange({ kind: 'remove', id: a.id }, `Removed ${a.address}.`)}>Remove</button>
      </span>
    </li>
  );
}
