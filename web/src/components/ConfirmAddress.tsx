// Where an emailed link leads. Opening it changes nothing, because mail filters open links too: only the
// button confirms.
import { useEffect, useRef, useState } from 'react';
import { forgetEmailedSecret } from '../api/emailedLink';
import { post } from '../api/passkey';
import type { components } from '../api/schema';
import { APP_NAME } from '../appName';

type Confirmed = components['schemas']['AddressConfirmedResponse'];

export function ConfirmAddress({ secret }: { secret: string }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [done, setDone] = useState<Confirmed | null>(null);
  const heading = useRef<HTMLHeadingElement>(null);

  useEffect(() => { document.title = `Confirm your email address — ${APP_NAME}`; }, []);
  useEffect(() => { if (done) heading.current?.focus(); }, [done]); // the button that had it is gone

  async function confirm() {
    if (busy) return;
    setBusy(true);
    setError(null);
    try {
      setDone(await post('/api/v1/addresses/confirm', { secret }) as Confirmed);
      forgetEmailedSecret();
    } catch (e) {
      setError(e instanceof Error ? e.message : 'The app cannot be reached. Try again.');
    } finally {
      setBusy(false);
    }
  }

  return (
    <main className="auth">
      <h1 ref={heading} tabIndex={-1}>{done ? 'Address confirmed' : 'Confirm your email address'}</h1>
      {done ? (
        <>
          <p><strong>{done.address}</strong> now belongs to the account <strong>{done.userName}</strong>.</p>
          <p><a className="button" href="/">Open {APP_NAME}</a></p>
        </>
      ) : (
        <>
          <p>Press the button to add this address to the account named in the email. If you did not ask for that, close this page.</p>
          <button type="button" className="primary" onClick={() => void confirm()} aria-disabled={busy}>Confirm this address</button>
          <p role="status">{busy ? 'Confirming…' : ''}</p>
          {error && <p role="alert" className="form-error">{error}</p>}
        </>
      )}
    </main>
  );
}
