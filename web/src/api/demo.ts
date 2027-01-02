// The ways into a public demo: to look, with nothing at all, and to change something, with an emailed link.
import { post } from './passkey';
import type { Person } from './person';

export const exploreDemo = async () => await post('/api/v1/auth/demo') as Person;

export const confirmDemoAddress = async (secret: string) => await post('/api/v1/auth/demo/confirm', { secret }) as Person;
