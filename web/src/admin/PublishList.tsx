import { useCallback, useEffect, useRef, useState } from 'react';
import type { AdminApi, PublishRecord } from '../api';
import { ErrorBanner } from './ErrorBanner';
import { messageOf } from './format';
import { Time } from './Time';

const destinationNames: Record<PublishRecord['destinations'][number], string> = {
  ticket_note: 'note',
  time_entry: 'time entry',
  kb_article: 'article',
};

/** What was sent, as a phrase: "Note, time entry". */
function sent(record: PublishRecord): string {
  const words = record.destinations.map((d) => destinationNames[d] ?? d).join(', ');
  return words.charAt(0).toUpperCase() + words.slice(1);
}

/** One word when everything went the same way, and the counts when it did not. */
function result({ landed, failed, unconfirmed }: PublishRecord): string {
  const parts = [
    { count: landed, word: 'landed' },
    { count: failed, word: 'failed' },
    { count: unconfirmed, word: 'not confirmed' },
  ].filter((part) => part.count > 0);
  const only = parts.length === 1 ? parts[0] : undefined;
  return only ? only.word.charAt(0).toUpperCase() + only.word.slice(1) : parts.map((part) => `${part.count} ${part.word}`).join(', ');
}

/**
 * What technicians published (ST-188), newest first, a page at a time: who, when, which ticket and what
 * became of it. The backend keeps no text of a note, so none can show here.
 */
export function PublishList({ api }: { api: AdminApi }) {
  const [records, setRecords] = useState<PublishRecord[]>();
  const [next, setNext] = useState<string | null>(null);
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(true);
  const heading = useRef<HTMLHeadingElement>(null);

  const read = useCallback(
    async (before?: string) => {
      setBusy(true);
      try {
        const page = await api.publishes(before);
        setRecords((shown) => (before === undefined ? page.publishes : [...(shown ?? []), ...page.publishes]));
        setNext(page.next);
        setError(undefined);
        if (before !== undefined && page.next === null) {
          // The button that asked goes away with the last page; the keyboard would go with it.
          heading.current?.focus();
        }
      } catch (e) {
        setError(messageOf(e));
      } finally {
        setBusy(false);
      }
    },
    [api],
  );

  useEffect(() => {
    void read();
  }, [read]);

  const count = records?.length ?? 0;
  const status = busy ? (records ? 'Loading older publishes' : 'Loading publishes') : count > 0 ? `${count} ${count === 1 ? 'publish' : 'publishes'} shown` : '';

  return (
    <section className="card" aria-labelledby="publishes-title">
      <h2 id="publishes-title" ref={heading} tabIndex={-1} className="section-title">
        Publishes
      </h2>
      <p className="secondary">
        What each technician sent, kept for 400 days. The text of a note is not kept here: it is on the ticket. Not
        confirmed means no answer came back, so check the ticket.
      </p>
      {records && count === 0 && <p className="empty">No publishes yet. Each note, time entry and article a technician publishes shows here.</p>}
      {records && count > 0 && (
        // Seven columns do not fit a phone: the table scrolls on its own, by keyboard too, not the page.
        <div className="table-scroll" role="group" aria-labelledby="publishes-title" tabIndex={0}>
          <table className="table" aria-labelledby="publishes-title">
            <thead>
              <tr>
                <th scope="col">When</th>
                <th scope="col">Technician</th>
                <th scope="col">Ticket</th>
                <th scope="col">Note type</th>
                <th scope="col">Sent</th>
                <th scope="col">Minutes</th>
                <th scope="col">Result</th>
              </tr>
            </thead>
            <tbody>
              {records.map((record, i) => (
                <tr key={`${record.at}-${i}`}>
                  <td>
                    <Time at={record.at} />
                  </td>
                  <td>
                    {record.technician} ({record.device})
                  </td>
                  <td>{record.ticketId}</td>
                  <td>{record.noteType === 'discussion' ? 'Discussion' : 'Internal'}</td>
                  <td>{sent(record)}</td>
                  <td>{record.minutes > 0 ? record.minutes : 'None'}</td>
                  <td>{result(record)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {error && <ErrorBanner message={error} />}
      <p role="status" className="hint">
        {status}
      </p>
      {!records && error && (
        <button type="button" className="button secondary" disabled={busy} onClick={() => void read()}>
          Try again
        </button>
      )}
      {next !== null && (
        <button type="button" className="button secondary" disabled={busy} onClick={() => void read(next)}>
          Show older
        </button>
      )}
    </section>
  );
}
