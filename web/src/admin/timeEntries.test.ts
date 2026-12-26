import { describe, expect, it } from 'vitest';
import { enteredMinutes, incrementValid, minimumProblem } from './timeEntries';

describe('time entries', () => {
  // The same numbers as the PC's own test (TimeEntryCalculatorTests), so the example is what happens there.
  it.each([
    [7, 15, 15, 15],
    [7, 6, 12, 12],
    [7, 6, 0, 12],
    [1, 6, 0, 6],
    [7, 1, 0, 7],
    [7, 15, 30, 30],
    [40, 15, 30, 45],
    [7, 60, 240, 240],
  ])('enters %i minutes, in steps of %i with at least %i, as %i', (active, increment, minimum, entered) => {
    expect(enteredMinutes(active, increment, minimum)).toBe(entered);
  });

  it.each([1, 6, 15, 60])('takes a step of %d', (increment) => expect(incrementValid(increment)).toBe(true));
  it.each([0, -6, 61, 7.5, NaN])('refuses a step of %d', (increment) => expect(incrementValid(increment)).toBe(false));

  it.each([
    [0, 15],
    [15, 15],
    [240, 60],
    [15, NaN], // Only the step is wrong, and its own field says so.
  ])('takes a shortest entry of %d in steps of %d', (minimum, increment) => {
    expect(minimumProblem(minimum, increment)).toBeUndefined();
  });

  it.each([
    [-1, 15, 'Enter a whole number of minutes from 0 to 240.'],
    [241, 1, 'Enter a whole number of minutes from 0 to 240.'],
    [7.5, 15, 'Enter a whole number of minutes from 0 to 240.'],
    [NaN, 15, 'Enter a whole number of minutes from 0 to 240.'],
    [15, 6, 'Enter 0, 12 or 18: entries are rounded up to a multiple of 6 minutes.'],
    [5, 15, 'Enter 0 or 15: entries are rounded up to a multiple of 15 minutes.'],
    [240, 7, 'Enter 0 or 238: entries are rounded up to a multiple of 7 minutes.'],
  ])('says what a shortest entry of %d in steps of %d can be instead', (minimum, increment, says) => {
    expect(minimumProblem(minimum, increment)).toBe(says);
  });
});
