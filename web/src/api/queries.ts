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
