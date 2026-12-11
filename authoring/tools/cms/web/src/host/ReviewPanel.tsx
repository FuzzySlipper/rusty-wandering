import { useEffect, useState } from 'preact/hooks';
import { useReview, type Rating, type ReviewPatch, type ReviewRow } from './reviews';

const RATINGS: Rating[] = ['good', 'maybe', 'bad'];
const ratingLabel = (value: Rating): string => value[0].toUpperCase() + value.slice(1);

export function ReviewBadge({ row }: { row: ReviewRow }) {
  if (row.rating) {
    return <span class={`chip review-${row.rating}`}>{ratingLabel(row.rating)}</span>;
  }
  if (row.previousRating) {
    return <span class="chip needs-check">Needs re-review</span>;
  }
  return null;
}

/**
 * Mark, rate and note one subject in Studio's review store. `revision` is what the rating holds for (a golden note's
 * export fingerprint): once it changes, the rating shows as needing re-review.
 */
export function ReviewPanel({
  scope,
  id,
  heading = 'Review and notes',
  revision = null,
}: {
  scope: string;
  id: string;
  heading?: string;
  revision?: string | null;
}) {
  const { row, save: saveReview } = useReview(scope, id, revision);
  const [note, setNote] = useState(row.note);
  const [busy, setBusy] = useState(false);
  const [status, setStatus] = useState('');

  useEffect(() => {
    setNote(row.note);
  }, [scope, id, row.note]);

  async function save(change: ReviewPatch) {
    setBusy(true);
    setStatus('');
    try {
      await saveReview(change);
      setStatus('Saved.');
    } catch (error) {
      setStatus(error instanceof Error ? error.message : String(error));
    } finally {
      setBusy(false);
    }
  }

  function submitNote(event: Event) {
    event.preventDefault();
    void save({ note });
  }

  return (
    <section class="panel record-review" data-review-scope={scope} data-review-id={id} data-review-revision={revision ?? undefined}>
      <div class="section-heading">
        <h2>{heading}</h2>
        <button type="button" data-mark aria-pressed={row.marked ? 'true' : 'false'} disabled={busy} onClick={() => void save({ marked: !row.marked })}>
          {row.marked ? 'Marked' : 'Mark'}
        </button>
      </div>
      <div class="rating-bar" role="group" aria-label="Review rating">
        {RATINGS.map(rating => (
          <button
            key={rating}
            type="button"
            class={`review-${rating}`}
            data-rating={rating}
            aria-pressed={row.rating === rating ? 'true' : 'false'}
            disabled={busy}
            onClick={() => void save({ rating })}
          >
            {ratingLabel(rating)}
          </button>
        ))}
        <button type="button" data-rating="" disabled={busy || !(row.rating || row.previousRating)} onClick={() => void save({ rating: '' })}>
          Clear rating
        </button>
        <span data-rating-badge>
          <ReviewBadge row={row} />
        </span>
      </div>
      <form data-note-form onSubmit={submitNote}>
        <label>
          Note
          <textarea name="note" rows={3} value={note} onInput={event => setNote((event.currentTarget as HTMLTextAreaElement).value)} />
        </label>
        <button type="submit" disabled={busy}>
          Save note
        </button>{' '}
        <output data-review-status role="status">
          {status}
        </output>
      </form>
    </section>
  );
}
