import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import './index.css';
import App from './App.tsx';
import { AuthGate } from './components/Auth';
import { ConfirmAddress } from './components/ConfirmAddress';
import { TryDemo } from './components/DemoGuest';
import { Join } from './components/Join';
import { WayBackIn } from './components/WayBackIn';
import { emailedSecret } from './api/emailedLink';

const queryClient = new QueryClient({
  defaultOptions: {
    // A refused request (4xx) will be refused again; retrying it only delays the message.
    queries: { retry: (count, error) => count < 2 && !(error instanceof Error && 'status' in error && Number(error.status) < 500) },
  },
});

// Before the sign-in: whoever opens an emailed link may be on a device that never signed in.
const confirming = emailedSecret('confirm-address');
const returning = emailedSecret('way-back-in');
const joining = emailedSecret('join');
const trying = emailedSecret('try-demo');
// A link opened in a tab that already shows the app changes only what follows the #, and loads nothing by itself.
addEventListener('hashchange', () => { if (emailedSecret('confirm-address') ?? emailedSecret('way-back-in') ?? emailedSecret('join') ?? emailedSecret('try-demo')) location.reload(); });

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      {confirming ? <ConfirmAddress secret={confirming} /> : returning ? <WayBackIn secret={returning} /> : joining ? <Join secret={joining} /> : trying ? <TryDemo secret={trying} /> : <AuthGate><App /></AuthGate>}
    </QueryClientProvider>
  </StrictMode>,
);
