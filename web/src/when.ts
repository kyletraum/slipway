// The API keeps a moment as UTC; the page shows and takes it in the viewer's own time zone.

const shown = new Intl.DateTimeFormat(undefined, {
  weekday: 'short', year: 'numeric', month: 'short', day: 'numeric',
  hour: 'numeric', minute: '2-digit', timeZoneName: 'short',
});

/** A moment as the viewer reads it, with the zone named. */
export const showMoment = (iso: string) => shown.format(new Date(iso));

const two = (n: number) => String(n).padStart(2, '0');

/** A moment as <input type="datetime-local"> holds it: the viewer's local time, with no zone. */
export function toLocalInput(iso: string): string {
  const d = new Date(iso);
  return `${String(d.getFullYear()).padStart(4, '0')}-${two(d.getMonth() + 1)}-${two(d.getDate())}T${two(d.getHours())}:${two(d.getMinutes())}`;
}

/** And back: the browser reads a time with no zone as local. */
export const fromLocalInput = (local: string) => new Date(local).toISOString();
