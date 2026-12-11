import { useEffect, useState } from 'preact/hooks';
import { studioRequest } from './api';

export type Rating = 'good' | 'maybe' | 'bad';

/**
 * A review in Studio's store (`/reviews`): a subject by scope and id, rated against a revision. A subject need not be a
 * catalog asset: golden-seed notes are scope `golden`, id a grid reference or `poi:`, revision the export's fingerprint.
 * Studio reports a review stale when the live revision differs from the one it was rated against.
 */
export interface Review {
  scope: string;
  assetId: string;
  rating?: string;
  previousRating?: string;
  marked: boolean;
  note: string;
  contentHash: string;
  stale: boolean;
  updatedAt?: string;
}

export interface ReviewPatch {
  rating?: Rating | '';
  marked?: boolean;
  note?: string;
}

/** What a page shows of a review: the rating only while it still holds, and the one it had once it is stale. */
export interface ReviewRow {
  marked: boolean;
  note: string;
  rating: Rating | null;
  previousRating: Rating | null;
}

const asRating = (value: string | undefined): Rating | null => (value === 'good' || value === 'maybe' || value === 'bad' ? value : null);

export function reviewRow(review: Review | undefined): ReviewRow {
  if (!review) return { marked: false, note: '', rating: null, previousRating: null };
  const rating = asRating(review.rating);
  return review.stale
    ? { marked: review.marked, note: review.note, rating: null, previousRating: rating ?? asRating(review.previousRating) }
    : { marked: review.marked, note: review.note, rating, previousRating: null };
}

/** A stored review as of the live revision, by the rule Studio's `/reviews?liveHash=` listing uses. */
export function projectReview(review: Review, liveHash: string): Review {
  const stale = liveHash !== '' && review.contentHash !== '' && review.contentHash !== liveHash;
  if (!stale) return { ...review, stale: false };
  return review.rating
    ? { ...review, stale, rating: '', previousRating: review.rating }
    : { ...review, stale };
}

/** One scope's reviews as of a revision, loaded once and shared by every panel showing that scope. */
export class ScopeReviews {
  rows = new Map<string, Review>();
  loaded: Promise<void>;
  private listeners = new Set<() => void>();

  constructor(readonly scope: string, readonly revision: string) {
    const query = new URLSearchParams({ scope });
    if (revision) query.set('liveHash', revision);
    this.loaded = studioRequest<{ reviews: Review[] }>(`/reviews?${query}`)
      .then(body => {
        for (const review of body.reviews ?? []) this.rows.set(review.assetId, review);
        this.changed();
      })
      .catch(() => undefined);
  }

  subscribe(listener: () => void): () => void {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  }

  async save(assetId: string, patch: ReviewPatch): Promise<Review> {
    // Only a rating is made against a revision. A note or mark leaves out contentHash, so Studio keeps the one the
    // rating was made against and a stale rating stays stale.
    const rates = patch.rating !== undefined && this.revision !== '';
    const saved = await studioRequest<Review>('/reviews', {
      method: 'PUT',
      body: { scope: this.scope, assetId, ...patch, ...(rates ? { contentHash: this.revision } : {}) },
    });
    const projected = projectReview(saved, this.revision);
    this.rows.set(assetId, projected);
    this.changed();
    return projected;
  }

  private changed() {
    for (const listener of this.listeners) listener();
  }
}

const scopes = new Map<string, ScopeReviews>();

function scopeReviews(scope: string, revision: string): ScopeReviews {
  const key = JSON.stringify([scope, revision]);
  let found = scopes.get(key);
  if (!found) scopes.set(key, (found = new ScopeReviews(scope, revision)));
  return found;
}

/** The review of one subject, and a way to change it. */
export function useReview(scope: string, assetId: string, revision: string | null | undefined) {
  const reviews = scopeReviews(scope, revision ?? '');
  const [, setTick] = useState(0);
  useEffect(() => reviews.subscribe(() => setTick(tick => tick + 1)), [reviews]);
  return {
    row: reviewRow(reviews.rows.get(assetId)),
    save: (patch: ReviewPatch) => reviews.save(assetId, patch),
  };
}
