// Who may see the app. The gate chooses set-up, sign-in or the app from the
// anonymous state check, and an expired session opens sign-in as a dialog OVER the page, so nothing
// on it is lost. Sign-out is a full navigation.
import { useContext, useEffect, useId, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../api/client';
import { exploreDemo } from '../api/demo';
import { ceremonyMessage, enrollWithPasskey, passkeyAddress, passkeysAvailable, signInWithPasskey } from '../api/passkey';
import { ApiError } from '../api/queries';
import { markSignedIn, useSignedOut } from '../api/session';
import { Session, type Person } from '../api/person';
import { APP_NAME, APP_SLUG } from '../appName';
import { StarterKitCodeLink, StarterKitPicture, StarterKitPitch } from './StarterKit';
import { AskForWayBackIn } from './WayBackIn';

/** Set just before sign-out navigates away; read once by the sign-in view. */
const SIGNED_OUT_FLAG = `${APP_SLUG}:signed-out`;

const LIFETIME = 'You stay signed in for 7 days after you last use the app, and for 30 days at most. Signing out ends it at once.';

const useAuthState = () => useQuery({
  queryKey: ['auth-state'],
  queryFn: async () => (await api.GET('/api/v1/auth/state')).data ?? null,
});

export function AuthGate({ children }: { children: ReactNode }) {
  const client = useQueryClient();
  const state = useAuthState();
  const session = useQuery({
    queryKey: ['auth-session'],
    queryFn: async () => (await api.GET('/api/v1/auth/session')).data ?? null,
    enabled: state.data?.enrolled === true || state.data?.demo === true,
    retry: false,
    staleTime: Infinity,
  });
  const [arrived, setArrived] = useState<Person | null>(null);
  const [owner, setOwner] = useState(false); // in a demo, whoever runs it asks for their own way in
  const [acted, setActed] = useState(false); // focus moves on a view change the person caused, not on first load
  // On the gate, not the dialog: the dialog unmounts the moment the session is back, and a live
  // region that leaves with it announces nothing.
  const [announcement, setAnnouncement] = useState('');
  const signedOut = useSignedOut();
  // The name and the role together, always one person's.
  const person = session.data ?? arrived;

  if (state.isPending || ((state.data?.enrolled || state.data?.demo) && session.isPending)) return <p>Loading…</p>;
  if (!state.data) return <p role="alert" className="form-error">The app cannot be reached. Reload the page to try again.</p>;

  // The sign-in's own answer is kept, so a failed reload of the session cannot leave the last person's.
  const arrive = (who: Person) => {
    markSignedIn();
    setArrived(who);
    client.setQueryData(['auth-session'], who);
    void client.invalidateQueries();
  };
  const signedIn = (who: Person) => { setActed(true); arrive(who); };

  if (state.data.demo && !person && !owner)
    return <DemoView focusHeading={acted} onDone={signedIn} emailIsOn={state.data.wayBackIn} onOwner={() => { setActed(true); setOwner(true); }} />;
  if (!state.data.enrolled && !person)
    return <SetUpView environment={state.data.environment} focusHeading={acted} onDone={signedIn} />;
  if (!person)
    return <SignInView environment={state.data.environment} wayBackIn={state.data.wayBackIn} focusHeading={acted} onSignedIn={signedIn} />;

  async function signOut() {
    await api.POST('/api/v1/auth/sign-out');
    try { sessionStorage.setItem(SIGNED_OUT_FLAG, '1'); } catch { /* storage refused: the view simply omits the line */ }
    location.assign('/');
  }

  return (
    <Session.Provider value={{ ...person, demo: state.data.demo, emailIsOn: state.data.wayBackIn, signOut }}>
      <View title={APP_NAME} focusHeading={acted}>{children}</View>
      <p role="status" className="visually-hidden">{announcement}</p>
      {signedOut && <SignInDialog demo={state.data.demo} onSignedIn={who => {
        // The token first (it belongs to the new session), then the data, then focus back.
        arrive(who);
        setAnnouncement('Signed in again.');
      }} />}
    </Session.Provider>
  );
}

/** The header's account line: who is signed in, and the way out. */
export function AccountBar() {
  const session = useContext(Session);
  if (!session) return null;
  return (
    <p className="account-bar">
      Signed in as <strong>{session.userName}</strong>{' '}
      <button type="button" onClick={() => void session.signOut()}>Sign out</button>
    </p>
  );
}

/** Said to every guest for as long as they can type: what they enter, others read. */
export function DemoNotice() {
  const session = useContext(Session);
  if (session?.role !== 'guest') return null;
  return <p className="demo-notice">Everybody who visits this demo shares its data. Do not enter anything private.</p>;
}

/** Sets the document title, and focuses the view's h1 when the person caused the change. */
function View({ title, focusHeading, children }: { title: string; focusHeading: boolean; children: ReactNode }) {
  useEffect(() => {
    document.title = title === APP_NAME ? APP_NAME : `${title} — ${APP_NAME}`;
    if (focusHeading) document.querySelector<HTMLElement>('h1')?.focus();
  }, [title, focusHeading]);
  return <>{children}</>;
}

function EnvironmentLabel({ environment }: { environment: string }) {
  // The environment is shown before authentication.
  return <p className="hint">Environment: <strong>{environment}</strong></p>;
}

/** Whether the person has just signed out. Read once, then forgotten. */
function useJustSignedOut() {
  const [justSignedOut] = useState(() => {
    try {
      const flag = sessionStorage.getItem(SIGNED_OUT_FLAG) === '1';
      sessionStorage.removeItem(SIGNED_OUT_FLAG);
      return flag;
    } catch { return false; }
  });
  return justSignedOut;
}

/** The front door of a public demo. */
function DemoView({ focusHeading, emailIsOn, onDone, onOwner }: { focusHeading: boolean; emailIsOn: boolean; onDone: (who: Person) => void; onOwner: () => void }) {
  const justSignedOut = useJustSignedOut();
  return (
    <View title="Demo" focusHeading={focusHeading || justSignedOut}>
      <main className="front-door">
        <div>
          <h1 tabIndex={-1}>{APP_NAME} demo</h1>
          {justSignedOut && <p role="status">You are signed out.</p>}
          <StarterKitPitch />
          <p>Look around without an account. The data is invented.{emailIsOn && ' To change something, you confirm your email address first.'}</p>
          <div className="actions">
            <ExploreButton onDone={onDone} />
            <StarterKitCodeLink />
          </div>
          <p className="hint">Everybody who visits shares the same data, and it starts again whenever the demo restarts. Do not enter anything private.</p>
          <p><button type="button" className="link" onClick={onOwner}>I run this demo</button></p>
        </div>
        <StarterKitPicture />
      </main>
    </View>
  );
}

function ExploreButton({ onDone }: { onDone: (who: Person) => void }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function press() {
    if (busy) return;
    setBusy(true);
    setError(null);
    try {
      onDone(await exploreDemo());
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'The demo cannot be reached. Try again.');
    } finally {
      setBusy(false);
    }
  }

  return (
    <div>
      <button type="button" className="primary" onClick={() => void press()} aria-disabled={busy}>Explore the demo</button>
      <p role="status">{busy ? 'Opening the demo…' : ''}</p>
      {error && <p role="alert" className="form-error">{error}</p>}
    </div>
  );
}

