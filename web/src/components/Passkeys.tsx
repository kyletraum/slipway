// A person's own passkeys: add one for another device, name one, remove the one of a device that is gone.
import { useId, useRef, useState, type FormEvent } from 'react';
import { ceremonyMessage, passkeysAvailable } from '../api/passkey';
import { ApiError, isSignedOut, useChangePasskey, usePasskeys, type Passkey, type PasskeyChange } from '../api/queries';
import { showMoment } from '../when';

const MAX_NAME = 64;

export function PasskeysSection() {
  const passkeys = usePasskeys();
  const change = useChangePasskey();
  const [name, setName] = useState('');
  const [done, setDone] = useState('');
  const headingId = useId();
  const inputId = useId();
  const hintId = useId();
  const heading = useRef<HTMLHeadingElement>(null);

  function apply(what: PasskeyChange, said: string, after?: () => void) {
    if (change.isPending) return;
    setDone('');
    change.mutate(what, { onSuccess: () => { setDone(said); after?.(); } });
  }

  function add(e: FormEvent) {
    e.preventDefault();
    apply({ kind: 'add', name }, `Added ${name}.`, () => setName(''));
  }

  const refused = change.error instanceof ApiError ? change.error.fields.name?.[0] : undefined;
  const failed = change.error ? refused ?? ceremonyMessage(change.error, location.hostname) : null;
  return (
    <section aria-labelledby={headingId}>
      <h2 id={headingId} ref={heading} tabIndex={-1}>Your passkeys</h2>
      <p className="hint">Any of them signs you in. Removing one also signs you out in every other browser.</p>
      {passkeys.isPending && <p>Loading your passkeys…</p>}
      {passkeys.isError && !isSignedOut(passkeys.error) && <p role="alert" className="form-error">Could not load your passkeys: {passkeys.error.message}</p>}
      {passkeys.data && (
        <ul className="addresses">
          {passkeys.data.map(p => (
            <Row key={p.id} passkey={p} only={passkeys.data.length === 1} busy={change.isPending}
              onRename={(to, after) => apply({ kind: 'rename', id: p.id, name: to }, `Renamed to ${to}.`, after)}
              onRemove={() => apply({ kind: 'remove', id: p.id }, `Removed ${label(p)}.`, () => heading.current?.focus())} />
          ))}
        </ul>
      )}
      {passkeysAvailable && (
        <form onSubmit={add} aria-label="Add a passkey">
          <div className="field">
            <label htmlFor={inputId}>Name for a new passkey</label>
            <input id={inputId} value={name} onChange={e => setName(e.target.value)} required maxLength={MAX_NAME} autoComplete="off" aria-describedby={hintId} />
            <p id={hintId} className="hint">Such as Work laptop. Your browser asks twice: for a passkey you have, and then to make the new one.</p>
          </div>
          <button type="submit" aria-disabled={change.isPending}>Add passkey</button>
        </form>
      )}
      <p role="status">{change.isPending ? 'Working…' : done}</p>
      {failed && !isSignedOut(change.error) && <p role="alert" className="form-error">{failed}</p>}
    </section>
  );
}

const label = (p: Passkey) => p.name ?? 'Passkey without a name';

function Row({ passkey: p, only, busy, onRename, onRemove }: {
  passkey: Passkey; only: boolean; busy: boolean; onRename: (name: string, after: () => void) => void; onRemove: () => void;
}) {
  const [name, setName] = useState<string | null>(null); // while it is being changed
  const inputId = useId();
  const rename = useRef<HTMLButtonElement>(null);
  const made = `made ${showMoment(p.createdAt)}`; // two may have one name

  function close() {
    setName(null);
    requestAnimationFrame(() => rename.current?.focus());
  }

  if (name !== null)
    return (
      <li>
        <form aria-label={`Rename ${label(p)}`} onSubmit={e => { e.preventDefault(); onRename(name, close); }}>
          <div className="field">
            <label htmlFor={inputId}>New name</label>
            <input id={inputId} value={name} onChange={e => setName(e.target.value)} required maxLength={MAX_NAME} autoComplete="off" autoFocus />
          </div>
          <button type="submit" aria-disabled={busy}>Save</button>{' '}
          <button type="button" onClick={close}>Cancel</button>
        </form>
      </li>
    );
  return (
    <li>
      <span><strong>{label(p)}</strong> <span className="hint">{made}</span></span>
      <span className="actions">
        <button ref={rename} type="button" aria-label={`Rename ${label(p)}, ${made}`} onClick={() => setName(p.name ?? '')}>Rename</button>
        {!only && <button type="button" aria-disabled={busy} aria-label={`Remove ${label(p)}, ${made}`} onClick={onRemove}>Remove</button>}
      </span>
    </li>
  );
}
