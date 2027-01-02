// TanStack Query over the generated client. Every request and response type comes from
// schema.d.ts, so a contract change fails `tsc` here rather than at runtime.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from './client';
import type { components } from './schema';

export type AppEvent = components['schemas']['EventResponse'];
export type EventRequest = components['schemas']['EventRequest'];

/** A refused request, carrying the API's RFC 9457 field errors when it sent them. */
export class ApiError extends Error {
  readonly status: number;
  readonly fields: Record<string, string[]>;
  constructor(status: number, title: string, fields: Record<string, string[]> = {}) {
    super(title);
    this.status = status;
    this.fields = fields;
  }
}

function fail(response: Response, error: unknown): never {
  // A 401 is the session ending: the sign-in dialog says so once, sections say nothing,
  // and a refused write keeps its input and says why. It is never replayed.
  if (response.status === 401)
    throw new ApiError(401, 'You were signed out before this was saved. Sign in, then send it again.');
  const problem = (error ?? {}) as { title?: string; errors?: Record<string, string[]> };
  throw new ApiError(response.status, problem.title ?? `Request failed (HTTP ${response.status}).`, problem.errors);
}

/** A section shows no alert of its own for this: the sign-in dialog is the one message. */
export const isSignedOut = (error: unknown) => error instanceof ApiError && error.status === 401;

const keys = {
  health: ['health'] as const,
  events: ['events'] as const,
  activity: ['activity'] as const,
  refusals: ['refusals'] as const,
  addresses: ['addresses'] as const,
  passkeys: ['passkeys'] as const,
  invitations: ['invitations'] as const,
};

export function useHealth() {
  return useQuery({
    queryKey: keys.health,
    queryFn: async () => {
      const { data, error, response } = await api.GET('/api/v1/system/health');
      return data ?? fail(response, error);
    },
  });
}

export function useEvents() {
  return useQuery({
    queryKey: keys.events,
    queryFn: async () => {
      const { data, error, response } = await api.GET('/api/v1/events');
      return data ?? fail(response, error);
    },
  });
}

/** The admin's alone: the API refuses anybody else. */
export function useActivity() {
  return useQuery({
    queryKey: keys.activity,
    queryFn: async () => {
      const { data, error, response } = await api.GET('/api/v1/activity');
      return data ?? fail(response, error);
    },
  });
}

/** The admin's alone, as the sign-ins are. */
export function useRefusals() {
  return useQuery({
    queryKey: keys.refusals,
    queryFn: async () => {
      const { data, error, response } = await api.GET('/api/v1/refusals');
      return data ?? fail(response, error);
    },
  });
}

export type Address = components['schemas']['AddressResponse'];

export function useAddresses() {
  return useQuery({
    queryKey: keys.addresses,
    queryFn: async () => {
      const { data, error, response } = await api.GET('/api/v1/addresses');
      return data ?? fail(response, error);
    },
  });
}

export type AddressChange =
  | { kind: 'add'; address: string }
  | { kind: 'link' | 'main' | 'remove'; id: string };

/** Adding and removing ask for the passkey first, because they decide who can get back in. */
export function useChangeAddress() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: async (change: AddressChange) => {
      const { response, error } = await send(change);
      if (!response.ok) fail(response, error);
    },
    // After a refusal too: another tab, or a link just pressed, may have changed the list.
    onSettled: () => client.invalidateQueries({ queryKey: keys.addresses }),
  });
}

async function send(change: AddressChange): Promise<{ response: Response; error?: unknown }> {
  if (change.kind === 'add')
    return api.POST('/api/v1/addresses', { body: { address: change.address, credential: await askForPasskey() } });
  const params = { path: { id: change.id } };
  switch (change.kind) {
    case 'link': return api.POST('/api/v1/addresses/{id}/link', { params });
    case 'main': return api.POST('/api/v1/addresses/{id}/main', { params });
    case 'remove': return api.POST('/api/v1/addresses/{id}/remove', { params, body: { credential: await askForPasskey() } });
  }
}

export type Passkey = components['schemas']['PasskeyResponse'];

export function usePasskeys() {
  return useQuery({
    queryKey: keys.passkeys,
    queryFn: async () => {
      const { data, error, response } = await api.GET('/api/v1/passkeys');
      return data ?? fail(response, error);
    },
  });
}

export type PasskeyChange =
  | { kind: 'add'; name: string }
  | { kind: 'rename'; id: string; name: string }
  | { kind: 'remove'; id: string };

/** Adding and removing ask for a passkey first, as they do for an address. */
export function useChangePasskey() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: async (change: PasskeyChange) => {
      const { response, error } = await sendPasskey(change);
      if (!response.ok) fail(response, error);
    },
    onSettled: () => client.invalidateQueries({ queryKey: keys.passkeys }),
  });
}

async function sendPasskey(change: PasskeyChange): Promise<{ response: Response; error?: unknown }> {
  if (change.kind === 'add') {
    const { name } = change;
    const { data, error, response } = await api.POST('/api/v1/passkeys/options', { body: { name, credential: await askForPasskey() } });
    if (!response.ok) return { response, error };
    const publicKey = PublicKeyCredential.parseCreationOptionsFromJSON(data as unknown as PublicKeyCredentialCreationOptionsJSON);
    const made = await navigator.credentials.create({ publicKey }) as PublicKeyCredential;
    return api.POST('/api/v1/passkeys', { body: { name, credential: made.toJSON() } });
  }
  const params = { path: { id: change.id } };
  return change.kind === 'rename'
    ? api.POST('/api/v1/passkeys/{id}/name', { params, body: { name: change.name } })
    : api.POST('/api/v1/passkeys/{id}/remove', { params, body: { credential: await askForPasskey() } });
}

/** The admin's alone. */
export function useInvitations() {
  return useQuery({
    queryKey: keys.invitations,
    queryFn: async () => {
      const { data, error, response } = await api.GET('/api/v1/invitations');
      return data ?? fail(response, error);
    },
  });
}

/** Asks for the passkey first, because whoever is invited stays after the session has ended. */
export function useInvite() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: async (address: string) => {
      const { error, response } = await api.POST('/api/v1/invitations', { body: { address, credential: await askForPasskey() } });
      if (!response.ok) fail(response, error);
    },
    onSettled: () => client.invalidateQueries({ queryKey: keys.invitations }),
  });
}

/** A demo's visitor asks for the link that lets them change something. */
export function useAskForDemoLink() {
  return useMutation({
    mutationFn: async (address: string) => {
      const { error, response } = await api.POST('/api/v1/demo/link', { body: { address } });
      if (!response.ok) fail(response, error);
    },
  });
}

/** The passkey again, for the one change that it is sent with. */
async function askForPasskey() {
  const { data, error, response } = await api.POST('/api/v1/auth/passkey-check/options');
  if (!response.ok) fail(response, error);
  const publicKey = PublicKeyCredential.parseRequestOptionsFromJSON(data as unknown as PublicKeyCredentialRequestOptionsJSON);
  return (await navigator.credentials.get({ publicKey }) as PublicKeyCredential).toJSON();
}

/** Adds an event, or edits the one with this id. */
export function useSaveEvent(id?: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: async (body: EventRequest) => {
      const { data, error, response } = id
        ? await api.PUT('/api/v1/events/{id}', { params: { path: { id } }, body })
        : await api.POST('/api/v1/events', { body });
      return data ?? fail(response, error);
    },
    onSuccess: () => client.invalidateQueries({ queryKey: keys.events }),
  });
}
