// The two passkey ceremonies, as the page runs them. The options are Identity's
// own WebAuthn JSON, passed straight to the browser's parse functions, and the browser's toJSON()
// goes straight back: no base64url by hand.
import type { Person } from './person';
import { ApiError } from './queries';

/** Chrome 129, Firefox 119, Safari 18.4 and later. Elsewhere the page says it cannot sign in. */
export const passkeysAvailable =
  typeof PublicKeyCredential !== 'undefined'
  && 'parseRequestOptionsFromJSON' in PublicKeyCredential
  && 'parseCreationOptionsFromJSON' in PublicKeyCredential;

/** Where to open the app so that its passkeys work: they belong to one host name, which the API states. */
export const passkeyAddress = (domain: string) =>
  domain === 'localhost' ? `http://localhost:${location.port}` : `https://${domain}`;

/** For the anonymous sign-in routes: no session yet, so no CSRF token. */
export async function post(path: string, body?: unknown): Promise<unknown> {
  const response = await fetch(path, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body ?? {}),
  });
  const json: unknown = await response.json().catch(() => ({}));
  if (!response.ok) {
    const problem = json as { title?: string };
    let message = problem.title ?? `Request failed (HTTP ${response.status}).`;
    // A static time, worked out once, never a countdown in a live region.
    const retryAfter = Number(response.headers.get('Retry-After'));
    if (response.status === 429 && retryAfter > 0) {
      const at = new Date(Date.now() + retryAfter * 1000).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
      message += ` You can try again after ${at}.`;
    }
    throw new ApiError(response.status, message);
  }
  return json;
}

export async function signInWithPasskey(signal: AbortSignal): Promise<Person> {
  const options = await post('/api/v1/auth/sign-in/options');
  const publicKey = PublicKeyCredential.parseRequestOptionsFromJSON(options as PublicKeyCredentialRequestOptionsJSON);
  const credential = await navigator.credentials.get({ publicKey, signal }) as PublicKeyCredential;
  return await post('/api/v1/auth/sign-in', credential.toJSON()) as Person;
}

export async function enrollWithPasskey(setupCode: string, userName: string, signal: AbortSignal): Promise<Person> {
  const options = await post('/api/v1/auth/enrollment/options', { setupCode, userName });
  const publicKey = PublicKeyCredential.parseCreationOptionsFromJSON(options as PublicKeyCredentialCreationOptionsJSON);
  const credential = await navigator.credentials.create({ publicKey, signal }) as PublicKeyCredential;
  return await post('/api/v1/auth/enrollment', { setupCode, credential: credential.toJSON() }) as Person;
}

/** With the secret of an invitation. */
export async function joinWithPasskey(secret: string, userName: string, signal: AbortSignal): Promise<Person> {
  const options = await post('/api/v1/auth/join/options', { secret, userName });
  const publicKey = PublicKeyCredential.parseCreationOptionsFromJSON(options as PublicKeyCredentialCreationOptionsJSON);
  const credential = await navigator.credentials.create({ publicKey, signal }) as PublicKeyCredential;
  return await post('/api/v1/auth/join', { secret, credential: credential.toJSON() }) as Person;
}

/** With the secret of an emailed link, for somebody who has lost every passkey. */
export async function makeWayBackIn(secret: string, signal: AbortSignal): Promise<Person> {
  const options = await post('/api/v1/auth/way-back-in/options', { secret });
  const publicKey = PublicKeyCredential.parseCreationOptionsFromJSON(options as PublicKeyCredentialCreationOptionsJSON);
  const credential = await navigator.credentials.create({ publicKey, signal }) as PublicKeyCredential;
  return await post('/api/v1/auth/way-back-in', { secret, credential: credential.toJSON() }) as Person;
}

/**
 * What to tell the person after a ceremony fails. Null for our own abort. The browser reports
 * a cancel and a timeout with the same NotAllowedError, so the page does not pretend to tell them apart.
 */
export function ceremonyMessage(error: unknown, domain: string): string | null {
  if (error instanceof DOMException) {
    switch (error.name) {
      case 'AbortError': return null;
      case 'NotAllowedError': return 'The passkey request was canceled or timed out. Nothing has changed. Try again.';
      case 'SecurityError': return `Passkeys do not work at this address. Open the app as ${passkeyAddress(domain)}.`;
      case 'InvalidStateError': return 'This device already holds a passkey for this app.';
    }
  }
  return error instanceof Error ? error.message : 'Something went wrong. Nothing has changed. Try again.';
}
