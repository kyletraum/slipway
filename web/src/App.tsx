import { useHealth } from './api/queries';
import { APP_NAME } from './appName';
import { AccountBar } from './components/Auth';
import { AddEventSection, EventsSection } from './components/Events';
import { SectionBoundary } from './components/SectionBoundary';

export default function App() {
  const health = useHealth();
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
      </main>
      <footer>
        <p role="status" data-testid="api-health">
          API: {health.isPending ? 'checking…' : health.isSuccess ? 'reachable' : `unreachable (${health.error?.message})`}
        </p>
      </footer>
    </>
  );
}
