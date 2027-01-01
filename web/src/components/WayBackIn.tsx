// For somebody who has lost every passkey: ask for a link by email, and make a new passkey where it leads.
import { useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { forgetEmailedSecret } from '../api/emailedLink';
import { makeWayBackIn, post } from '../api/passkey';
import type { Person } from '../api/person';
import { APP_NAME } from '../appName';
import { PasskeyButton } from './Auth';

/** On the sign-in page. */
export function AskForWayBackIn() {
  const [open, setOpen] = useState(false);
  const [address, setAddress] = useState('');
  const [busy, setBusy] = useState(false);
  const [asked, setAsked] = useState('');
  const [error, setError] = useState<string | null>(null);
  const input = useRef<HTMLInputElement>(null);
  const inputId = useId();
  const hintId = useId();

  useEffect(() => { if (open) input.current?.focus(); }, [open]); // the button that had it is gone

  async function ask(e: FormEvent) {
    e.preventDefault();
    if (busy) return;
    setBusy(true);
    setError(null);
    setAsked('');
    try {
      await post('/api/v1/auth/way-back-in/link', { address });
      setAsked(address);
    } catch (e) {
      setError(e instanceof Error ? e.message : 'The app cannot be reached. Try again.');
    } finally {
      setBusy(false);
    }
  }

  if (!open) return <p><button type="button" className="link" onClick={() => setOpen(true)}>I lost my passkey</button></p>;
  return (
    <form onSubmit={e => void ask(e)} aria-label="Get back in by email">
      <div className="field">
        <label htmlFor={inputId}>Your email address</label>
        <input ref={input} id={inputId} type="email" value={address} onChange={e => setAddress(e.target.value)} required maxLength={254}
          autoComplete="email" aria-describedby={hintId} />
        <p id={hintId} className="hint">Use one that you confirmed in {APP_NAME}. We send it a link that lets you make a new passkey.</p>
      </div>
      <button type="submit" aria-disabled={busy}>Send me a link</button>
      <p role="status">{busy ? 'Asking…' : asked && `If ${asked} is a confirmed address here, a link is on its way. It works for an hour. If several arrive, use the newest. If none does, look in the spam folder, or ask an admin.`}</p>
      {error && <p role="alert" className="form-error">{error}</p>}
    </form>
  );
}

/** Where the link leads. Opening it changes nothing, because mail filters open links too. */
export function WayBackIn({ secret }: { secret: string }) {
  const [back, setBack] = useState<Person | null>(null);
  const heading = useRef<HTMLHeadingElement>(null);

  useEffect(() => { document.title = `Get back in — ${APP_NAME}`; }, []);
  useEffect(() => { if (back) heading.current?.focus(); }, [back]); // the button that had it is gone

  return (
    <main className="auth">
      <h1 ref={heading} tabIndex={-1}>{back ? 'You are back in' : 'Get back in'}</h1>
      {back ? (
        <>
          <p>You are signed in as <strong>{back.userName}</strong>, and every other browser was signed out.</p>
          <p>Your old passkeys still work. If a device was lost or stolen, remove its passkey under “Your passkeys”.</p>
          <p><a className="button" href="/">Open {APP_NAME}</a></p>
        </>
      ) : (
        <>
          <p>Make a new passkey on this device. That signs you in here, and signs you out everywhere else.</p>
          <PasskeyButton label="Make a new passkey" run={signal => makeWayBackIn(secret, signal)}
            onDone={who => { forgetEmailedSecret(); setBack(who); }} />
          <p className="hint">If you did not ask for this link, close this page.</p>
        </>
      )}
    </main>
  );
}