function SignInView({ environment, wayBackIn, focusHeading, onSignedIn }: {
  environment: string; wayBackIn: boolean; focusHeading: boolean; onSignedIn: (who: Person) => void;
}) {
  const justSignedOut = useJustSignedOut();
  return (
    <View title="Sign in" focusHeading={focusHeading || justSignedOut}>
      <main className="auth">
        <h1 tabIndex={-1}>Sign in</h1>
        {justSignedOut && <p role="status">You are signed out.</p>}
        <EnvironmentLabel environment={environment} />
        <p className="hint">{LIFETIME}</p>
        <PasskeyButton label="Sign in with a passkey" run={signInWithPasskey} onDone={onSignedIn} />
        {wayBackIn && <AskForWayBackIn />}
      </main>
    </View>
  );
}

/** An expired session, over the page: sign in again without losing anything on it. */
function SignInDialog({ demo, onSignedIn }: { demo: boolean; onSignedIn: (who: Person) => void }) {
  const ref = useRef<HTMLDialogElement>(null);
  const titleId = useId();
  const descriptionId = useId();
  const [open, setOpen] = useState(true);
  const returnTo = useRef<HTMLElement | null>(null);

  useEffect(() => {
    const dialog = ref.current;
    if (!dialog || !open || dialog.open) return;
    returnTo.current = document.activeElement as HTMLElement | null;
    dialog.showModal(); // the rest of the page is inert, and focus moves in
  }, [open]);

  function done(who: Person) {
    ref.current?.close();
    onSignedIn(who);
    (returnTo.current?.isConnected ? returnTo.current : document.querySelector<HTMLElement>('h1'))?.focus();
  }

  return (
    <>
      {!open && <p className="account-bar"><button type="button" onClick={() => setOpen(true)}>Sign in</button></p>}
      <dialog ref={ref} aria-labelledby={titleId} aria-describedby={descriptionId} onClose={() => setOpen(false)}>
        <h2 id={titleId}>Signed out</h2>
        <p id={descriptionId}>{demo
          ? 'Your session ended. If the demo restarted, its data has started again too.'
          : 'Your session ended. Sign in to carry on; nothing on this page has been lost.'}</p>
        {demo && <ExploreButton onDone={done} />}
        <PasskeyButton label="Sign in with a passkey" run={signInWithPasskey} onDone={done} />
      </dialog>
    </>
  );
}

const SETUP_STEPS = 3;

