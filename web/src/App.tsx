import { hasAccount, useRole } from './api/person';
import { useHealth } from './api/queries';
import { APP_NAME } from './appName';
import { ActivitySection } from './components/Activity';
import { AddressesSection } from './components/Addresses';
import { AccountBar, DemoNotice } from './components/Auth';
import { AskToTakePart } from './components/DemoGuest';
import { AddEventSection, EventsSection } from './components/Events';
import { InvitationsSection } from './components/Invitations';
import { PasskeysSection } from './components/Passkeys';
import { RefusalsSection } from './components/Refusals';
import { SectionBoundary } from './components/SectionBoundary';
import { StarterKitBanner, StarterKitContents } from './components/StarterKit';

export default function App() {
  const health = useHealth();
  const role = useRole();
  return (
    <>
      <header className="app-header">
        <h1 tabIndex={-1}>{APP_NAME}</h1>
        <AccountBar />
      </header>
      <StarterKitBanner />
      <div className="columns">
        <main>
          <DemoNotice />
          {/* One boundary per section: a render error costs that section, never the page. */}
          <SectionBoundary title="Events"><EventsSection /></SectionBoundary>
          {role === 'visitor'
            ? <SectionBoundary title="Want to change something?"><AskToTakePart /></SectionBoundary>
            : <SectionBoundary title="New event"><AddEventSection /></SectionBoundary>}
          {hasAccount(role) && <SectionBoundary title="Your passkeys"><PasskeysSection /></SectionBoundary>}
          {hasAccount(role) && <SectionBoundary title="Your email addresses"><AddressesSection /></SectionBoundary>}
          {role === 'admin' && <SectionBoundary title="Invite people"><InvitationsSection /></SectionBoundary>}
          {role === 'admin' && <SectionBoundary title="Recent sign-ins"><ActivitySection /></SectionBoundary>}
          {role === 'admin' && <SectionBoundary title="Refused requests"><RefusalsSection /></SectionBoundary>}
        </main>
        <StarterKitContents />
      </div>
      <footer>
        <p role="status" data-testid="api-health">
          API: {health.isPending ? 'checking…' : health.isSuccess ? 'reachable' : `unreachable (${health.error?.message})`}
        </p>
      </footer>
    </>
  );
}
