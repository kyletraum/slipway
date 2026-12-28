import { useRole } from './api/person';
import { useHealth } from './api/queries';
import { APP_NAME } from './appName';
import { ActivitySection } from './components/Activity';
import { AccountBar } from './components/Auth';
import { AddEventSection, EventsSection } from './components/Events';
import { SectionBoundary } from './components/SectionBoundary';

export default function App() {
  const health = useHealth();
  const role = useRole();
  return (
    <>
      <header>
        <h1 tabIndex={-1}>{APP_NAME}</h1>
        <AccountBar />
      </header>
      <main>
        {/* One boundary per section: a render error costs that section, never the page. */}
        <SectionBoundary title="Events"><EventsSection /></SectionBoundary>
        <SectionBoundary title="New event"><AddEventSection /></SectionBoundary>
        {role === 'admin' && <SectionBoundary title="Recent sign-ins"><ActivitySection /></SectionBoundary>}
      </main>
      <footer>
        <p role="status" data-testid="api-health">
          API: {health.isPending ? 'checking…' : health.isSuccess ? 'reachable' : `unreachable (${health.error?.message})`}
        </p>
      </footer>
    </>
  );
}
