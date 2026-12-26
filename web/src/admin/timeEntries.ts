/**
 * How a session's time becomes a time entry (ST-187), as the backend checks it (Policies.TimeEntrySettings)
 * and as a PC works it out (TimeEntryCalculator): never less than the shortest entry, then up to a whole
 * number of increments.
 */
export const incrementMax = 60;
export const minimumMax = 240;

export function incrementValid(increment: number): boolean {
  return Number.isInteger(increment) && increment >= 1 && increment <= incrementMax;
}

export function enteredMinutes(active: number, increment: number, minimum: number): number {
  return Math.ceil(Math.max(active, minimum) / increment) * increment;
}

/** Why the shortest entry cannot be this, in words for the owner, or undefined when it can. */
export function minimumProblem(minimum: number, increment: number): string | undefined {
  if (!Number.isInteger(minimum) || minimum < 0 || minimum > minimumMax) {
    return `Enter a whole number of minutes from 0 to ${minimumMax}.`;
  }
  if (!incrementValid(increment) || minimum % increment === 0) {
    return undefined;
  }
  const below = minimum - (minimum % increment);
  const near = [...new Set([0, below, below + increment])].filter((m) => m <= minimumMax);
  return `Enter ${near.slice(0, -1).join(', ')} or ${near[near.length - 1]}: entries are rounded up to a multiple of ${increment} minutes.`;
}