/** The API's rule, said before it can refuse: a name it will not keep must not get as far as a passkey. */
const USER_NAME_RULE = 'Unaccented letters, digits and - . _ @ + only, with no spaces.';

export function UserNameField({ value, onChange }: { value: string; onChange: (name: string) => void }) {
  const inputId = useId();
  const hintId = useId();
  return (
    <div className="field">
      <label htmlFor={inputId}>User name</label>
      <input id={inputId} value={value} onChange={e => onChange(e.target.value)} autoComplete="username" required
        maxLength={256} pattern="[A-Za-z0-9\-._@+]+" title={USER_NAME_RULE} aria-describedby={hintId} />
      <p id={hintId} className="hint">{USER_NAME_RULE}</p>
    </div>
  );
}

function SetUpView({ environment, focusHeading, onDone }: { environment: string; focusHeading: boolean; onDone: (who: Person) => void }) {
  const [step, setStep] = useState(1);
  const [setupCode, setSetupCode] = useState('');
  const [userName, setName] = useState('');
  const [enrolled, setEnrolled] = useState<Person | null>(null);
  const codeId = useId();
  const titles = ['Enter the setup code', 'Choose a user name', 'Add a passkey'];
  const heading = enrolled ? 'Set-up complete' : `Step ${step} of ${SETUP_STEPS}: ${titles[step - 1]}`;

  useEffect(() => {
    document.title = `Set up — ${APP_NAME}`;
    if (focusHeading || step > 1 || enrolled) document.querySelector<HTMLElement>('h1')?.focus();
  }, [focusHeading, step, enrolled]);

  function next(e: FormEvent) { e.preventDefault(); setStep(s => s + 1); }

  return (
    <main className="auth">
      <h1 tabIndex={-1}>{heading}</h1>
      <EnvironmentLabel environment={environment} />
      {enrolled ? (
        <>
          <p role="status">Set-up complete. You are signed in as {enrolled.userName}.</p>
          <button type="button" onClick={() => onDone(enrolled)}>Open {APP_NAME}</button>
        </>
      ) : step === 1 ? (
        <form onSubmit={next}>
          <p className="hint">The setup code is in the deployment's environment file, or the AppHost's parameters under <code>aspire run</code>.</p>
          <div className="field">
            <label htmlFor={codeId}>Setup code</label>
            <input id={codeId} value={setupCode} onChange={e => setSetupCode(e.target.value)}
              autoComplete="one-time-code" spellCheck={false} required />
          </div>
          <button type="submit">Next</button>
        </form>
      ) : step === 2 ? (
        <form onSubmit={next}>
          <UserNameField value={userName} onChange={setName} />
          <button type="button" onClick={() => setStep(1)}>Back</button>{' '}
          <button type="submit">Next</button>
        </form>
      ) : (
        <>
          <p className="hint">{LIFETIME}</p>
          <PasskeyButton label="Create a passkey" run={signal => enrollWithPasskey(setupCode, userName, signal)} onDone={setEnrolled} />
          <p><button type="button" onClick={() => setStep(1)}>Change the setup code or user name</button></p>
        </>
      )}
    </main>
  );
}

/**
 * The ceremony's button. It never starts on page load or focus. While the browser has control
 * it stays enabled but aria-disabled, so focus is not dropped, and a second press is ignored. Each
 * outcome has its own text, and focus comes back to the button.
 */
export function PasskeyButton({ label, run, onDone }: {
  label: string; run: (signal: AbortSignal) => Promise<Person>; onDone: (who: Person) => void;
}) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const hintId = useId();
  const domain = useAuthState().data?.passkeyDomain ?? location.hostname;
  const button = useRef<HTMLButtonElement>(null);
  const running = useRef<AbortController | null>(null);
  useEffect(() => () => running.current?.abort(), []);

  if (!passkeysAvailable)
    return <p role="alert" className="form-error">This browser cannot use passkeys, so it cannot sign in here. Use a recent Chrome, Edge, Firefox or Safari.</p>;
  const elsewhere = location.hostname !== domain;

  async function press() {
    if (busy || elsewhere) return;
    const controller = new AbortController();
    running.current = controller;
    setBusy(true);
    setError(null);
    try {
      onDone(await run(controller.signal));
    } catch (e) {
      setError(ceremonyMessage(e, domain));
      button.current?.focus();
    } finally {
      setBusy(false);
      running.current = null;
    }
  }

  return (
    <div className="passkey">
      <p id={hintId} className="hint">
        {elsewhere
          ? <>Passkeys do not work at this address. Open the app as <code>{passkeyAddress(domain)}</code>.</>
          : 'Your browser will ask you to unlock with your device or a security key. You have up to 10 minutes.'}
      </p>
      <button ref={button} type="button" onClick={() => void press()} aria-disabled={busy || elsewhere} aria-describedby={hintId}>
        {label}
      </button>
      <p role="status">{busy ? 'Waiting for your passkey…' : ''}</p>
      {error && <p role="alert" className="form-error">{error}</p>}
    </div>
  );
}
