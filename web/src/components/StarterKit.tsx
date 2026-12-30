// Everything on the page that is about the starter kit rather than an app made from it. A new app
// deletes this file and StarterKit.css; the build then names each place that used them.
import { useContext, useId } from 'react';
import { Session } from '../api/person';
import './StarterKit.css';

const REPO = 'https://github.com/kyletraum/slipway';

/**
 * Whether to show it to somebody signed in: in a public demo, and to whoever is developing. DEV is true
 * only on Vite's own server, which `aspire run` uses. A deployed app, being somebody's real one, says none of it.
 */
function useShown() {
  const session = useContext(Session);
  return import.meta.env.DEV || session?.demo === true;
}

/** The front door's first words: what this is. */
export function StarterKitPitch() {
  return (
    <>
      <p className="kit-lead">Slipway is a starter kit for small web apps, built with .NET Aspire, PostgreSQL and React.</p>
      <p>This is a new app before anybody has made it their own. The list of events is a sample, there to be copied and then replaced.</p>
    </>
  );
}

export function StarterKitCodeLink() {
  return <a className="button" href={REPO}>Read the code on GitHub</a>;
}

const PARTS = [
  ['Passkey sign-in', 'No passwords to store or reset'],
  ['Roles', 'Visitor, member and admin'],
  ['Backup and restore', 'The database and its keys, in one encrypted file'],
  ['Tests', 'From units to a real browser'],
  ['Deployment', 'Docker Compose, from one command'],
];

/** The front door's picture: a gap for a feature, on top of what the kit brings. */
export function StarterKitPicture() {
  return (
    <section aria-label="What is in the kit">
      <div className="kit-gap">
        <h2>Your feature goes here</h2>
        <p className="muted">In this demo: a list of events</p>
      </div>
      <div className="kit-parts">
        <h2>Slipway brings the rest</h2>
        <ul>
          {PARTS.map(([name, what]) => <li key={name}><strong>{name}</strong><br /><span className="hint">{what}</span></li>)}
        </ul>
      </div>
    </section>
  );
}

/** Above the app, once signed in. */
export function StarterKitBanner() {
  const headingId = useId();
  if (!useShown()) return null;
  return (
    <section className="kit-banner" aria-labelledby={headingId}>
      <div>
        <h2 id={headingId}>You are looking at a starter kit</h2>
        <p>Events is the sample feature. A new app keeps everything around it and puts its own feature in its place.</p>
      </div>
      <a className="button primary" href={`${REPO}#adding-a-feature`}>See how to add a feature</a>
    </section>
  );
}

/** Beside the sample feature's heading: where its code is. */
export function SampleFeatureNote() {
  if (!useShown()) return null;
  return (
    <p className="hint kit-note">
      Sample feature: <a href={`${REPO}/blob/main/web/src/components/Events.tsx`}>its page</a>
      {' '}and <a href={`${REPO}/tree/main/src/Api/App`}>its API</a>
    </p>
  );
}

/** Beside the app: each part of the kit, and where to read about it. */
export function StarterKitContents() {
  const session = useContext(Session);
  const headingId = useId();
  if (!useShown()) return null;

  const contents = [
    ['Sign-in and roles', session?.role === 'visitor'
      ? 'You came in as a visitor, so you can change events and nothing else.'
      : 'Passkeys, with visitor, member and admin roles.', '/blob/main/docs/decisions/0004-roles.md'],
    ['Demo mode', 'Each visitor is a separate user, and the number of changes is limited.', '/blob/main/docs/decisions/0005-demo-visitors.md'],
    ['Backup and restore', 'The database and its keys, in one encrypted file.', '#backup-and-restore'],
    ['Tests', 'Including a real browser going through this page.', '/tree/main/tests'],
    ['Deployment', 'The whole stack is described in C#, with .NET Aspire.', '/tree/main/src/AppHost'],
  ];
  return (
    <aside className="kit-contents" aria-labelledby={headingId}>
      <h2 id={headingId}>What comes with the kit</h2>
      <ul>
        {contents.map(([name, what, where]) => <li key={name}><a href={REPO + where}>{name}</a><br /><span className="hint">{what}</span></li>)}
      </ul>
    </aside>
  );
}
