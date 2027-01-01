// The secret of a link that came by email. It follows the #, which the browser sends to no server.

export function emailedSecret(action: string): string | null {
  const start = `#${action}=`;
  return location.hash.startsWith(start) ? location.hash.slice(start.length) || null : null;
}

/** Once it is used: out of the address bar, and out of the history. */
export const forgetEmailedSecret = () => history.replaceState(null, '', location.pathname);
