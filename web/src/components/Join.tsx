// Where an invitation's link leads: choose a user name, make a passkey, and be in. Opening it changes nothing, because
// mail filters open links too.
import { useEffect, useRef, useState } from 'react';
import { forgetEmailedSecret } from '../api/emailedLink';
import { joinWithPasskey } from '../api/passkey';
import type { Person } from '../api/person';
import { APP_NAME } from '../appName';
import { PasskeyButton, UserNameField } from './Auth';

export function Join({ secret }: { secret: string }) {
  const [userName, setUserName] = useState('');
  const [joined, setJoined] = useState<Person | null>(null);
  const heading = useRef<HTMLHeadingElement>(null);

  useEffect(() => { document.title = `Join — ${APP_NAME}`; }, []);
  useEffect(() => { if (joined) heading.current?.focus(); }, [joined]); // the button that had it is gone

  return (
    <main className="auth">
      <h1 ref={heading} tabIndex={-1}>{joined ? `Welcome to ${APP_NAME}` : `Join ${APP_NAME}`}</h1>
      {joined ? (
        <>
          <p>You are signed in as <strong>{joined.userName}</strong>. The address that was invited is confirmed as yours, and can get you back in if you lose your passkey.</p>
          <p><a className="button" href="/">Open {APP_NAME}</a></p>
        </>
      ) : (
        <>
          <p>Choose a user name and make a passkey on this device. There is no password.</p>
          <UserNameField value={userName} onChange={setUserName} />
          <PasskeyButton label="Join with a passkey" run={signal => joinWithPasskey(secret, userName, signal)}
            onDone={who => { forgetEmailedSecret(); setJoined(who); }} />
          <p className="hint">If you did not expect this invitation, close this page.</p>
        </>
      )}
    </main>
  );
}
