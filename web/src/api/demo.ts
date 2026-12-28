// The way into a public demo: no account, no passkey.
import { post } from './passkey';
import type { Person } from './person';

export const exploreDemo = async () => await post('/api/v1/auth/demo') as Person;
