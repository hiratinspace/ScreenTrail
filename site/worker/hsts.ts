/**
 * Strict-Transport-Security for every answer, the static pages' (public/_headers) and the Worker's;
 * tests/headers.test.ts holds both to this value. `includeSubDomains` stays: every name under the domain
 * is HTTPS by design. `preload` is left out on purpose (owner decision DEC-10, 2026-11-27): it comes back
 * only in a recorded change, after the domain has been live for three months and the owner has a written
 * list of every subdomain, each on HTTPS (docs/dev/site.md, First deploy, step 7).
 *
 * Its own module because the Worker's main module (index.ts) may export only handlers and objects.
 */
export const HSTS = 'max-age=63072000; includeSubDomains';
