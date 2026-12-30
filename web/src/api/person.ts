// Who is signed in, for any section that asks. AuthGate provides it.
import { createContext, useContext } from 'react';
import type { components } from './schema';

type Role = components['schemas']['UserRole'];

/** What the API says of whoever is signed in, from a sign-in or from the session. */
export type Person = components['schemas']['SessionResponse'];

export const Session = createContext<{ userName: string; role: Role; demo: boolean; signOut: () => Promise<void> } | null>(null);

/** What to offer this person. Only a convenience: the API checks the role on every request. */
export const useRole = () => useContext(Session)?.role ?? null;
