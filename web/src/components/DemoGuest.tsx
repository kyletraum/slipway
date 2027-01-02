// How a demo's visitor comes to change something: they give an address, and press the button that the emailed link
// leads to. Opening the link does nothing by itself, because mail filters open links too.
import { useContext, useEffect, useId, useState, type FormEvent } from 'react';
import { confirmDemoAddress } from '../api/demo';
import { forgetEmailedSecret } from '../api/emailedLink';
import { Session } from '../api/person';
import { ApiError, isSignedOut, useAskForDemoLink } from '../api/queries';
import { APP_NAME } from '../appName';

/** In the place of everything that a visitor may not do yet. */
export function AskToTakePart() {
  const session = useContext(Session);
  const ask = useAskForDemoLink();
  const [address, setAddress] = useState('');
  const [sentTo, setSentTo] = useState('');
  const id = useId();

  function submit(e: FormEvent) {
    e.preventDefault();
    if (ask.isPending) return;
    setSentTo('');
    ask.mutate(address, { onSuccess: () => setSentTo(address) });
  }

  const refused = ask.error instanceof ApiError ? ask.error.fields.address?.[0] : undefined;
  return (
    <section aria-labelledby={`${id}-heading`}>
      <h2 id={`${id}-heading`}>Want to change something?</h2>
      {!session?.emailIsOn ? <p>This copy of the demo sends no email, so it is for looking only.</p> : (
        <>
          <p>Confirm your email address first. There is no password and no account to make.</p>
          <form onSubmit={submit} aria-label="Confirm your email address">
            <div className="field">
              <label htmlFor={`${id}-address`}>Your email address</label>
              <input id={`${id}-address`} type="email" value={address} onChange={e => setAddress(e.target.value)} required maxLength={254}
                autoComplete="email" aria-invalid={refused ? true : undefined}
                aria-describedby={refused ? `${id}-error ${id}-hint` : `${id}-hint`} />
              {refused && <p id={`${id}-error`} className="field-error">{refused}</p>}
              <p id={`${id}-hint`} className="hint">
                We ask so that whoever runs this demo knows who tries it. Only they see your address, and it is deleted after six
                months at most. You get this one email and no others.
              </p>
            </div>
            <button type="submit" aria-disabled={ask.isPending}>Send me the link</button>
          </form>
          <p role="status">{ask.isPending ? 'Sending…' : sentTo && `We sent a link to ${sentTo}. It works for an hour. If it does not arrive, look in the spam folder.`}</p>
          {ask.error && !refused && !isSignedOut(ask.error) && <p role="alert" className="form-error">{ask.error.message}</p>}
        </>
      )}
    </section>
  );
}

/** Where the emailed link leads. */
export function TryDemo({ secret }: { secret: string }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => { document.title = `Try the demo — ${APP_NAME}`; }, []);

  async function confirm() {
    if (busy) return;
    setBusy(true);
    setError(null);
    try {
      await confirmDemoAddress(secret);
      forgetEmailedSecret();
      location.reload(); // into the app, signed in
    } catch (e) {
      setError(e instanceof Error ? e.message : 'The demo cannot be reached. Try again.');
      setBusy(false);
    }
  }

  return (
    <main className="auth">
      <h1 tabIndex={-1}>Try the {APP_NAME} demo</h1>
      <p>Press the button to confirm your email address. You can then change what is in the demo, in this browser.</p>
      <p className="hint">Whoever runs the demo is told your address. If you did not ask for this, close this page: nobody is told.</p>
      <button type="button" className="primary" onClick={() => void confirm()} aria-disabled={busy}>Confirm and open the demo</button>
      <p role="status">{busy ? 'Confirming…' : ''}</p>
      {error && <p role="alert" className="form-error">{error}</p>}
      {error && <p><a href="/">Go to the demo, and ask for a new link</a></p>}
    </main>
  );
}
