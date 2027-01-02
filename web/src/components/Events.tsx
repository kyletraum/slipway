// The sample feature: a list of events, one form that adds, and the same form that edits in place.
import { useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { useRole } from '../api/person';
import { ApiError, isSignedOut, useEvents, useSaveEvent, type AppEvent } from '../api/queries';
import { fromLocalInput, showMoment, toLocalInput } from '../when';
import { SampleFeatureNote } from './StarterKit';

export function EventsSection() {
  const events = useEvents();
  const mayChange = useRole() !== 'visitor';
  const [editing, setEditing] = useState<string | null>(null);
  const [saved, setSaved] = useState('');
  // A guest whose session ended may come back as a visitor, who could never save the form they left open.
  if (!mayChange && editing) setEditing(null);
  const headingId = useId();
  const returnTo = useRef<string | null>(null);

  // Focus goes back to the Edit button that opened the form, once the row is there again.
  useEffect(() => {
    if (editing || !returnTo.current) return;
    document.getElementById(`edit-${returnTo.current}`)?.focus();
    returnTo.current = null;
  }, [editing]);

  function close(id: string, message: string) {
    returnTo.current = id;
    setSaved(message);
    setEditing(null);
  }

  return (
    <section aria-labelledby={headingId}>
      <div className="section-heading">
        <h2 id={headingId}>Events</h2>
        <SampleFeatureNote />
      </div>
      {events.isPending && <p>Loading events…</p>}
      {events.isError && !isSignedOut(events.error) && <p role="alert" className="form-error">Could not load events: {events.error.message}</p>}
      {events.data && events.data.length === 0 && <p>No events yet.{mayChange && ' Add the first one below.'}</p>}
      {events.data && events.data.length !== 0 && (
        <div className="table-scroll" tabIndex={0} role="group" aria-label="Events, latest first">
          <table>
            <caption>Latest first, in your time zone</caption>
            <thead>
              <tr><th scope="col">Event</th><th scope="col">When</th><th scope="col">Where</th>{mayChange && <th scope="col">Change</th>}</tr>
            </thead>
            <tbody>
              {events.data.map(e => editing === e.id ? (
                <tr key={e.id}><td colSpan={4}>
                  <EventForm event={e} onSaved={s => close(e.id, `Saved ${s.title}.`)} onCancel={() => close(e.id, '')} />
                </td></tr>
              ) : (
                <tr key={e.id}>
                  <th scope="row">{e.title}{e.description && <p className="hint">{e.description}</p>}</th>
                  <td>{showMoment(e.startsAt)}</td>
                  <td>{e.location ?? ''}</td>
                  {mayChange && <td><button id={`edit-${e.id}`} type="button" aria-label={`Edit ${e.title}`} onClick={() => { setSaved(''); setEditing(e.id); }}>Edit</button></td>}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      <p role="status">{saved}</p>
    </section>
  );
}

export function AddEventSection() {
  const headingId = useId();
  return (
    <section aria-labelledby={headingId}>
      <h2 id={headingId}>New event</h2>
      <EventForm />
    </section>
  );
}

/** Adds without an event, edits with one. A refused save keeps everything that was typed. */
function EventForm({ event, onSaved, onCancel }: { event?: AppEvent; onSaved?: (saved: AppEvent) => void; onCancel?: () => void }) {
  const save = useSaveEvent(event?.id);
  const blank = { title: '', startsAt: '', location: '', description: '' };
  const [values, setValues] = useState(event
    ? { title: event.title, startsAt: toLocalInput(event.startsAt), location: event.location ?? '', description: event.description ?? '' }
    : blank);
  const [added, setAdded] = useState('');
  const first = useRef<HTMLInputElement>(null);
  const id = useId();
  const errors = save.error instanceof ApiError ? save.error.fields : {};

  const isEdit = event !== undefined;
  useEffect(() => { if (isEdit) first.current?.focus(); }, [isEdit]);

  function submit(e: FormEvent) {
    e.preventDefault();
    setAdded('');
    save.mutate({
      title: values.title,
      // An unchanged time is sent as it came: the input holds minutes, and would drop the seconds.
      startsAt: event && values.startsAt === toLocalInput(event.startsAt) ? event.startsAt : fromLocalInput(values.startsAt),
      location: values.location || null,
      description: values.description || null,
    }, {
      onSuccess: result => {
        if (onSaved) { onSaved(result); return; }
        setValues(blank);
        setAdded(`Added ${result.title}.`);
      },
    });
  }

  function field(name: keyof typeof blank) {
    const refused = errors[name];
    return {
      id: `${id}-${name}`,
      value: values[name],
      onChange: (e: { target: { value: string } }) => { const { value } = e.target; setValues(v => ({ ...v, [name]: value })); },
      'aria-invalid': refused ? true : undefined,
      'aria-describedby': refused ? `${id}-${name}-error` : undefined,
    };
  }
  const error = (name: keyof typeof blank) => errors[name] && <p id={`${id}-${name}-error`} className="field-error">{errors[name].join(' ')}</p>;

  return (
    <form aria-label={event ? `Edit ${event.title}` : 'Add an event'} onSubmit={submit}>
      {save.isError && <p role="alert" className="form-error">{save.error.message}</p>}
      <div className="field">
        <label htmlFor={`${id}-title`}>Title</label>
        <input ref={first} {...field('title')} maxLength={200} required />
        {error('title')}
      </div>
      <div className="field">
        <label htmlFor={`${id}-startsAt`}>Starts (your time zone)</label>
        <input type="datetime-local" {...field('startsAt')} required />
        {error('startsAt')}
      </div>
      <div className="field">
        <label htmlFor={`${id}-location`}>Where (optional)</label>
        <input {...field('location')} maxLength={200} />
        {error('location')}
      </div>
      <div className="field">
        <label htmlFor={`${id}-description`}>Description (optional)</label>
        <textarea {...field('description')} rows={3} maxLength={2000} />
        {error('description')}
      </div>
      <button type="submit" disabled={save.isPending}>{event ? 'Save' : 'Add event'}</button>
      {onCancel && <>{' '}<button type="button" onClick={onCancel}>Cancel</button></>}
      {!event && <p role="status">{added}</p>}
    </form>
  );
}
